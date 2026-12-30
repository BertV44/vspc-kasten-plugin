using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Veeam.VSPC.Plugin.SDK.Alarms;
using Veeam.VSPC.Plugin.SDK.Status;
using Veeam.VSPC.Plugin.SDK.Testing;
using VspcKastenPlugin.Controllers;
using VspcKastenPlugin.Kasten;
using Xunit;

namespace VspcKastenPlugin.Tests;

[Collection(PluginHostCollection.Name)]
public sealed class ForwardedCallGuardTests(PluginHost host) : IClassFixture<PluginHost>
{
    [Theory]
    [InlineData("GET", "/api/v1/service/health")]
    [InlineData("GET", "/api/v1/service/ready")]
    [InlineData("GET", "/api/v1/service/logs")]
    [InlineData("DELETE", "/api/v1/service/localdata")]
    [InlineData("GET", "/api/v1/service/configuration")]
    [InlineData("GET", "/content/any/any/ui-content/index.html")]
    [InlineData("GET", "/CONTENT/x")]
    public async Task A_forwarded_browser_call_to_a_service_endpoint_is_refused(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Calls to the plugin API always come forwarded: the guard must not touch them.</summary>
    [Fact]
    public async Task A_forwarded_call_to_the_plugin_API_reaches_the_authorization()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Api.Clusters);
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class StatusJobTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private KastenStatusSource StatusSource => host.Services.GetServices<IPluginStatusSource>().OfType<KastenStatusSource>().Single();

    private async Task RunJobAsync()
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ClusterStatusJob>().RunAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_job_fills_the_overview_and_the_plugin_card_tells_plugin_problems_only()
    {
        Assert.Equal(PluginConfigurationStatus.NotConfigured, (await StatusSource.GetStatusAsync()).Status);

        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now));
        var good = await host.CreateAsync(new ClusterInput("reachable", cluster.Endpoint(), null, KastenSamples.Token(now.AddDays(10)), TestPki.Shared.CaPem));
        int port;
        await using (var gone = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now)))
        {
            port = gone.Port;
        }

        var bad = await host.CreateAsync(new ClusterInput("gone", $"https://localhost:{port}", null, KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem));

        await RunJobAsync();

        using var response = await host.SendAsync(HttpMethod.Get, Api.Overview, TrustedPluginHost.ProviderOperator);
        var overview = await response.ReadAsync<List<ClusterOverview>>();
        var reachable = overview.Single(row => row.Id == good.Id);
        Assert.Equal(HealthState.Critical, reachable.Health.State);
        Assert.Equal(
            [HealthReason.TokenExpiringSoon, HealthReason.ActionsFailed, HealthReason.ProfileInvalid],
            reachable.Health.Reasons);
        Assert.Equal(("9.0.13", 3, 1, 1), (reachable.K10Version, reachable.PolicyCount, reachable.PausedPolicyCount, reachable.FailedActions));
        Assert.NotNull(reachable.CheckedAt);
        Assert.Equal((1L, 505L), (reachable.NodeCount, reachable.NodeLimit));
        var unreachable = overview.Single(row => row.Id == bad.Id);
        Assert.Equal([HealthReason.ClusterUnreadable], unreachable.Health.Reasons);
        Assert.Equal((null, null), (unreachable.NodeCount, unreachable.NodeLimit));

        // The card: the unreadable cluster and the token to renew, not the failed backup on the cluster.
        // Each cluster has an alarm that VSPC took, which tells these issues: ConfigurationFailed, so that
        // VSPC does not raise its "Plugin state" alarm for the same problems.
        var card = await StatusSource.GetStatusAsync();
        Assert.Equal(PluginConfigurationStatus.ConfigurationFailed, card.Status);
        Assert.Equal(
            [(KastenStatusSource.TokenExpiringCode, PluginIssueLevel.Warning), (KastenStatusSource.ClusterUnreadableCode, PluginIssueLevel.Error)],
            card.Issues.Select(issue => (issue.Code, issue.Level)).OrderBy(issue => issue.Level));

        // The cached detail, without reading the cluster again.
        var requests = cluster.Requests.Count;
        using var detail = await host.SendAsync(HttpMethod.Get, $"{Api.Clusters}/{good.Id}/status", TrustedPluginHost.ProviderOperator);
        Assert.Equal(HealthState.Critical, (await detail.ReadAsync<ClusterDetail>()).Health.State);
        Assert.Equal(requests, cluster.Requests.Count);

        // A removed cluster leaves the overview and the card.
        using (await host.SendAsync(HttpMethod.Delete, $"{Api.Clusters}/{bad.Id}", PluginTestUsers.ProviderAdmin))
        {
        }

        Assert.DoesNotContain(await StatusSource.GetStatusAsync() is { } after ? after.Issues : [], issue => issue.Code == KastenStatusSource.ClusterUnreadableCode);
    }
}

