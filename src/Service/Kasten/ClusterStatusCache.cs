using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Scheduling;
using Veeam.VSPC.Plugin.SDK.Scoping;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// The last status read of each cluster, in memory. A restart empties it; the job fills it again within
/// its initial delay. The plugin card and the pages read this, never the clusters.
/// </summary>
public sealed class ClusterStatusCache
{
    private readonly ConcurrentDictionary<Guid, ClusterStatus> _statuses = new();
    private readonly ConcurrentDictionary<Guid, bool> _alarmed = new();

    // The policy alarms raised per cluster (activation id to policy name). Memory only: after a restart the
    // plugin cannot list the alarms it raised, so ones that are no longer failing then stay in VSPC until
    // the policy fails and recovers again (docs/health-rules.md).
    private readonly ConcurrentDictionary<Guid, IReadOnlyDictionary<string, string>> _policyAlarms = new();

    public ClusterStatus? Get(Guid clusterId) => _statuses.GetValueOrDefault(clusterId);

    public void Set(ClusterStatus status) => _statuses[status.Id] = status;

    public void Remove(Guid clusterId)
    {
        _statuses.TryRemove(clusterId, out _);
        _alarmed.TryRemove(clusterId, out _);
    }

    /// <summary>Whether VSPC took the last alarm of the cluster, which then tells its problems.</summary>
    public bool IsAlarmed(Guid clusterId) => _alarmed.GetValueOrDefault(clusterId);

    public void SetAlarmed(Guid clusterId, bool alarmed) => _alarmed[clusterId] = alarmed;

    /// <summary>The policy alarms raised for the cluster, as activation id and policy name.</summary>
    public IReadOnlyDictionary<string, string> GetPolicyAlarms(Guid clusterId) =>
        _policyAlarms.GetValueOrDefault(clusterId) ?? new Dictionary<string, string>();

    /// <summary>The clusters that have a policy alarm raised.</summary>
    public IReadOnlyList<Guid> PolicyAlarmClusterIds() => [.. _policyAlarms.Keys];

    /// <summary>Replaces the policy alarms known for the cluster. Not cleared by <see cref="Remove"/>: a cluster edit keeps its alarms.</summary>
    public void SetPolicyAlarms(Guid clusterId, IReadOnlyDictionary<string, string> alarms)
    {
        if (alarms.Count == 0)
        {
            _policyAlarms.TryRemove(clusterId, out _);
        }
        else
        {
            _policyAlarms[clusterId] = alarms;
        }
    }

    /// <summary>Drops the clusters that are no longer configured and returns their ids.</summary>
    public IReadOnlyList<Guid> KeepOnly(IReadOnlyCollection<Guid> clusterIds)
    {
        var removed = _statuses.Keys.Union(_alarmed.Keys).Union(_policyAlarms.Keys).Except(clusterIds).ToList();
        foreach (var id in removed)
        {
            Remove(id);
        }

        return removed;
    }
}

/// <summary>
/// Reads every cluster on a schedule and keeps the result in <see cref="ClusterStatusCache"/>. Clusters
/// belong to the provider: the plugin admits no reseller.
/// </summary>
public sealed class ClusterStatusJob(
    IPluginConnectionStore<KastenCluster> store,
    ClusterStatusReader reader,
    ClusterStatusCache cache,
    ClusterAlarms alarms,
    ReadHistoryStore history,
    IOptions<KastenOptions> options,
    ILogger<ClusterStatusJob> logger) : IPluginJob
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(15);

    public async Task RunAsync(CancellationToken ct)
    {
        var clusters = await store.ListAsync(PluginOwners.Provider, ct);
        foreach (var removed in cache.KeepOnly([.. clusters.Select(cluster => cluster.Id)]))
        {
            await alarms.ResolveRemovedAsync(removed, null, ct);
        }

        await history.KeepOnlyAsync([.. clusters.Select(cluster => cluster.Id)], ct);

        await Parallel.ForEachAsync(
            clusters.Where(cluster => cluster.IsComplete),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Value.ParallelReads), CancellationToken = ct },
            async (cluster, token) =>
            {
                var status = await reader.ReadAsync(cluster, token);
                // The read can take seconds: an edit that saved meanwhile (a new company, address, Kasten namespace, CA or token, or a
                // removal) makes it stale. Reload, and use the saved cluster so that the alarm goes to its current
                // company, never to the one it had when the pass began.
                var current = await store.GetAsync(PluginOwners.Provider, cluster.Id, token);
                if (!cluster.IsSameReadTarget(current))
                {
                    logger.LogInformation("Dropped the read of the Kasten cluster {ClusterId}: it changed or was removed while it was read", cluster.Id);
                    return;
                }

                cache.Set(status);
                await history.RecordAsync(current!, status, token);
                await alarms.ReportAsync(current!, status, token);
            });

        await history.PruneAsync(ct);

        logger.LogInformation("Read the status of {Count} Kasten clusters", clusters.Count);
    }
}
