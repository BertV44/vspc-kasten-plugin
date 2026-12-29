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

    public ClusterStatus? Get(Guid clusterId) => _statuses.GetValueOrDefault(clusterId);

    public void Set(ClusterStatus status) => _statuses[status.Id] = status;

    public void Remove(Guid clusterId) => _statuses.TryRemove(clusterId, out _);

    /// <summary>Drops the statuses of clusters that are no longer configured.</summary>
    public void KeepOnly(IReadOnlyCollection<Guid> clusterIds)
    {
        foreach (var id in _statuses.Keys.Except(clusterIds))
        {
            _statuses.TryRemove(id, out _);
        }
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
    IOptions<KastenOptions> options,
    ILogger<ClusterStatusJob> logger) : IPluginJob
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(15);

    public async Task RunAsync(CancellationToken ct)
    {
        var clusters = await store.ListAsync(PluginOwners.Provider, ct);
        cache.KeepOnly([.. clusters.Select(cluster => cluster.Id)]);

        await Parallel.ForEachAsync(
            clusters.Where(cluster => cluster.IsComplete),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Value.ParallelReads), CancellationToken = ct },
            async (cluster, token) => cache.Set(await reader.ReadAsync(cluster, token)));

        logger.LogInformation("Read the status of {Count} Kasten clusters", clusters.Count);
    }
}
