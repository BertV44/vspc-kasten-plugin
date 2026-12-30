using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Veeam.VSPC.Plugin.SDK.Alarms;
using Veeam.VSPC.Plugin.SDK.Endpoints;
using Veeam.VSPC.Plugin.SDK.Testing;
using Veeam.VSPC.Plugin.SDK.WebUi.Errors;
using VspcKastenPlugin.Controllers;
using VspcKastenPlugin.Kasten;
using Xunit;

namespace VspcKastenPlugin.Tests;

public sealed class ReadTrendTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Id = Guid.NewGuid();

    private static ReadPoint Point(int daysAgo, int hour, HealthState health, int? failed, int? completed) =>
        new(Now.UtcDateTime.Date.AddDays(-daysAgo).AddHours(hour) is var at ? new DateTimeOffset(at, TimeSpan.Zero) : default, health, failed, completed);

    [Fact]
    public void A_day_takes_the_highest_count_of_its_reads_and_never_the_sum()
    {
        var history = ReadTrend.Build(Id, 7, Now,
        [
            Point(0, 1, HealthState.Healthy, 0, 4),
            Point(0, 6, HealthState.Critical, 2, 6),
            Point(0, 11, HealthState.Warning, 1, 5),
        ]);

        var today = history.Series[^1];
        Assert.Equal(("2026-12-29", 3, HealthState.Critical, 2, 6), (today.Date, today.Reads, today.Worst, today.Failed, today.Completed));
        Assert.Equal(3, history.Reads);
    }

    [Fact]
    public void The_series_has_one_entry_per_UTC_day_and_empty_days_carry_no_value()
    {
        var history = ReadTrend.Build(Id, 7, Now, [Point(3, 23, HealthState.Healthy, 0, 2)]);

        Assert.Equal(7, history.Series.Count);
        Assert.Equal("2026-12-23", history.Series[0].Date);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero), history.From);
        Assert.Equal(Now, history.To);
        Assert.Equal(new HistoryDay("2026-12-26", 1, HealthState.Healthy, 0, 2), history.Series[3]);
        Assert.Equal(new HistoryDay("2026-12-24", 0, null, null, null), history.Series[1]);
    }

    [Fact]
    public void The_success_rate_is_completed_over_completed_plus_failed_of_the_daily_peaks()
    {
        var history = ReadTrend.Build(Id, 7, Now,
        [
            Point(1, 2, HealthState.Critical, 1, 3),
            Point(1, 20, HealthState.Critical, 1, 3),
            Point(0, 5, HealthState.Healthy, 0, 6),
        ]);

        Assert.Equal(9d / 10d, history.SuccessRate);
    }

    [Fact]
    public void No_count_gives_no_success_rate()
    {
        Assert.Null(ReadTrend.Build(Id, 30, Now, []).SuccessRate);
        Assert.Null(ReadTrend.Build(Id, 30, Now, [Point(0, 1, HealthState.Critical, null, null)]).SuccessRate);
        Assert.Equal(30, ReadTrend.Build(Id, 30, Now, []).Series.Count);
    }
}

public sealed class HistoryRetentionTests
{
    [Theory]
    [InlineData(-5, 30)]
    [InlineData(0, 30)]
    [InlineData(1, 30)]
    [InlineData(29, 30)]
    [InlineData(30, 30)]
    [InlineData(90, 90)]
    [InlineData(365, 365)]
    [InlineData(366, 365)]
    [InlineData(int.MaxValue, 365)]
    public void The_retention_is_kept_between_30_and_365_days(int configured, int expected) =>
        Assert.Equal(expected, new KastenOptions { HistoryDays = configured }.EffectiveHistoryDays);

