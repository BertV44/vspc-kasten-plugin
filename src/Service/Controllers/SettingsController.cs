using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Veeam.VSPC.Plugin.SDK.Audit;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Settings;
using VspcKastenPlugin.Kasten;

namespace VspcKastenPlugin.Controllers;

/// <summary>Which optional features this version of the service offers. The UI shows a setting only when its feature is true.</summary>
public sealed record SettingsFeatures(bool PerPolicyAlarms, bool Billing);

public sealed record KastenSettingsView(
    bool SummaryEmailEnabled,
    bool SummaryEmailOnlyWithProblems,
    bool PerPolicyAlarmsEnabled,
    bool BillingEnabled,
    SettingsFeatures Features);

/// <summary>A setting left out keeps its value.</summary>
public sealed record KastenSettingsInput(
    bool? SummaryEmailEnabled,
    bool? SummaryEmailOnlyWithProblems,
    bool? PerPolicyAlarmsEnabled,
    bool? BillingEnabled);

/// <summary>The plugin settings. Reading is for the Portal Administrator and the Portal Operator, saving for the Portal Administrator.</summary>
[ApiController]
[Route("api/v1/kasten/settings")]
public sealed class SettingsController(
    IPluginSettings<KastenSettings> settings,
    IPluginOwnerScopeAccessor owner,
    IVspcAuditLog audit,
    ClusterAlarms alarms,
    KastenBilling billing) : ControllerBase
{
    /// <summary>Per-policy alarms and billing are offered.</summary>
    public static readonly SettingsFeatures Features = new(PerPolicyAlarms: true, Billing: true);

    private Guid OwnerUid => owner.Require().OwnerUid;

    [HttpGet]
    public KastenSettingsView Get() => ToView(settings.Get(OwnerUid));

    [HttpPut]
    [Authorize(Policy = PluginPolicies.PortalAdministrator)]
    public async Task<KastenSettingsView> Put(KastenSettingsInput input, CancellationToken cancellationToken)
    {
        var diff = new VspcAuditDiff();
        var updated = await settings.UpdateAsync(
            OwnerUid,
            current =>
            {
                diff.Track("Summary e-mail", current.SummaryEmailEnabled, input.SummaryEmailEnabled ?? current.SummaryEmailEnabled)
                    .Track("Summary e-mail only with problems", current.SummaryEmailOnlyWithProblems, input.SummaryEmailOnlyWithProblems ?? current.SummaryEmailOnlyWithProblems)
                    .Track("Per-policy alarms", current.PerPolicyAlarmsEnabled, input.PerPolicyAlarmsEnabled ?? current.PerPolicyAlarmsEnabled)
                    .Track("Billing", current.BillingEnabled, input.BillingEnabled ?? current.BillingEnabled);

                current.SummaryEmailEnabled = input.SummaryEmailEnabled ?? current.SummaryEmailEnabled;
                current.SummaryEmailOnlyWithProblems = input.SummaryEmailOnlyWithProblems ?? current.SummaryEmailOnlyWithProblems;
                current.PerPolicyAlarmsEnabled = input.PerPolicyAlarmsEnabled ?? current.PerPolicyAlarmsEnabled;
                current.BillingEnabled = input.BillingEnabled ?? current.BillingEnabled;
            },
            cancellationToken);

        // Turned off: the policy alarms already raised are resolved now, not at the next read.
        if (!updated.PerPolicyAlarmsEnabled)
        {
            await alarms.ResolveAllPolicyAlarmsAsync(cancellationToken);
        }

        // Turned on: the charge is registered now, not at the next start. Turned off: it stays registered and only the
        // daily usage stops (KastenBilling.EnsureChargesAsync). A failure is logged inside and tried again later.
        if (updated.BillingEnabled)
        {
            await billing.EnsureChargesAsync(cancellationToken);
        }

        // A save that moves nothing leaves no record.
        if (diff.HasChanges)
        {
            await audit.RecordAsync(diff.ToEvent("settings.changed", "Kasten K10 plugin settings"), cancellationToken);
        }

        return ToView(updated);
    }

    private static KastenSettingsView ToView(KastenSettings value) => new(
        value.SummaryEmailEnabled,
        value.SummaryEmailOnlyWithProblems,
        value.PerPolicyAlarmsEnabled,
        value.BillingEnabled,
        Features);
}
