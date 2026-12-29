using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.Alarms;
using VspcKastenPlugin.Localized;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// One VSPC alarm per cluster that follows its health: Warning raises it as a warning, Critical as an
/// error, Healthy resolves it. The template name stays English, like the names of VSPC's own alarms; the knowledge texts, the alarm name
/// and the description follow the portal language.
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
            KnowledgeSummary: Resources.AlarmKnowledgeSummary,
            KnowledgeCause: Resources.AlarmKnowledgeCause,
            KnowledgeResolution: Resources.AlarmKnowledgeResolution),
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
                await reporter.ResolveAsync(activationId, ResourcesTemplates.AlarmResolvedHealthy.Format(cluster: cluster.Name), ct);
                cache.SetAlarmed(cluster.Id, false);
                return;
            }

            await reporter.ActivateAsync(
                activationId: activationId,
                templateId: ClusterAlarmTemplates.ClusterHealthTemplateId,
                name: health.State is HealthState.Critical
                    ? ResourcesTemplates.AlarmNameCritical.Format(cluster: cluster.Name)
                    : ResourcesTemplates.AlarmNameWarning.Format(cluster: cluster.Name),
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
            await reporter.ResolveAsync(ClusterAlarmTemplates.ActivationId(clusterId), ResourcesTemplates.AlarmResolvedRemoved.Format(cluster: name ?? clusterId.ToString()), ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not resolve the alarm of the removed Kasten cluster {ClusterId}", clusterId);
        }
    }

    /// <summary>The reasons, in the portal language.</summary>
    public static string Describe(ClusterHealth health) =>
        string.Join("; ", health.Reasons.Select(reason => reason switch
        {
            HealthReason.TokenRejected => Resources.ReasonTokenRejected,
            HealthReason.TokenExpiringSoon => Resources.ReasonTokenExpiringSoon,
            HealthReason.ClusterUnreadable => Resources.ReasonClusterUnreadable,
            HealthReason.ReadIncomplete => Resources.ReasonReadIncomplete,
            HealthReason.ActionsFailed => Resources.ReasonActionsFailed,
            HealthReason.ActionsRetrying => Resources.ReasonActionsRetrying,
            HealthReason.PolicyInvalid => Resources.ReasonPolicyInvalid,
            HealthReason.ProfileInvalid => Resources.ReasonProfileInvalid,
            HealthReason.LicenseNotValid => Resources.ReasonLicenseNotValid,
            HealthReason.ReportMissingOrOld => Resources.ReasonReportMissingOrOld,
            _ => throw new ArgumentOutOfRangeException(nameof(health), reason, "Unknown health reason."),
        }));
}