    [Fact]
    public async Task A_trend_that_cannot_read_the_history_file_fails_with_a_connection_error_and_not_an_empty_trend()
    {
        var contexts = Substitute.For<IDbContextFactory<ReadHistoryDbContext>>();
        contexts.CreateDbContextAsync(Arg.Any<CancellationToken>()).Returns<Task<ReadHistoryDbContext>>(_ => throw new InvalidOperationException("database disk image is malformed"));
        var store = new ReadHistoryStore(contexts, Options.Create(new KastenOptions()), TimeProvider.System, NullLogger<ReadHistoryStore>.Instance);

        var error = await Assert.ThrowsAsync<PluginConnectionException>(() => store.TrendAsync(Guid.NewGuid(), 7, CancellationToken.None));

        Assert.IsType<InvalidOperationException>(error.InnerException);
    }

    [Fact]
    public async Task A_cancelled_trend_stays_a_cancellation()
    {
        var contexts = Substitute.For<IDbContextFactory<ReadHistoryDbContext>>();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        contexts.CreateDbContextAsync(Arg.Any<CancellationToken>()).Returns<Task<ReadHistoryDbContext>>(_ => throw new OperationCanceledException(cancelled.Token));
        var store = new ReadHistoryStore(contexts, Options.Create(new KastenOptions()), TimeProvider.System, NullLogger<ReadHistoryStore>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.TrendAsync(Guid.NewGuid(), 7, cancelled.Token));
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class HistoryTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private const string Secret = "eyJhbGciOiJSUzI1NiJ9.e30.aGlzdG9yeS1zZWNyZXQtdG9rZW4";

    private IDbContextFactory<ReadHistoryDbContext> Contexts => host.Services.GetRequiredService<IDbContextFactory<ReadHistoryDbContext>>();

    private async Task<List<ReadRecord>> RowsAsync(Guid clusterId)
    {
        await using var db = await Contexts.CreateDbContextAsync();
        return await db.Reads.AsNoTracking().Where(row => row.ClusterId == clusterId).OrderBy(row => row.ReadAt).ToListAsync();
    }

    private async Task AddAsync(Guid clusterId, DateTimeOffset at, HealthState health = HealthState.Healthy, int failed = 0, int completed = 0)
    {
        await using var db = await Contexts.CreateDbContextAsync();
        db.Reads.Add(new ReadRecord { ClusterId = clusterId, ReadAt = at, Health = health, BackupFailed = failed, BackupCompleted = completed });
        await db.SaveChangesAsync();
    }

    private async Task RunJobAsync()
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ClusterStatusJob>().RunAsync(CancellationToken.None);
    }

