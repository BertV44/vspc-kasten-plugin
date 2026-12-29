using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.Configuration;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Scoping;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// A cluster as the configuration backup keeps it. No token and no date of a token: a token is never exported. The
/// company link is a plain uid; an archive without it (an older one) leaves the cluster unlinked.
/// </summary>
public sealed record ClusterBackupEntry(Guid Id, string? Name, string? Endpoint, string? KastenNamespace, string? CaCertificatePem, Guid? CompanyUid = null);

public sealed record ClusterBackupFile(int Version, IReadOnlyList<ClusterBackupEntry> Clusters);

/// <summary>
/// The clusters in the configuration backup, without their tokens. The SDK part for connections would export every
/// token in clear text, so the plugin does not register it and writes this one instead. After a restore the clusters
/// are there with the token state Missing: an administrator enters a token per cluster (Edit), and the status job
/// skips a cluster until then.
/// </summary>
/// <remarks>
/// Import replaces, as the SDK says: a cluster that the archive does not list is removed. A cluster that the archive
/// lists and the plugin already has keeps its token while the address and the CA stay the same, the rule of the
/// cluster dialog; otherwise the token is dropped. Running it twice gives the same state.
/// </remarks>
public sealed class ClusterConfigurationPart(
    IPluginConnectionStore<KastenCluster> store,
    ClusterStatusCache cache,
    ClusterAlarms alarms,
    IOptions<KastenOptions> options,
    ILogger<ClusterConfigurationPart> logger) : IPluginConfigurationPart
{
    public const string PartName = "kasten-clusters";
    public const string FileName = "clusters.json";
    public const int CurrentVersion = 1;

    private const int MaxNameLength = 100;
    private const int MaxCaLength = 64 * 1024;

    public string Name => PartName;

    public async Task ExportAsync(PluginConfigurationExport export, CancellationToken ct)
    {
        var clusters = await store.ListAsync(PluginOwners.Provider, ct);
        var entries = clusters
            .OrderBy(cluster => cluster.Name, StringComparer.OrdinalIgnoreCase)
            .Select(cluster => new ClusterBackupEntry(cluster.Id, cluster.Name, cluster.Endpoint, cluster.KastenNamespace, cluster.CaCertificatePem, cluster.CompanyUid))
            .ToList();
        await export.WriteJsonAsync(FileName, new ClusterBackupFile(CurrentVersion, entries), ct);
    }

    public async Task ImportAsync(PluginConfigurationImport import, CancellationToken ct)
    {
        // An archive without the file does not carry this part: leave the clusters alone.
        if (!import.Contains(FileName))
        {
            return;
        }

        var file = await import.ReadJsonAsync<ClusterBackupFile>(FileName, ct)
            ?? throw new InvalidOperationException($"{FileName} is empty.");
        if (file.Version != CurrentVersion)
        {
            throw new InvalidOperationException($"{FileName} has version {file.Version}; this plugin reads version {CurrentVersion}.");
        }

        // Everything is checked before anything changes, so a bad archive leaves the clusters as they are.
        var incoming = Validate(file.Clusters ?? []);
        var existing = (await store.ListAsync(PluginOwners.Provider, ct)).ToDictionary(cluster => cluster.Id);

        foreach (var entry in incoming)
        {
            var cluster = existing.GetValueOrDefault(entry.Id) ?? new KastenCluster { Id = entry.Id };
            var moved = cluster.Endpoint != entry.Endpoint || cluster.CaCertificatePem != entry.CaCertificatePem;
            if (moved)
            {
                // The token is bound to the server and the CA it was entered with.
                cluster.Token = null;
                cluster.TokenSavedAt = null;
            }

            cluster.Name = entry.Name;
            cluster.Endpoint = entry.Endpoint;
            cluster.KastenNamespace = entry.KastenNamespace!;
            cluster.CaCertificatePem = entry.CaCertificatePem;
            var companyChanged = existing.ContainsKey(entry.Id) && cluster.CompanyUid != entry.CompanyUid;
            cluster.CompanyUid = entry.CompanyUid;
            await store.SaveAsync(PluginOwners.Provider, cluster, ct);
            cache.Remove(cluster.Id);
            if (companyChanged)
            {
                // Alarms raised for the old company are resolved; the next read raises them again for the new one.
                await alarms.ResolveForCompanyChangeAsync(cluster.Id, cluster.Name, ct);
            }
        }

        var kept = incoming.Select(entry => entry.Id).ToHashSet();
        foreach (var cluster in existing.Values.Where(cluster => !kept.Contains(cluster.Id)))
        {
            // Left in the cache on purpose: the next run of the status job drops it there, resolves its alarm and
            // deletes its history (ClusterStatusJob). Removing it here would hide the alarm from the job.
            await store.DeleteAsync(PluginOwners.Provider, cluster.Id, ct);
        }

        logger.LogInformation("Restored {Count} Kasten clusters from the configuration backup, without tokens where they were not already saved", incoming.Count);
    }

    /// <summary>The entries with the address and the namespace as the cluster dialog stores them. Throws on the first bad one.</summary>
    private List<ClusterBackupEntry> Validate(IReadOnlyList<ClusterBackupEntry> entries)
    {
        if (entries.Count > options.Value.MaxClusters)
        {
            throw new InvalidOperationException($"{FileName} lists {entries.Count} clusters; at most {options.Value.MaxClusters}.");
        }

        var result = new List<ClusterBackupEntry>(entries.Count);
        foreach (var entry in entries)
        {
            var name = entry.Name?.Trim();
            if (entry.Id == Guid.Empty || string.IsNullOrEmpty(name) || name.Length > MaxNameLength)
            {
                throw new InvalidOperationException($"{FileName} has a cluster with no valid id or name.");
            }

            if (!Uri.TryCreate(entry.Endpoint?.Trim(), UriKind.Absolute, out var endpoint)
                || endpoint.Scheme != Uri.UriSchemeHttps
                || !string.IsNullOrEmpty(endpoint.UserInfo)
                || endpoint.AbsolutePath != "/"
                || !string.IsNullOrEmpty(endpoint.Query)
                || !string.IsNullOrEmpty(endpoint.Fragment))
            {
                throw new InvalidOperationException($"{FileName}: the address of the cluster {entry.Id} is not valid.");
            }

            var kastenNamespace = string.IsNullOrWhiteSpace(entry.KastenNamespace) ? KastenCluster.DefaultNamespace : entry.KastenNamespace.Trim();
            if (!KastenPaths.IsNamespaceName(kastenNamespace))
            {
                throw new InvalidOperationException($"{FileName}: the namespace of the cluster {entry.Id} is not valid.");
            }

            var ca = string.IsNullOrWhiteSpace(entry.CaCertificatePem) ? null : entry.CaCertificatePem.Trim();
            if (ca is not null)
            {
                try
                {
                    if (ca.Length > MaxCaLength)
                    {
                        throw new FormatException();
                    }

                    ClusterTrust.ParsePem(ca);
                }
                catch (FormatException)
                {
                    throw new InvalidOperationException($"{FileName}: the CA of the cluster {entry.Id} is not valid.");
                }
            }

            // The company is not checked against VSPC: the archive may come from another VSPC, and the pages show an unknown company as such.
            result.Add(new ClusterBackupEntry(entry.Id, name, endpoint.GetLeftPart(UriPartial.Authority), kastenNamespace, ca, entry.CompanyUid == Guid.Empty ? null : entry.CompanyUid));
        }

        if (result.Select(entry => entry.Id).Distinct().Count() != result.Count)
        {
            throw new InvalidOperationException($"{FileName} lists a cluster twice.");
        }

        // The CA is chosen by host name during the TLS handshake, so one host has one CA (as when a cluster is added).
        if (result.GroupBy(entry => new Uri(entry.Endpoint!).IdnHost, StringComparer.OrdinalIgnoreCase).Any(group => group.Select(entry => entry.CaCertificatePem).Distinct().Count() > 1))
        {
            throw new InvalidOperationException($"{FileName}: two clusters share an address with different CAs.");
        }

        return result;
    }
}
