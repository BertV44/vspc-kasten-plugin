using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.Connections;

namespace VspcKastenPlugin.Kasten;

/// <summary>Every cluster of an owner with its health from the last read. Reads no cluster.</summary>
public interface IClusterOverviews
{
    Task<IReadOnlyList<ClusterOverview>> ListAsync(Guid ownerUid, CancellationToken ct);
}

/// <summary>
/// The overview of the pages and of the summary e-mail: the clusters, their cached status and their health. After a
/// restart the cache is empty until the first read, so the last recorded read stands in for it. It is shown as such
/// (<see cref="ClusterOverview.FromHistory"/>) and feeds no alarm and no card.
/// </summary>
public sealed class ClusterOverviews(
    IPluginConnectionStore<KastenCluster> store,
    ClusterStatusCache cache,
    ReadHistoryStore history,
    CompanyDirectory companies,
    IOptions<KastenOptions> options,
    TimeProvider time) : IClusterOverviews
{
    public async Task<IReadOnlyList<ClusterOverview>> ListAsync(Guid ownerUid, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var clusters = await store.ListAsync(ownerUid, ct);
        // VSPC is asked for the company names only when a cluster is linked to a company.
        var list = clusters.Any(cluster => cluster.CompanyUid is not null) ? await companies.ListAsync(ct) : null;

        var unread = clusters.Where(cluster => cache.Get(cluster.Id) is null).Select(cluster => cluster.Id).ToList();
        var recorded = unread.Count == 0 ? new Dictionary<Guid, ReadRecord>() : await history.LatestAsync(unread, ct);
        return [.. clusters.OrderBy(cluster => cluster.Name, StringComparer.OrdinalIgnoreCase).Select(cluster =>
        {
            var status = cache.Get(cluster.Id);
            var token = TokenExpiry.Describe(cluster, options.Value, now);
            var (companyName, companyUnknown) = CompanyDirectory.Describe(cluster.CompanyUid, list);
            if (status is null && recorded.TryGetValue(cluster.Id, out var read))
            {
                return new ClusterOverview(
                    cluster.Id,
                    cluster.Name ?? string.Empty,
                    cluster.Endpoint ?? string.Empty,
                    token,
                    new ClusterHealth(read.Health, read.Reasons),
                    read.ReadAt,
                    read.K10Version,
                    read.PolicyCount,
                    read.PausedPolicyCount,
                    read.FailedTotal ?? 0,
                    read.CompletedTotal ?? 0,
                    FromHistory: true,
                    CompanyUid: cluster.CompanyUid,
                    CompanyName: companyName,
                    CompanyUnknown: companyUnknown);
            }

            var actions = status?.Actions.Where(summary => summary.ByState is not null).ToList();
            return new ClusterOverview(
                cluster.Id,
                cluster.Name ?? string.Empty,
                cluster.Endpoint ?? string.Empty,
                token,
                status is null ? new ClusterHealth(HealthState.Unknown, []) : ClusterHealthRules.Evaluate(status, token, options.Value, now),
                status?.CheckedAt,
                status?.Report.Latest?.K10Version,
                status?.Policies.Items?.Count,
                status?.Policies.Items?.Count(policy => policy.Paused),
                actions?.Sum(summary => summary.ByState!.GetValueOrDefault("Failed")),
                actions?.Sum(summary => summary.ByState!.GetValueOrDefault("Complete")),
                CompanyUid: cluster.CompanyUid,
                CompanyName: companyName,
                CompanyUnknown: companyUnknown,
                NodeCount: status?.Report.Latest?.Licensing?.NodeCount,
                NodeLimit: status?.Report.Latest?.Licensing?.NodeLimit);
        })];
    }
}
