using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.WebUi.Errors;

namespace VspcKastenPlugin.Kasten;

/// <summary>One UTC day of the trend. Days without a read have <c>Reads</c> 0 and no other value.</summary>
/// <param name="Date">The UTC day, <c>yyyy-MM-dd</c>.</param>
/// <param name="Reads">Reads recorded that day (jobs and refreshes).</param>
/// <param name="Worst">The worst health of the day's reads.</param>
/// <param name="Failed">The highest failed count of the day's reads (see <see cref="ReadTrend"/>).</param>
/// <param name="Completed">The highest completed count of the day's reads.</param>
public sealed record HistoryDay(string Date, int Reads, HealthState? Worst, int? Failed, int? Completed);

/// <param name="From">Start of the first day, UTC.</param>
/// <param name="To">The time of the request.</param>
/// <param name="SuccessRate">Completed over completed plus failed, in [0, 1]; null when there is nothing to count.</param>
public sealed record ClusterHistory(
    Guid ClusterId,
    int Days,
    DateTimeOffset From,
    DateTimeOffset To,
    int Reads,
    IReadOnlyList<HistoryDay> Series,
    double? SuccessRate);

/// <summary>The columns of a read that the trend needs.</summary>
public sealed record ReadPoint(DateTimeOffset ReadAt, HealthState Health, int? Failed, int? Completed);

/// <summary>
/// The daily series. Each read carries the counts of a rolling window (24 hours by default), so the
/// windows of two reads overlap and the counts of reads must never be added. A day takes the highest
/// count among its reads: the failed and completed actions of the busiest window of that day. The success
/// rate adds those daily peaks, so it is an approximation (an action that stays in the window across
/// midnight can count in two days, and a day with no read counts nothing). docs/health-rules.md says so.
/// </summary>
public static class ReadTrend
{
    public static ClusterHistory Build(Guid clusterId, int days, DateTimeOffset now, IReadOnlyCollection<ReadPoint> reads)
    {
        var today = now.UtcDateTime.Date;
        var first = today.AddDays(-(days - 1));
        var series = new List<HistoryDay>(days);
        for (var date = first; date <= today; date = date.AddDays(1))
        {
            var ofDay = reads.Where(read => read.ReadAt.UtcDateTime.Date == date).ToList();
            series.Add(ofDay.Count == 0
                ? new HistoryDay(date.ToString("yyyy-MM-dd"), 0, null, null, null)
                : new HistoryDay(
                    date.ToString("yyyy-MM-dd"),
                    ofDay.Count,
                    ofDay.Max(read => read.Health),
                    ofDay.Max(read => read.Failed),
                    ofDay.Max(read => read.Completed)));
        }

        long failed = series.Sum(day => (long)(day.Failed ?? 0));
        long completed = series.Sum(day => (long)(day.Completed ?? 0));
        return new ClusterHistory(
            clusterId,
            days,
            new DateTimeOffset(first, TimeSpan.Zero),
            now,
            series.Sum(day => day.Reads),
            series,
            failed + completed == 0 ? null : (double)completed / (failed + completed));
    }
}

