using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.Alarms;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Settings;
using VspcKastenPlugin.Localized;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// One VSPC alarm per cluster that follows its health: Warning raises it as a warning, Critical as an
/// error, Healthy resolves it. With the setting on, one more alarm per policy whose last run failed. The template name stays English, like the names of VSPC's own alarms; the knowledge texts, the alarm name
/// and the description follow the portal language.
/// </summary>
public sealed partial class ClusterAlarmTemplates : IPluginAlarmTemplateSource
{
    /// <summary>Stable across versions: the activations refer to it.</summary>
    public const string ClusterHealthTemplateId = "kasten.cluster-health";

    public const string ClusterHealthName = "Kasten cluster health";

    public const string ObjectType = "Kasten cluster";

    /// <summary>Stable across versions: the activations refer to it. Used only when per-policy alarms are on.</summary>
    public const string PolicyFailedTemplateId = "kasten.policy-failed";

    public const string PolicyFailedName = "Kasten policy failed";

    public const string PolicyObjectType = "Kasten policy";

    public IReadOnlyList<PluginAlarmTemplate> Build() =>
    [
        new PluginAlarmTemplate(
            TemplateId: ClusterHealthTemplateId,
            Name: ClusterHealthName,
            KnowledgeSummary: Resources.AlarmKnowledgeSummary,
            KnowledgeCause: Resources.AlarmKnowledgeCause,
            KnowledgeResolution: Resources.AlarmKnowledgeResolution),
        new PluginAlarmTemplate(
            TemplateId: PolicyFailedTemplateId,
            Name: PolicyFailedName,
            KnowledgeSummary: Resources.PolicyAlarmKnowledgeSummary,
            KnowledgeCause: Resources.PolicyAlarmKnowledgeCause,
            KnowledgeResolution: Resources.PolicyAlarmKnowledgeResolution),
    ];

    /// <summary>One activation per cluster. No ':' in it: VSPC splits its alarm keys at ':'.</summary>
    public static string ActivationId(Guid clusterId) => $"{ClusterHealthTemplateId}.{clusterId:N}";

    /// <summary>
    /// One activation per policy of a cluster: <c>kasten.policy-failed.&lt;clusterId:N&gt;.&lt;policy&gt;</c>. A Kubernetes
    /// name has no ':' and only [a-z0-9.-], but the policy name is sanitized anyway: any other character becomes '_'.
    /// </summary>
    public static string PolicyActivationId(Guid clusterId, string policy) =>
        $"{PolicyFailedTemplateId}.{clusterId:N}.{UnsafeCharacter().Replace(policy, "_")}";

    [GeneratedRegex("[^A-Za-z0-9._-]", RegexOptions.CultureInvariant)]
    private static partial Regex UnsafeCharacter();
}

