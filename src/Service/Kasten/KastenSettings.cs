namespace VspcKastenPlugin.Kasten;

/// <summary>
/// What the Portal Administrator configures for the plugin, kept by the SDK per owner (the provider)
/// and included in the configuration backup. Not secrets.
/// </summary>
public sealed class KastenSettings
{
    /// <summary>Sends the daily summary e-mail to the portal administrators. Off by default.</summary>
    public bool SummaryEmailEnabled { get; set; }

    /// <summary>Sends the summary only when at least one cluster is not healthy.</summary>
    public bool SummaryEmailOnlyWithProblems { get; set; } = true;

    /// <summary>Stored for a later version: the service reports the feature as unavailable and nothing reads this.</summary>
    public bool PerPolicyAlarmsEnabled { get; set; }

    /// <summary>Stored for a later version: the service reports the feature as unavailable and nothing reads this.</summary>
    public bool BillingEnabled { get; set; }
}
