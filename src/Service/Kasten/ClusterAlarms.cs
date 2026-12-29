using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.Alarms;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// One VSPC alarm per cluster that follows its health: Warning raises it as a warning, Critical as an
/// error, Healthy resolves it. The knowledge texts are in English, like the names of VSPC's own alarms.
/// </summary>
public sealed class ClusterAlarmTemplates : IPluginAlarmTemplateSource
{
    /// <summary>Stable across versions: the activations refer to it.</summary>
    public const string ClusterHealthTemplateId = "kasten.cluster-health";

    public const string ClusterHealthName = "Kasten cluster health";

    public const string ObjectType = "Kasten cluster";

    public IReadOnlyList<PluginAlarmTemplate> Build() =>
    [
        new PluginAlarmTemplate(
            TemplateId: ClusterHealthTemplateId,
            Name: ClusterHealthName,
            KnowledgeSummary: "A Kasten K10 cluster that the plugin reads is in the Warning or Critical state.",
            KnowledgeCause: "The description lists the reasons: failed or retried actions, a profile or policy that does not validate, a license that is not valid, an old Kasten report, a token that expires or was rejected, or a cluster that cannot be read.",
            KnowledgeResolution: "Open the Kasten K10 plugin, then the details of the cluster. Fix the cause on the cluster or renew the token of the ServiceAccount vspc-kasten-reader. The alarm resolves itself at the next read that finds the cluster healthy."),
    ];

    /// <summary>One activation per cluster. No ':' in it: VSPC splits its alarm keys at ':'.</summary>
    public static string ActivationId(Guid clusterId) => $"{ClusterHealthTemplateId}.{clusterId:N}";
}

/// <summary>
/// Raises and resolves the alarm of a cluster. An alarm call never fails the caller: a refusal or no
/// answer from VSPC is logged, and the next read tries again.
/// </summary>
public sealed class ClusterAlarms(
    IPluginAlarmReporter reporter,
    ClusterStatusCache cache,
    IOptions<KastenOptions> options,
    TimeProvider time,
    ILogger<ClusterAlarms> logger)
{
    public async Task ReportAsync(KastenCluster cluster, ClusterStatus status, CancellationToken ct)
    {
        var health = ClusterHealthRules.Evaluate(status, TokenExpiry.Describe(cluster, options.Value, time.GetUtcNow()), options.Value, time.GetUtcNow());
        var activationId = ClusterAlarmTemplates.ActivationId(cluster.Id);
        try
        {
            if (health.State is HealthState.Healthy)
            {
                await reporter.ResolveAsync(activationId, $"The Kasten cluster {cluster.Name} is healthy.", ct);
                cache.SetAlarmed(cluster.Id, false);
                return;
            }

            await reporter.ActivateAsync(
                activationId: activationId,
                templateId: ClusterAlarmTemplates.ClusterHealthTemplateId,
                name: $"Kasten cluster {cluster.Name}: {health.State}",
                severity: health.State is HealthState.Critical ? PluginAlarmSeverity.Error : PluginAlarmSeverity.Warning,
                description: Describe(health),
                // VSPC ends the update stream on an activation with an empty object field: fill all three.
                objectId: cluster.Id.ToString(),
                objectName: cluster.Name ?? cluster.Id.ToString(),
                objectType: ClusterAlarmTemplates.ObjectType,
                // The clusters belong to the provider: no organization.
                organizationUid: null,
                ct: ct);
            cache.SetAlarmed(cluster.Id, true);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            cache.SetAlarmed(cluster.Id, false);
            logger.LogWarning(error, "Could not report the alarm of the Kasten cluster {ClusterId}", cluster.Id);
        }
    }

    /// <summary>Resolves the alarm of a cluster that leaves the plugin.</summary>
    public async Task ResolveRemovedAsync(Guid clusterId, string? name, CancellationToken ct)
    {
        try
        {
            await reporter.ResolveAsync(ClusterAlarmTemplates.ActivationId(clusterId), $"The Kasten cluster {name ?? clusterId.ToString()} was removed from the plugin.", ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not resolve the alarm of the removed Kasten cluster {ClusterId}", clusterId);
        }
    }

    /// <summary>The reasons in English: the alarm text has no language of its own.</summary>
    public static string Describe(ClusterHealth health) =>
        string.Join("; ", health.Reasons.Select(reason => reason switch
        {
            HealthReason.TokenRejected => "The token is expired or was rejected",
            HealthReason.TokenExpiringSoon => "The token expires soon",
            HealthReason.ClusterUnreadable => "The cluster cannot be read",
            HealthReason.ReadIncomplete => "Part of the cluster cannot be read",
            HealthReason.ActionsFailed => "Actions failed in the last 24 hours",
            HealthReason.ActionsRetrying => "Actions are being retried",
            HealthReason.PolicyInvalid => "A policy does not validate",
            HealthReason.ProfileInvalid => "A profile does not validate",
            HealthReason.LicenseNotValid => "The Kasten license is not valid",
            HealthReason.ReportMissingOrOld => "The Kasten report is missing or old",
            _ => throw new ArgumentOutOfRangeException(nameof(health), reason, "Unknown health reason."),
        }));
}