/// <summary>
/// The read history in its SQLite file. A history problem never fails a read or a page: every method logs
/// and carries on, because the history is a help and the live read is the source.
/// </summary>
public sealed class ReadHistoryStore(
    IDbContextFactory<ReadHistoryDbContext> contexts,
    IOptions<KastenOptions> options,
    TimeProvider time,
    ILogger<ReadHistoryStore> logger)
{
    /// <summary>Keeps one row for the read. Evaluates the health the way the alarm does.</summary>
    public async Task RecordAsync(KastenCluster cluster, ClusterStatus status, CancellationToken ct)
    {
        try
        {
            var now = time.GetUtcNow();
            var health = ClusterHealthRules.Evaluate(status, TokenExpiry.Describe(cluster, options.Value, now), options.Value, now);
            await using var db = await contexts.CreateDbContextAsync(ct);
            db.Reads.Add(ReadRecord.From(status, health));
            await db.SaveChangesAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not record the read of the Kasten cluster {ClusterId} in the history", cluster.Id);
        }
    }

    /// <summary>The newest read of each given cluster that has one.</summary>
    public async Task<IReadOnlyDictionary<Guid, ReadRecord>> LatestAsync(IReadOnlyCollection<Guid> clusterIds, CancellationToken ct)
    {
        var latest = new Dictionary<Guid, ReadRecord>();
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            foreach (var id in clusterIds)
            {
                var read = await LatestQuery(db, id).FirstOrDefaultAsync(ct);
                if (read is not null)
                {
                    latest[id] = read;
                }
            }
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not read the history of the Kasten clusters");
            latest.Clear();
        }

        return latest;
    }

    /// <summary>
    /// The trend of a cluster over the last <paramref name="days"/> UTC days, today included. Unlike the other methods this
    /// one fails: the caller asked for the history, so a broken history file is an error (a
    /// <see cref="PluginConnectionException"/>, which the SDK answers with a 503 in the VSPC error body), not an empty trend.
    /// </summary>
    public async Task<ClusterHistory> TrendAsync(Guid clusterId, int days, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var from = new DateTimeOffset(now.UtcDateTime.Date.AddDays(-(days - 1)), TimeSpan.Zero);
        List<TrendRow> rows;
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            rows = await TrendQuery(db, clusterId, from).ToListAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogError(error, "Could not read the trend of the Kasten cluster {ClusterId} from the history", clusterId);
            throw new PluginConnectionException("The read history is not available.", error);
        }

        var points = rows.Select(row => new ReadPoint(
            row.ReadAt,
            row.Health,
            SumOrNull(row.RunFailed, row.BackupFailed, row.ExportFailed),
            SumOrNull(row.RunCompleted, row.BackupCompleted, row.ExportCompleted))).ToList();
        return ReadTrend.Build(clusterId, days, now, points);
    }

    /// <summary>The columns of the reads of one cluster since <paramref name="from"/>, oldest first. The index (ClusterId, ReadAt, Id) serves it.</summary>
    internal static IQueryable<TrendRow> TrendQuery(ReadHistoryDbContext db, Guid clusterId, DateTimeOffset from) =>
        db.Reads.AsNoTracking()
            .Where(row => row.ClusterId == clusterId && row.ReadAt >= from)
            .OrderBy(row => row.ReadAt)
            .Select(row => new TrendRow(
                row.ReadAt, row.Health,
                row.RunFailed, row.BackupFailed, row.ExportFailed,
                row.RunCompleted, row.BackupCompleted, row.ExportCompleted));

    /// <summary>The newest read of one cluster. The index (ClusterId, ReadAt, Id) serves it.</summary>
    internal static IQueryable<ReadRecord> LatestQuery(ReadHistoryDbContext db, Guid clusterId) =>
        db.Reads.AsNoTracking()
            .Where(row => row.ClusterId == clusterId)
            .OrderByDescending(row => row.ReadAt).ThenByDescending(row => row.Id);

    /// <summary>The reads older than <paramref name="cutoff"/>, of every cluster. The index (ReadAt, Id) serves it.</summary>
    internal static IQueryable<ReadRecord> OlderThanQuery(ReadHistoryDbContext db, DateTimeOffset cutoff) =>
        db.Reads.Where(row => row.ReadAt < cutoff);

    internal sealed record TrendRow(
        DateTimeOffset ReadAt, HealthState Health,
        int? RunFailed, int? BackupFailed, int? ExportFailed,
        int? RunCompleted, int? BackupCompleted, int? ExportCompleted);

    public async Task DeleteClusterAsync(Guid clusterId, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.Reads.Where(row => row.ClusterId == clusterId).ExecuteDeleteAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not delete the history of the Kasten cluster {ClusterId}", clusterId);
        }
    }

    /// <summary>Deletes the rows of every cluster that is no longer configured.</summary>
    public async Task KeepOnlyAsync(IReadOnlyCollection<Guid> clusterIds, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.Reads.Where(row => !clusterIds.Contains(row.ClusterId)).ExecuteDeleteAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not delete the history of the removed Kasten clusters");
        }
    }

    /// <summary>Deletes the reads older than <see cref="KastenOptions.EffectiveHistoryDays"/>.</summary>
    public async Task PruneAsync(CancellationToken ct)
    {
        try
        {
            var cutoff = time.GetUtcNow().AddDays(-options.Value.EffectiveHistoryDays);
            await using var db = await contexts.CreateDbContextAsync(ct);
            await OlderThanQuery(db, cutoff).ExecuteDeleteAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not prune the Kasten read history");
        }
    }

    private static int? SumOrNull(params int?[] values) => values.All(value => value is null) ? null : values.Sum();
}