    private async Task<(ClusterSummary Cluster, FakeKubernetes Fake)> NewClusterAsync(string name, string? token = null)
    {
        var now = DateTimeOffset.UtcNow;
        var fake = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now));
        var cluster = await host.CreateAsync(new ClusterInput(name, fake.Endpoint(), null, token ?? KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem));
        return (cluster, fake);
    }

    [Fact]
    public async Task A_refresh_records_one_row_with_counts_and_names_only()
    {
        var (cluster, fake) = await NewClusterAsync("history-refresh");
        await using var _ = fake;

        var status = await host.StatusAsync(cluster.Id);
        await host.StatusAsync(cluster.Id);

        var rows = await RowsAsync(cluster.Id);
        Assert.Equal(2, rows.Count);
        var row = rows[0];
        Assert.Equal(status.CheckedAt, row.ReadAt, TimeSpan.FromSeconds(1));
        Assert.Equal(HealthState.Critical, row.Health);
        Assert.Equal([HealthReason.ActionsFailed, HealthReason.ProfileInvalid], row.Reasons);
        Assert.Equal((0, 1, 1), (row.RunFailed, row.RunCompleted, row.RunSkipped));
        Assert.Equal((1, 1, 0), (row.BackupFailed, row.BackupCompleted, row.BackupSkipped));
        Assert.Equal((0, 7, 0), (row.ExportFailed, row.ExportCompleted, row.ExportSkipped));
        Assert.Equal((3, 1, "9.0.13"), (row.PolicyCount, row.PausedPolicyCount, row.K10Version));
        Assert.False(row.HadSectionErrors);
    }

    [Fact]
    public async Task A_cluster_that_cannot_be_read_is_recorded_with_no_counts()
    {
        int port;
        await using (var gone = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(DateTimeOffset.UtcNow)))
        {
            port = gone.Port;
        }

        var cluster = await host.CreateAsync(new ClusterInput("history-gone", $"https://localhost:{port}", null, KastenSamples.Token(DateTimeOffset.UtcNow.AddDays(60)), TestPki.Shared.CaPem));
        await host.StatusAsync(cluster.Id);

        var row = Assert.Single(await RowsAsync(cluster.Id));
        Assert.Equal([HealthReason.ClusterUnreadable], row.Reasons);
        Assert.Null(row.FailedTotal);
        Assert.Null(row.PolicyCount);
        Assert.True(row.HadSectionErrors);
    }

    [Fact]
    public async Task The_job_records_one_row_per_read_cluster()
    {
        var (cluster, fake) = await NewClusterAsync("history-job");
        await using var _ = fake;

        await RunJobAsync();
        await RunJobAsync();

        Assert.Equal(2, (await RowsAsync(cluster.Id)).Count);
    }

    [Fact]
    public async Task The_job_prunes_the_reads_older_than_the_retention()
    {
        var (cluster, fake) = await NewClusterAsync("history-prune");
        await using var _ = fake;
        var now = DateTimeOffset.UtcNow;
        await AddAsync(cluster.Id, now.AddDays(-31));
        await AddAsync(cluster.Id, now.AddDays(-45));
        await AddAsync(cluster.Id, now.AddDays(-29));

        await RunJobAsync();


        // The 29 day row stays, and the job's own read of the cluster adds one.
        var rows = await RowsAsync(cluster.Id);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.True(row.ReadAt > now.AddDays(-30)));
        Assert.Contains(rows, row => row.ReadAt < now.AddDays(-28));
    }

    [Fact]
    public async Task A_retention_below_30_days_still_keeps_30_days_of_reads()
    {
        var cluster = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await AddAsync(cluster, now.AddDays(-29));
        await AddAsync(cluster, now.AddDays(-31));
        var store = new ReadHistoryStore(Contexts, Options.Create(new KastenOptions { HistoryDays = 7 }), TimeProvider.System, NullLogger<ReadHistoryStore>.Instance);

        await store.PruneAsync(CancellationToken.None);

        var kept = Assert.Single(await RowsAsync(cluster));
        Assert.True(kept.ReadAt > now.AddDays(-30));
    }

    [Fact]
    public async Task Removing_a_cluster_deletes_its_rows_and_only_its_rows()
    {
        var (removed, first) = await NewClusterAsync("history-removed");
        await using var _ = first;
        var (kept, second) = await NewClusterAsync("history-kept");
        await using var __ = second;
        await host.StatusAsync(removed.Id);
        await host.StatusAsync(kept.Id);

        using (await host.SendAsync(HttpMethod.Delete, $"{Api.Clusters}/{removed.Id}", PluginTestUsers.ProviderAdmin))
        {
        }

        Assert.Empty(await RowsAsync(removed.Id));
        Assert.Single(await RowsAsync(kept.Id));
    }

    [Fact]
    public async Task The_job_deletes_the_rows_of_a_cluster_that_is_no_longer_configured()
    {
        var unknown = Guid.NewGuid();
        await AddAsync(unknown, DateTimeOffset.UtcNow.AddHours(-1));

        await RunJobAsync();

        Assert.Empty(await RowsAsync(unknown));
    }

    [Fact]
    public async Task The_overview_falls_back_to_the_history_when_the_cache_is_empty_and_raises_no_alarm()
    {
        var (cluster, fake) = await NewClusterAsync("history-overview");
        await using var _ = fake;
        var status = await host.StatusAsync(cluster.Id);
        host.Services.GetRequiredService<ClusterStatusCache>().Remove(cluster.Id);
        host.Alarms.ClearReceivedCalls();

        using var response = await host.SendAsync(HttpMethod.Get, Api.Overview, TrustedPluginHost.ProviderOperator);
        var row = (await response.ReadAsync<List<ClusterOverview>>()).Single(overview => overview.Id == cluster.Id);

        Assert.True(row.FromHistory);
        Assert.Equal(status.CheckedAt, row.CheckedAt!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(HealthState.Critical, row.Health.State);
        Assert.Equal([HealthReason.ActionsFailed, HealthReason.ProfileInvalid], row.Health.Reasons);
        Assert.Equal(("9.0.13", 3, 1, 1, 9), (row.K10Version, row.PolicyCount, row.PausedPolicyCount, row.FailedActions, row.CompletedActions));
        // The history does not keep the license: no node count until the first read.
        Assert.Equal((null, null), (row.NodeCount, row.NodeLimit));
        Assert.Empty(host.Alarms.ReceivedCalls());

        // A read puts the cache back, and the row is live again.
        await host.StatusAsync(cluster.Id);
        using var again = await host.SendAsync(HttpMethod.Get, Api.Overview, TrustedPluginHost.ProviderOperator);
        Assert.False((await again.ReadAsync<List<ClusterOverview>>()).Single(overview => overview.Id == cluster.Id).FromHistory);
    }

    [Fact]
    public async Task The_details_fall_back_to_the_history_when_the_cache_is_empty_and_raise_no_alarm()
    {
        var (cluster, fake) = await NewClusterAsync("history-details");
        await using var _ = fake;
        var live = await host.StatusAsync(cluster.Id);
        host.Services.GetRequiredService<ClusterStatusCache>().Remove(cluster.Id);
        host.Alarms.ClearReceivedCalls();

        using var response = await host.SendAsync(HttpMethod.Get, $"{Api.Clusters}/{cluster.Id}/status", TrustedPluginHost.ProviderOperator);
        var detail = await response.ReadAsync<ClusterDetail>();

        Assert.True(detail.FromHistory);
        Assert.Null(detail.Status);
        Assert.Equal(live.CheckedAt, detail.CheckedAt!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal("9.0.13", detail.K10Version);
        Assert.Equal(HealthState.Critical, detail.Health.State);
        Assert.Equal([HealthReason.ActionsFailed, HealthReason.ProfileInvalid], detail.Health.Reasons);
        Assert.Equal(cluster.Id, detail.Cluster.Id);
        Assert.Empty(host.Alarms.ReceivedCalls());

        // A read puts the cache back: the details are live again, with the full status.
        await host.StatusAsync(cluster.Id);
        using var again = await host.SendAsync(HttpMethod.Get, $"{Api.Clusters}/{cluster.Id}/status", TrustedPluginHost.ProviderOperator);
        var liveDetail = await again.ReadAsync<ClusterDetail>();
        Assert.False(liveDetail.FromHistory);
        Assert.NotNull(liveDetail.Status);
        Assert.Null(liveDetail.CheckedAt);
    }

    [Fact]
    public async Task The_details_of_a_cluster_with_no_history_and_no_read_have_no_status_and_are_not_from_history()
    {
        var created = await host.CreateAsync(new ClusterInput("history-details-none", "https://api.history-details-none.example:6443", null, "token", null));

        using var response = await host.SendAsync(HttpMethod.Get, $"{Api.Clusters}/{created.Id}/status", TrustedPluginHost.ProviderOperator);
        var detail = await response.ReadAsync<ClusterDetail>();

        Assert.Equal((HealthState.Unknown, false), (detail.Health.State, detail.FromHistory));
        Assert.Null(detail.Status);
        Assert.Null(detail.CheckedAt);
    }

    [Fact]
    public async Task A_cluster_with_no_history_and_no_read_stays_unknown()
    {
        var created = await host.CreateAsync(new ClusterInput("history-none", "https://api.history-none.example:6443", null, "token", null));

        using var response = await host.SendAsync(HttpMethod.Get, Api.Overview, TrustedPluginHost.ProviderOperator);
        var row = (await response.ReadAsync<List<ClusterOverview>>()).Single(overview => overview.Id == created.Id);

        Assert.Equal((HealthState.Unknown, false), (row.Health.State, row.FromHistory));
        Assert.Null(row.CheckedAt);
    }

    [Fact]
    public async Task The_token_is_not_in_the_history_file()
    {
        var (cluster, fake) = await NewClusterAsync("history-secret", Secret);
        await using var _ = fake;
        await host.StatusAsync(cluster.Id);

        var files = Directory.GetFiles(host.DataRoot, "kasten-history.db*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        var bytes = files.Select(file =>
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }).ToList();
        Assert.Contains(bytes, content => content.AsSpan().IndexOf("9.0.13"u8) >= 0);
        Assert.DoesNotContain(bytes, content => content.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(Secret)) >= 0);
        Assert.DoesNotContain(bytes, content => content.AsSpan().IndexOf("Failed to snapshot volume"u8) >= 0);
    }

    [Fact]
    public async Task The_migration_matches_the_model()
    {
        await using var db = await Contexts.CreateDbContextAsync();

        Assert.False(db.Database.HasPendingModelChanges(), "The model changed: add a migration (docs/development.md).");
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    /// <summary>
    /// The steps of the SDK purge (release, delete the files under the data directory, restore) without the
    /// endpoint itself, which only VSPC can call. Not tested: the endpoint and the deletion of the other files.
    /// </summary>
    [Fact]
    public async Task The_history_survives_a_purge_of_its_file()
    {
        var (cluster, fake) = await NewClusterAsync("history-purge");
        await using var _ = fake;
        await host.StatusAsync(cluster.Id);
        var owners = host.Services.GetServices<IPluginLocalDataOwner>().ToList();
        Assert.NotEmpty(owners);

        foreach (var owner in owners)
        {
            await owner.ReleaseLocalDataAsync(CancellationToken.None);
        }

        foreach (var file in Directory.GetFiles(host.DataRoot, "kasten-history.db*", SearchOption.AllDirectories))
        {
            File.Delete(file);
        }

        foreach (var owner in owners)
        {
            await owner.RestoreLocalDataAsync(CancellationToken.None);
        }

        using var ready = await host.Client.GetAsync("/api/v1/service/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Empty(await RowsAsync(cluster.Id));

        host.Services.GetRequiredService<ClusterStatusCache>().Remove(cluster.Id);
        using var overview = await host.SendAsync(HttpMethod.Get, Api.Overview, TrustedPluginHost.ProviderOperator);
        Assert.Equal(HealthState.Unknown, (await overview.ReadAsync<List<ClusterOverview>>()).Single(row => row.Id == cluster.Id).Health.State);

        await host.StatusAsync(cluster.Id);
        Assert.Single(await RowsAsync(cluster.Id));
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class HistoryRouteTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private IDbContextFactory<ReadHistoryDbContext> Contexts => host.Services.GetRequiredService<IDbContextFactory<ReadHistoryDbContext>>();

    private static string HistoryPath(Guid id, string? days = null) => $"{Api.Clusters}/{id}/history{(days is null ? string.Empty : $"?days={days}")}";

    [Fact]
    public async Task The_trend_gives_the_daily_series_of_the_period()
    {
        var cluster = await host.CreateAsync(new ClusterInput("trend", "https://api.trend.example:6443", null, "token", null));
        var today = DateTimeOffset.UtcNow.UtcDateTime.Date;
        await using (var db = await Contexts.CreateDbContextAsync())
        {
            ReadRecord Read(DateTime at, HealthState health, int failed, int completed) =>
                new() { ClusterId = cluster.Id, ReadAt = new DateTimeOffset(at, TimeSpan.Zero), Health = health, BackupFailed = failed, BackupCompleted = completed, RunCompleted = 1 };

            db.Reads.AddRange(
                Read(today.AddDays(-1).AddHours(1), HealthState.Healthy, 0, 3),
                Read(today.AddDays(-1).AddHours(2), HealthState.Warning, 1, 4),
                Read(today.AddDays(-10).AddHours(2), HealthState.Critical, 5, 5));
            await db.SaveChangesAsync();
        }

        using var week = await host.SendAsync(HttpMethod.Get, HistoryPath(cluster.Id, "7"), TrustedPluginHost.ProviderOperator);
        var seven = await week.ReadAsync<ClusterHistory>();
        Assert.Equal((cluster.Id, 7, 7, 2), (seven.ClusterId, seven.Days, seven.Series.Count, seven.Reads));
        var yesterday = seven.Series[^2];
        Assert.Equal((HealthState.Warning, 1, 5), (yesterday.Worst!.Value, yesterday.Failed!.Value, yesterday.Completed!.Value));
        Assert.Equal(5d / 6d, seven.SuccessRate!.Value, 6);

        using var month = await host.SendAsync(HttpMethod.Get, HistoryPath(cluster.Id, "30"), PluginTestUsers.ProviderAdmin);
        var thirty = await month.ReadAsync<ClusterHistory>();
        Assert.Equal((30, 3), (thirty.Series.Count, thirty.Reads));
        Assert.Equal(HealthState.Critical, thirty.Series[^11].Worst);

        using var byDefault = await host.SendAsync(HttpMethod.Get, HistoryPath(cluster.Id), PluginTestUsers.ProviderAdmin);
        Assert.Equal(7, (await byDefault.ReadAsync<ClusterHistory>()).Days);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("5")]
    [InlineData("14")]
    [InlineData("-7")]
    [InlineData("abc")]
    public async Task Another_period_than_7_or_30_is_a_400_in_the_VSPC_error_body(string days)
    {
        var cluster = await host.CreateAsync(new ClusterInput($"trend-{days}", $"https://api.trend-{days.Replace("-", "m")}.example:6443", null, "token", null));

        using var response = await host.SendAsync(HttpMethod.Get, HistoryPath(cluster.Id, days), PluginTestUsers.ProviderAdmin);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.ReadErrorAsync();
        Assert.Equal((400, "logical"), (error.Code, error.Type));
    }

    [Fact]
    public async Task An_unknown_cluster_is_a_404_in_the_VSPC_error_body()
    {
        using var response = await host.SendAsync(HttpMethod.Get, HistoryPath(Guid.NewGuid(), "7"), PluginTestUsers.ProviderAdmin);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(404, (await response.ReadErrorAsync()).Code);
    }

    /// <summary>
    /// The history file is released (as in the SDK purge) and replaced by bytes that are not a database; a new connection
    /// then fails on its first statement. The file is deleted and restored afterwards, which empties the history of this host.
    /// </summary>
    [Fact]
    public async Task A_history_that_cannot_be_used_is_a_503_in_the_VSPC_error_body_and_the_service_recovers()
    {
        var cluster = await host.CreateAsync(new ClusterInput("trend-broken", "https://api.trend-broken.example:6443", null, "token", null));
        var owners = host.Services.GetServices<IPluginLocalDataOwner>().ToList();
        foreach (var owner in owners)
        {
            await owner.ReleaseLocalDataAsync(CancellationToken.None);
        }

        try
        {
            foreach (var file in Directory.GetFiles(host.DataRoot, ReadHistoryDbContext.FileName + "*", SearchOption.AllDirectories))
            {
                await File.WriteAllBytesAsync(file, System.Text.Encoding.ASCII.GetBytes(new string('x', 4096)));
            }

            using var response = await host.SendAsync(HttpMethod.Get, HistoryPath(cluster.Id, "7"), PluginTestUsers.ProviderAdmin);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(503, (await response.ReadErrorAsync()).Code);
        }
        finally
        {
            // The failed request left a pooled connection on the bad file.
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var file in Directory.GetFiles(host.DataRoot, ReadHistoryDbContext.FileName + "*", SearchOption.AllDirectories))
            {
                File.Delete(file);
            }

            foreach (var owner in owners)
            {
                await owner.RestoreLocalDataAsync(CancellationToken.None);
            }
        }

        using var recovered = await host.SendAsync(HttpMethod.Get, HistoryPath(cluster.Id, "7"), PluginTestUsers.ProviderAdmin);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }
}

/// <summary>
/// The history queries read through an index, and no query sorts in memory (docs/dotnet/service.md "Indexes" and
/// docs/dotnet/testing.md "The scale test" of the SDK). The plan notices a dropped index at once, where a time budget
/// would only notice it on a large file.
/// </summary>
[Collection(PluginHostCollection.Name)]
public sealed class HistoryIndexTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private IDbContextFactory<ReadHistoryDbContext> Contexts => host.Services.GetRequiredService<IDbContextFactory<ReadHistoryDbContext>>();

    /// <summary>
    /// The <c>detail</c> column of EXPLAIN QUERY PLAN for the SQL EF Core generates for the query. <c>ToQueryString</c>
    /// writes the parameters as <c>.param set @name value</c> lines, which are bound here.
    /// </summary>
    private static async Task<string> PlanAsync(ReadHistoryDbContext db, string queryString)
    {
        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        var sql = new List<string>();
        foreach (var line in queryString.Split('\n').Select(line => line.TrimEnd('\r')))
        {
            if (line.StartsWith(".param set ", StringComparison.Ordinal))
            {
                var parts = line[".param set ".Length..].Split(' ', 2);
                var parameter = command.CreateParameter();
                parameter.ParameterName = parts[0];
                parameter.Value = parts[1].Trim('\'');
                command.Parameters.Add(parameter);
            }
            else
            {
                sql.Add(line);
            }
        }

        command.CommandText = "EXPLAIN QUERY PLAN " + string.Join('\n', sql);
        var details = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            details.Add(reader.GetString(3));
        }

        return string.Join(" | ", details);
    }

    private static void AssertIndexed(string plan, string index)
    {
        Assert.Contains("SEARCH", plan);
        Assert.Contains(index, plan);
        Assert.DoesNotContain("SCAN", plan);
        Assert.DoesNotContain("TEMP B-TREE", plan);
    }

    [Fact]
    public async Task The_trend_the_latest_read_and_the_prune_use_an_index_and_never_sort_in_memory()
    {
        await using var db = await Contexts.CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        var now = DateTimeOffset.UtcNow;

        AssertIndexed(
            await PlanAsync(db, ReadHistoryStore.TrendQuery(db, Guid.NewGuid(), now.AddDays(-29)).ToQueryString()),
            "IX_Reads_ClusterId_ReadAt_Id");
        AssertIndexed(
            await PlanAsync(db, ReadHistoryStore.LatestQuery(db, Guid.NewGuid()).ToQueryString()),
            "IX_Reads_ClusterId_ReadAt_Id");
        AssertIndexed(
            await PlanAsync(db, ReadHistoryStore.OlderThanQuery(db, now.AddDays(-30)).ToQueryString()),
            "IX_Reads_ReadAt_Id");

        // The prune runs the same predicate as a DELETE.
        var delete = await PlanAsync(db, ".param set @cutoff '2026-01-01 00:00:00'\nDELETE FROM \"Reads\" WHERE \"ReadAt\" < @cutoff");
        AssertIndexed(delete, "IX_Reads_ReadAt_Id");
    }
}