/// <summary>
/// Raises and resolves the alarm of a cluster. An alarm call never fails the caller: a refusal or no
/// answer from VSPC is logged, and the next read tries again.
/// </summary>
public sealed class ClusterAlarms(
    IPluginAlarmReporter reporter,
    ClusterStatusCache cache,
    IPluginSettings<KastenSettings> settings,
    IOptions<KastenOptions> options,
    TimeProvider time,
    ILogger<ClusterAlarms> logger)
{
    // The policy alarm sets are read, changed and written back around alarm calls. The status job, Refresh,
    // a cluster removal and a settings save can run at the same time: one at a time, so no raised id is lost.
    private readonly SemaphoreSlim _policyAlarmsLock = new(1, 1);

    public async Task ReportAsync(KastenCluster cluster, ClusterStatus status, CancellationToken ct)
    {
        var health = ClusterHealthRules.Evaluate(status, TokenExpiry.Describe(cluster, options.Value, time.GetUtcNow()), options.Value, time.GetUtcNow());
        await ReportClusterAsync(cluster, health, ct);
        await _policyAlarmsLock.WaitAsync(ct);
        try
        {
            await ReportPoliciesAsync(cluster, status, ct);
        }
        finally
        {
            _policyAlarmsLock.Release();
        }
    }

    private async Task ReportClusterAsync(KastenCluster cluster, ClusterHealth health, CancellationToken ct)
    {
        var activationId = ClusterAlarmTemplates.ActivationId(cluster.Id);
        try
        {
            if (health.State is HealthState.Healthy)
            {
                await reporter.ResolveAsync(activationId, ResourcesTemplates.AlarmResolvedHealthy.Format(cluster: cluster.Name), ct);
                cache.SetAlarmed(cluster.Id, false);
                return;
            }

            await ActivateAsync(
                cluster,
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
                ct: ct);
            cache.SetAlarmed(cluster.Id, true);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            cache.SetAlarmed(cluster.Id, false);
            logger.LogWarning(error, "Could not report the alarm of the Kasten cluster {ClusterId}", cluster.Id);
        }
    }

    /// <summary>
    /// One alarm per policy whose last run failed, when the Portal Administrator turned the setting on; resolves
    /// every known policy alarm when it is off. A policy that is paused does not alarm. When the policies or the
    /// run actions could not be read (or the run list was cut), nothing is resolved: the state of the policies is unknown.
    /// </summary>
    private async Task ReportPoliciesAsync(KastenCluster cluster, ClusterStatus status, CancellationToken ct)
    {
        var known = cache.GetPolicyAlarms(cluster.Id);
        var clusterName = cluster.Name ?? cluster.Id.ToString();
        if (!settings.Get(PluginOwners.Provider).PerPolicyAlarmsEnabled)
        {
            await ResolvePolicyAlarmsAsync(cluster.Id, known, known.Keys, ResourcesTemplates.PolicyAlarmResolvedDisabled.Format(cluster: clusterName), ct);
            return;
        }

        if (status.Policies.Items is not { } policies)
        {
            return;
        }

        var runs = status.Actions.FirstOrDefault(actions => actions.Kind == "run");
        var complete = runs is { Error: null, Truncated: false } && !status.Policies.Truncated;
        var failed = policies
            .Where(policy => !policy.Paused && policy.LastRun?.State == "Failed")
            .GroupBy(policy => ClusterAlarmTemplates.PolicyActivationId(cluster.Id, policy.Name), StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
        var current = new Dictionary<string, string>(known, StringComparer.Ordinal);

        foreach (var policy in failed)
        {
            var activationId = ClusterAlarmTemplates.PolicyActivationId(cluster.Id, policy.Name);
            try
            {
                await ActivateAsync(
                    cluster,
                    activationId: activationId,
                    templateId: ClusterAlarmTemplates.PolicyFailedTemplateId,
                    name: ResourcesTemplates.PolicyAlarmName.Format(cluster: clusterName, policy: policy.Name),
                    severity: PluginAlarmSeverity.Error,
                    description: policy.LastRun?.Error is { Length: > 0 } error
                        ? ResourcesTemplates.PolicyAlarmDescriptionWithError.Format(cluster: clusterName, policy: policy.Name, error: error)
                        : ResourcesTemplates.PolicyAlarmDescription.Format(cluster: clusterName, policy: policy.Name),
                    // All three object fields are filled, like the cluster alarm. The id is the stable activation id.
                    objectId: activationId,
                    objectName: $"{clusterName}/{policy.Name}",
                    objectType: ClusterAlarmTemplates.PolicyObjectType,
                    ct: ct);
                // Recorded at once, inside the lock of the caller: a cancellation later in the loop must not lose an alarm
                // that VSPC already has. A copy, so that readers of the cache never see the dictionary change.
                current[activationId] = policy.Name;
                cache.SetPolicyAlarms(cluster.Id, new Dictionary<string, string>(current, StringComparer.Ordinal));
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not report the alarm of the policy {Policy} of the Kasten cluster {ClusterId}", policy.Name, cluster.Id);
            }
        }

        if (complete)
        {
            var failing = failed.Select(policy => ClusterAlarmTemplates.PolicyActivationId(cluster.Id, policy.Name)).ToHashSet(StringComparer.Ordinal);
            var recovered = known.Keys.Where(id => !failing.Contains(id)).ToList();
            await ResolvePolicyAlarmsAsync(cluster.Id, current, recovered, ResourcesTemplates.PolicyAlarmResolved.Format(cluster: clusterName), ct);
        }
    }

    /// <summary>
    /// Raises an alarm for the company the cluster is linked to, or for no organization (the provider) when it is not
    /// linked. A cluster alarm and its policy alarms always go to the same organization. VSPC documents that an alarm
    /// with an organization it does not know is scoped to no company; when the call itself is refused with a company,
    /// the alarm is raised once more without one, so that the provider still sees it, and the refusal is logged.
    /// </summary>
    private async Task ActivateAsync(
        KastenCluster cluster, string activationId, string templateId, string name, PluginAlarmSeverity severity,
        string description, string objectId, string objectName, string objectType, CancellationToken ct)
    {
        try
        {
            await reporter.ActivateAsync(activationId, templateId, name, severity, description, objectId, objectName, objectType, cluster.CompanyUid?.ToString(), null, ct);
        }
        catch (Exception error) when (cluster.CompanyUid is not null && !ct.IsCancellationRequested)
        {
            logger.LogWarning(
                error, "VSPC refused the alarm {ActivationId} for the company {CompanyUid}; raising it without an organization",
                activationId, cluster.CompanyUid);
            await reporter.ActivateAsync(activationId, templateId, name, severity, description, objectId, objectName, objectType, null, null, ct);
        }
    }

    /// <summary>Resolves the given alarms and forgets those VSPC took the resolution of; a failed call is kept for the next read.</summary>
    private async Task ResolvePolicyAlarmsAsync(
        Guid clusterId, IReadOnlyDictionary<string, string> alarms, IEnumerable<string> ids, string message, CancellationToken ct)
    {
        var remaining = new Dictionary<string, string>(alarms, StringComparer.Ordinal);
        foreach (var id in ids)
        {
            try
            {
                await reporter.ResolveAsync(id, message, ct);
                remaining.Remove(id);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not resolve the policy alarm {ActivationId} of the Kasten cluster {ClusterId}", id, clusterId);
            }
        }

        cache.SetPolicyAlarms(clusterId, remaining);
    }

    /// <summary>Resolves every known policy alarm of every cluster: the setting was turned off.</summary>
    public async Task ResolveAllPolicyAlarmsAsync(CancellationToken ct)
    {
        await _policyAlarmsLock.WaitAsync(ct);
        try
        {
            foreach (var clusterId in cache.PolicyAlarmClusterIds())
            {
                var known = cache.GetPolicyAlarms(clusterId);
                var clusterName = cache.Get(clusterId)?.Name is { Length: > 0 } name ? name : clusterId.ToString();
                await ResolvePolicyAlarmsAsync(clusterId, known, known.Keys, ResourcesTemplates.PolicyAlarmResolvedDisabled.Format(cluster: clusterName), ct);
            }
        }
        finally
        {
            _policyAlarmsLock.Release();
        }
    }

    /// <summary>Resolves the alarms of a cluster that leaves the plugin: the cluster alarm and every policy alarm raised.</summary>
    public Task ResolveRemovedAsync(Guid clusterId, string? name, CancellationToken ct) =>
        ResolveAllOfClusterAsync(clusterId, name, cluster => ResourcesTemplates.AlarmResolvedRemoved.Format(cluster: cluster), ct);

    /// <summary>
    /// Resolves the alarms of a cluster that was linked to another company (or unlinked). The SDK docs do not say that
    /// an activation can move to another organization, so the raised alarms are resolved here and the next read raises
    /// them again, with the new organization, under the same activation ids.
    /// </summary>
    public Task ResolveForCompanyChangeAsync(Guid clusterId, string? name, CancellationToken ct) =>
        ResolveAllOfClusterAsync(clusterId, name, cluster => ResourcesTemplates.AlarmResolvedCompanyChanged.Format(cluster: cluster), ct);

    private async Task ResolveAllOfClusterAsync(Guid clusterId, string? name, Func<string, string> message, CancellationToken ct)
    {
        var clusterName = name ?? clusterId.ToString();
        try
        {
            await reporter.ResolveAsync(ClusterAlarmTemplates.ActivationId(clusterId), message(clusterName), ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not resolve the alarm of the Kasten cluster {ClusterId}", clusterId);
        }

        await _policyAlarmsLock.WaitAsync(ct);
        try
        {
            var known = cache.GetPolicyAlarms(clusterId);
            await ResolvePolicyAlarmsAsync(clusterId, known, known.Keys, message(clusterName), ct);
        }
        finally
        {
            _policyAlarmsLock.Release();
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
            HealthReason.RestorePointsStale => Resources.ReasonRestorePointsStale,
            _ => throw new ArgumentOutOfRangeException(nameof(health), reason, "Unknown health reason."),
        }));
}