public sealed class HealthRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly KastenOptions Options = new();
    private static readonly TokenInfo GoodToken = new(TokenState.Valid, Now.AddDays(60), true);

    private static ClusterStatus Status(
        ReadError? policiesError = null,
        ReadError? reportError = null,
        string? policyValidation = "Success",
        string? license = "Valid",
        DateTimeOffset? reportTime = null,
        IReadOnlyDictionary<string, int>? backups = null,
        bool truncated = false,
        RestorePointSection? restorePoints = null) => new(
            Guid.NewGuid(),
            "cluster",
            Now,
            GoodToken,
            reportError is null
                ? new ReportSection(new ReportSummary("r", reportTime ?? Now.AddHours(-12), "9.0.13", "c", new LicensingSummary(license, null, 1, 10, null), null), false, null)
                : new ReportSection(null, false, reportError),
            policiesError is null
                ? new Section<PolicyStatus>([new PolicyStatus("p", "@daily", false, ["backup"], policyValidation, null)], truncated, null)
                : new Section<PolicyStatus>(null, false, policiesError),
            new Section<ProfileStatus>([new ProfileStatus("loc", "Location", "Success")], false, null),
            [new ActionSummary("backup", Now.AddDays(-1), backups ?? new Dictionary<string, int> { ["Complete"] = 3 }, [], false, null)],
            restorePoints);

    private static ClusterHealth Evaluate(ClusterStatus status, TokenInfo? token = null) =>
        ClusterHealthRules.Evaluate(status, token ?? GoodToken, Options, Now);

    [Fact]
    public void Fresh_restore_points_and_a_read_without_them_are_healthy()
    {
        var fresh = new RestorePointSection([new RestorePointNamespace("shop", Now.AddHours(-1), 2, ["daily"], false)], false, false, 1, 0, null);
        Assert.Equal(HealthState.Healthy, Evaluate(Status(restorePoints: fresh)).State);
        Assert.Equal(HealthState.Healthy, Evaluate(Status(restorePoints: null)).State);
    }

    [Fact]
    public void A_clean_read_is_healthy() => Assert.Equal(new ClusterHealth(HealthState.Healthy, []).State, Evaluate(Status()).State);

    public static TheoryData<string, HealthState, HealthReason> Cases => new()
    {
        { "unreachable", HealthState.Critical, HealthReason.ClusterUnreadable },
        { "untrusted", HealthState.Critical, HealthReason.ClusterUnreadable },
        { "rejected", HealthState.Critical, HealthReason.TokenRejected },
        { "forbidden", HealthState.Warning, HealthReason.ReadIncomplete },
        { "truncated", HealthState.Warning, HealthReason.ReadIncomplete },
        { "failed", HealthState.Critical, HealthReason.ActionsFailed },
        { "retrying", HealthState.Warning, HealthReason.ActionsRetrying },
        { "policy", HealthState.Warning, HealthReason.PolicyInvalid },
        { "license", HealthState.Critical, HealthReason.LicenseNotValid },
        { "old-report", HealthState.Warning, HealthReason.ReportMissingOrOld },
        { "expiring", HealthState.Warning, HealthReason.TokenExpiringSoon },
        { "expired", HealthState.Critical, HealthReason.TokenRejected },
        { "stale-restore-points", HealthState.Warning, HealthReason.RestorePointsStale },
        { "restore-points-forbidden", HealthState.Warning, HealthReason.ReadIncomplete },
        { "restore-points-truncated", HealthState.Warning, HealthReason.ReadIncomplete },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_rule_gives_its_reason_and_level(string name, HealthState state, HealthReason reason)
    {
        var (status, token) = name switch
        {
            "unreachable" => (Status(policiesError: new ReadError(ReadErrorKind.Unreachable)), GoodToken),
            "untrusted" => (Status(policiesError: new ReadError(ReadErrorKind.CertificateUntrusted)), GoodToken),
            "rejected" => (Status(policiesError: new ReadError(ReadErrorKind.TokenRejected, 401)), GoodToken),
            "forbidden" => (Status(reportError: new ReadError(ReadErrorKind.Forbidden, 403)), GoodToken),
            "truncated" => (Status(truncated: true), GoodToken),
            "failed" => (Status(backups: new Dictionary<string, int> { ["Complete"] = 2, ["Failed"] = 1 }), GoodToken),
            "retrying" => (Status(backups: new Dictionary<string, int> { ["AttemptFailed"] = 1 }), GoodToken),
            "policy" => (Status(policyValidation: "Failed"), GoodToken),
            "license" => (Status(license: "Expired"), GoodToken),
            "old-report" => (Status(reportTime: Now.AddHours(-49)), GoodToken),
            "expiring" => (Status(), new TokenInfo(TokenState.ExpiringSoon, Now.AddDays(3), true)),
            "expired" => (Status(), new TokenInfo(TokenState.Expired, Now.AddDays(-1), true)),
            "stale-restore-points" => (Status(restorePoints: new RestorePointSection(
                [new RestorePointNamespace("shop", Now.AddHours(-49), 2, ["daily"], true)], false, false, 1, 1, null)), GoodToken),
            // A missing right on restore points is a partial read like any other section, never an unreadable cluster.
            "restore-points-forbidden" => (Status(restorePoints: new RestorePointSection(null, false, false, 0, 0, new ReadError(ReadErrorKind.Forbidden, 403))), GoodToken),
            "restore-points-truncated" => (Status(restorePoints: new RestorePointSection([], true, false, 0, 0, null)), GoodToken),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        var health = Evaluate(status, token);

        Assert.Equal(state, health.State);
        Assert.Equal([reason], health.Reasons);
    }
}

/// <summary>
/// The JSON names the UI reads (src/UI/src/api.ts), exactly as the service writes them: a rename on
/// either side breaks this test rather than the page.
/// </summary>
[Collection(PluginHostCollection.Name)]
public sealed class UiContractTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private static System.Text.Json.JsonElement At(System.Text.Json.JsonElement element, params string[] path)
    {
        foreach (var name in path)
        {
            Assert.True(element.TryGetProperty(name, out element), $"missing {name}");
        }

        return element;
    }

    [Fact]
    public async Task The_service_writes_the_names_the_UI_reads()
    {
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now));
        var created = await host.CreateAsync(new ClusterInput("contract", cluster.Endpoint(), null, KastenSamples.Token(now.AddDays(10)), TestPki.Shared.CaPem));

        using var refresh = await host.SendAsync(HttpMethod.Post, $"{Api.Clusters}/{created.Id}/refresh", PluginTestUsers.ProviderAdmin);
        using var detail = System.Text.Json.JsonDocument.Parse(await refresh.Content.ReadAsStringAsync());
        var root = detail.RootElement;
        Assert.Equal(created.Id.ToString(), At(root, "cluster", "id").GetString());
        Assert.StartsWith("-----BEGIN CERTIFICATE-----", At(root, "cluster", "caCertificatePem").GetString());
        Assert.Equal("ExpiringSoon", At(root, "cluster", "token", "state").GetString());
        At(root, "cluster", "token", "expiresAt");
        Assert.True(At(root, "cluster", "token", "fromClaim").GetBoolean());
        Assert.Equal("Critical", At(root, "health", "state").GetString());
        Assert.Contains("ActionsFailed", At(root, "health", "reasons").EnumerateArray().Select(reason => reason.GetString()));
        var status = At(root, "status");
        At(status, "checkedAt");
        Assert.Equal("9.0.13", At(status, "report", "latest", "k10Version").GetString());
        Assert.Equal(505, At(status, "report", "latest", "licensing", "nodeLimit").GetInt32());
        Assert.Equal(73, At(status, "report", "latest", "compliance", "unmanagedCount").GetInt32());
        At(status, "report", "latest", "reportTime");
        Assert.False(At(status, "policies", "truncated").GetBoolean());
        var policy = At(status, "policies", "items").EnumerateArray().First(item => At(item, "name").GetString() == "daily-apps");
        Assert.Equal("Complete", At(policy, "lastRun", "state").GetString());
        At(policy, "lastRun", "startTime");
        Assert.False(At(policy, "paused").GetBoolean());
        Assert.Equal("Failed", At(status, "profiles", "items").EnumerateArray().Single(item => At(item, "name").GetString() == "vsphere").GetProperty("validation").GetString());
        var restorePoints = At(status, "restorePoints");
        Assert.Equal(3, At(restorePoints, "namespaceCount").GetInt32());
        Assert.Equal(0, At(restorePoints, "staleCount").GetInt32());
        Assert.False(At(restorePoints, "truncated").GetBoolean());
        Assert.False(At(restorePoints, "capped").GetBoolean());
        var shop = At(restorePoints, "items").EnumerateArray().Single(item => At(item, "namespace").GetString() == "shop");
        Assert.Equal(2, At(shop, "count").GetInt32());
        Assert.Equal("daily-apps", At(shop, "policies").EnumerateArray().Single().GetString());
        Assert.False(At(shop, "stale").GetBoolean());
        At(shop, "newest");
        var backup = At(status, "actions").EnumerateArray().Single(item => At(item, "kind").GetString() == "backup");
        Assert.Equal(1, At(backup, "byState", "Failed").GetInt32());
        var failure = At(backup, "failures").EnumerateArray().Single();
        Assert.Equal("billing", At(failure, "appNamespace").GetString());
        Assert.Equal("Failed to snapshot volume", At(failure, "error").GetString());

        using var overviewResponse = await host.SendAsync(HttpMethod.Get, Api.Overview, PluginTestUsers.ProviderAdmin);
        using var overview = System.Text.Json.JsonDocument.Parse(await overviewResponse.Content.ReadAsStringAsync());
        var row = overview.RootElement.EnumerateArray().Single(item => At(item, "id").GetString() == created.Id.ToString());
        foreach (var name in new[] { "name", "endpoint", "checkedAt", "k10Version", "policyCount", "pausedPolicyCount", "failedActions", "completedActions", "nodeCount", "nodeLimit" })
        {
            At(row, name);
        }

        Assert.Equal("Critical", At(row, "health", "state").GetString());
        Assert.False(At(row, "fromHistory").GetBoolean());

        using var historyResponse = await host.SendAsync(HttpMethod.Get, $"{Api.Clusters}/{created.Id}/history?days=7", PluginTestUsers.ProviderAdmin);
        using var history = System.Text.Json.JsonDocument.Parse(await historyResponse.Content.ReadAsStringAsync());
        var trend = history.RootElement;
        Assert.Equal(7, At(trend, "days").GetInt32());
        Assert.Equal(1, At(trend, "reads").GetInt32());
        At(trend, "from");
        At(trend, "to");
        Assert.Equal(9d / 10d, At(trend, "successRate").GetDouble(), 6);
        // The day of the read itself, not "today": a test that crosses UTC midnight between the refresh and this request
        // would otherwise compare with an empty new day.
        var readDay = At(status, "checkedAt").GetDateTimeOffset().UtcDateTime.ToString("yyyy-MM-dd");
        var today = At(trend, "series").EnumerateArray().Single(day => At(day, "date").GetString() == readDay);
        Assert.Equal(("Critical", 1, 9), (At(today, "worst").GetString(), At(today, "failed").GetInt32(), At(today, "completed").GetInt32()));
        Assert.False(At(trend, "series").EnumerateArray().First().TryGetProperty("worst", out _));
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class ClusterAlarmTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    [Fact]
    public void The_template_is_stable_and_the_id_has_no_colon()
    {
        var templates = new ClusterAlarmTemplates().Build();
        Assert.Equal(["kasten.cluster-health", "kasten.policy-failed"], templates.Select(item => item.TemplateId));
        var template = templates[0];
        Assert.Equal("kasten.cluster-health", template.TemplateId);
        var id = ClusterAlarmTemplates.ActivationId(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"));
        Assert.Equal("kasten.cluster-health.0f8fad5bd9cb469fa16570867728950e", id);
        Assert.DoesNotContain(':', id);
    }

    [Fact]
    public async Task A_critical_cluster_raises_an_error_and_a_healthy_read_resolves_it()
    {
        var now = DateTimeOffset.UtcNow;
        var healthy = false;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, context =>
            healthy ? HealthyCluster(now)(context) : KastenSamples.Cluster(now)(context));
        var added = await host.CreateAsync(new ClusterInput("alarmed", cluster.Endpoint(), null, KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem));
        var activationId = ClusterAlarmTemplates.ActivationId(added.Id);

        await host.RefreshAsync(added.Id);

        await host.Alarms.Received(1).ActivateAsync(
            activationId,
            ClusterAlarmTemplates.ClusterHealthTemplateId,
            "Kasten cluster alarmed: Critical",
            PluginAlarmSeverity.Error,
            Arg.Is<string>(text => text.Contains("Actions failed") && text.Contains("A profile does not validate")),
            added.Id.ToString(),
            "alarmed",
            ClusterAlarmTemplates.ObjectType,
            null,
            Arg.Any<DateTimeOffset?>(),
            Arg.Any<CancellationToken>());

        healthy = true;
        await host.RefreshAsync(added.Id);
        await host.Alarms.Received(1).ResolveAsync(activationId, Arg.Any<string>(), Arg.Any<CancellationToken>());

        host.Alarms.ClearReceivedCalls();
        using (await host.SendAsync(HttpMethod.Delete, $"{Api.Clusters}/{added.Id}", PluginTestUsers.ProviderAdmin))
        {
        }

        await host.Alarms.Received(1).ResolveAsync(activationId, Arg.Is<string>(text => text.Contains("removed")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_failed_alarm_call_does_not_fail_the_read()
    {
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now));
        var added = await host.CreateAsync(new ClusterInput("refused", cluster.Endpoint(), null, KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem));
        host.Alarms
            .ActivateAsync(ClusterAlarmTemplates.ActivationId(added.Id), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("VSPC did not answer"));

        var detail = await host.RefreshAsync(added.Id);

        Assert.Equal(HealthState.Critical, detail.Health.State);
        Assert.False(host.Services.GetRequiredService<ClusterStatusCache>().IsAlarmed(added.Id));
    }

    /// <summary>The sample cluster without its failed backup and its failed profile.</summary>
    private static Func<Microsoft.AspNetCore.Http.HttpContext, Task> HealthyCluster(DateTimeOffset now) => context => context.Request.Path.Value switch
    {
        KastenSamples.ProfilesPath => KastenSamples.WriteListAsync(context, [KastenSamples.Profiles()[0]!.DeepClone()]),
        KastenSamples.BackupActionsPath => KastenSamples.WriteListAsync(context, [KastenSamples.BackupActions(now)[0]!.DeepClone()]),
        _ => KastenSamples.Cluster(now)(context),
    };
}
