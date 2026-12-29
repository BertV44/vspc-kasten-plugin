using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Scheduling;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Status;
using VspcKastenPlugin.Localized;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// What the plugin card says. VSPC asks every 5 seconds, so this reads the stored clusters and the cache,
/// never a cluster. It reports the plugin's own problems only (a cluster it cannot read, a token to
/// renew); the state of the Kasten backups is shown on the plugin pages, not as a plugin fault.
/// </summary>
public sealed class KastenStatusSource(
    IPluginConnectionStore<KastenCluster> store,
    ClusterStatusCache cache,
    IPluginJobStatusStore jobs,
    IOptions<KastenOptions> options,
    TimeProvider time) : IPluginStatusSource
{
    public const string ClusterUnreadableCode = "kasten.cluster-unreadable";
    public const string TokenRejectedCode = "kasten.token-rejected";
    public const string TokenExpiringCode = "kasten.token-expiring";
    public const string ReadIncompleteCode = "kasten.read-incomplete";
    public const string TokenMissingCode = "kasten.token-missing";
    public const string JobFailedCode = "kasten.status-job-failed";

    public async ValueTask<PluginStatusReport> GetStatusAsync(CancellationToken ct = default)
    {
        var all = await store.ListAsync(PluginOwners.Provider, ct);
        if (all.Count == 0)
        {
            return PluginStatusReport.NotConfigured(Resources.StatusNotConfigured);
        }

        var now = time.GetUtcNow();
        var clusters = all.Where(cluster => cluster.IsComplete).ToList();
        var issues = new List<PluginStatusIssue>();

        // A cluster restored from a configuration backup has no token: the job skips it until an administrator enters one.
        foreach (var cluster in all.Where(cluster => string.IsNullOrWhiteSpace(cluster.Token)))
        {
            issues.Add(new PluginStatusIssue(TokenMissingCode, ResourcesTemplates.IssueTokenMissing.Format(cluster: cluster.Name), PluginIssueLevel.Warning, now));
        }

        var alarmed = new HashSet<PluginStatusIssue>();
        foreach (var cluster in clusters)
        {
            var token = TokenExpiry.Describe(cluster, options.Value, now);
            var status = cache.Get(cluster.Id);
            var reasons = status is null ? [] : ClusterHealthRules.Evaluate(status, token, options.Value, now).Reasons;
            var detectedAt = status?.CheckedAt ?? now;
            var first = issues.Count;

            if (reasons.Contains(HealthReason.TokenRejected) || token.State == TokenState.Expired)
            {
                issues.Add(new PluginStatusIssue(TokenRejectedCode, ResourcesTemplates.IssueTokenRejected.Format(cluster: cluster.Name), PluginIssueLevel.Error, detectedAt));
            }
            else if (token.State == TokenState.ExpiringSoon)
            {
                issues.Add(new PluginStatusIssue(TokenExpiringCode, ResourcesTemplates.IssueTokenExpiring.Format(cluster: cluster.Name), PluginIssueLevel.Warning, detectedAt));
            }

            if (reasons.Contains(HealthReason.ClusterUnreadable))
            {
                issues.Add(new PluginStatusIssue(ClusterUnreadableCode, ResourcesTemplates.IssueClusterUnreadable.Format(cluster: cluster.Name), PluginIssueLevel.Error, detectedAt));
            }
            else if (reasons.Contains(HealthReason.ReadIncomplete))
            {
                issues.Add(new PluginStatusIssue(ReadIncompleteCode, ResourcesTemplates.IssueReadIncomplete.Format(cluster: cluster.Name), PluginIssueLevel.Warning, detectedAt));
            }

            // The cluster alarm names every reason of the cluster, so it tells these issues too.
            if (cache.IsAlarmed(cluster.Id))
            {
                alarmed.UnionWith(issues.Skip(first));
            }
        }

        if (jobs.Get(nameof(ClusterStatusJob)) is { LastError: { Length: > 0 } error } job)
        {
            issues.Add(new PluginStatusIssue(JobFailedCode, error, PluginIssueLevel.Error, job.LastRunAt));
        }

        return issues.Count == 0
            ? new PluginStatusReport(PluginConfigurationStatus.Configured, ResourcesTemplates.StatusConfigured.Format(count: clusters.Count), [])
            // ConfigurationFailed when every issue has an alarm that VSPC took, so that VSPC does not raise
            // its "Plugin state" alarm for the same problem; ConfiguredWithIssues otherwise.
            : new PluginStatusReport(PluginStatusState.Of(issues, alarmed.Contains), Resources.StatusNeedsAttention, issues);
    }
}
