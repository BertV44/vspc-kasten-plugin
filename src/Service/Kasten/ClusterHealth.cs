namespace VspcKastenPlugin.Kasten;

public enum HealthState
{
    /// <summary>Not read yet since the service started.</summary>
    Unknown,
    Healthy,
    Warning,
    Critical,
}

/// <summary>Why a cluster is not healthy. Stable names: the UI translates them.</summary>
public enum HealthReason
{
    /// <summary>The token expired, or the cluster rejected it (401).</summary>
    TokenRejected,

    /// <summary>The token expires within the warning window.</summary>
    TokenExpiringSoon,

    /// <summary>The policies could not be read at all: address, certificate, network or Kasten missing.</summary>
    ClusterUnreadable,

    /// <summary>Some resources could not be read (for example a missing permission) or a list was cut.</summary>
    ReadIncomplete,

    /// <summary>At least one run, backup or export action failed in the window.</summary>
    ActionsFailed,

    /// <summary>At least one action is in AttemptFailed: a phase is being retried.</summary>
    ActionsRetrying,

    /// <summary>A policy has a validation other than Success.</summary>
    PolicyInvalid,

    /// <summary>A profile has the validation Failed.</summary>
    ProfileInvalid,

    /// <summary>The license in the latest report is not Valid.</summary>
    LicenseNotValid,

    /// <summary>There is no Kasten report, or the newest one is older than the configured age.</summary>
    ReportMissingOrOld,

    /// <summary>An application namespace has restore points, and the newest one is older than the configured age.</summary>
    RestorePointsStale,
}

public sealed record ClusterHealth(HealthState State, IReadOnlyList<HealthReason> Reasons);

/// <summary>
/// The health rules of the plugin. They are a choice of this project, not a Kasten definition:
/// docs/health-rules.md lists them.
/// </summary>
public static class ClusterHealthRules
{
    private static readonly HashSet<HealthReason> Critical =
    [
        HealthReason.TokenRejected,
        HealthReason.ClusterUnreadable,
        HealthReason.ActionsFailed,
        HealthReason.ProfileInvalid,
        HealthReason.LicenseNotValid,
    ];

    public static ClusterHealth Evaluate(ClusterStatus status, TokenInfo token, KastenOptions options, DateTimeOffset now)
    {
        var reasons = new List<HealthReason>();
        var errors = new[] { status.Policies.Error, status.Profiles.Error, status.Report.Error }
            .Concat(status.Actions.Select(actions => actions.Error))
            .Append(status.RestorePoints?.Error)
            .OfType<ReadError>()
            .ToList();

        if (token.State == TokenState.Expired || errors.Any(error => error.Kind == ReadErrorKind.TokenRejected))
        {
            reasons.Add(HealthReason.TokenRejected);
        }
        else if (token.State == TokenState.ExpiringSoon)
        {
            reasons.Add(HealthReason.TokenExpiringSoon);
        }

        if (status.Policies.Error is { Kind: not ReadErrorKind.TokenRejected and not ReadErrorKind.Forbidden })
        {
            reasons.Add(HealthReason.ClusterUnreadable);
        }
        else if (errors.Any(error => error.Kind != ReadErrorKind.TokenRejected)
            || status.Policies.Truncated || status.Profiles.Truncated || status.Report.Truncated
            || status.RestorePoints?.Truncated == true
            || status.Actions.Any(actions => actions.Truncated))
        {
            reasons.Add(HealthReason.ReadIncomplete);
        }

        if (status.Actions.Any(actions => actions.ByState?.GetValueOrDefault("Failed") > 0))
        {
            reasons.Add(HealthReason.ActionsFailed);
        }

        if (status.Actions.Any(actions => actions.ByState?.GetValueOrDefault("AttemptFailed") > 0))
        {
            reasons.Add(HealthReason.ActionsRetrying);
        }

        if (status.Policies.Items?.Any(policy => policy.Validation is not null and not "Success") == true)
        {
            reasons.Add(HealthReason.PolicyInvalid);
        }

        if (status.Profiles.Items?.Any(profile => profile.Validation == "Failed") == true)
        {
            reasons.Add(HealthReason.ProfileInvalid);
        }

        if (status.Report.Latest?.Licensing?.Status is { } license && license != "Valid")
        {
            reasons.Add(HealthReason.LicenseNotValid);
        }

        if (status.Report.Error is null
            && (status.Report.Latest?.ReportTime is not { } reportTime || reportTime < now.AddHours(-options.ReportMaxAgeHours)))
        {
            reasons.Add(HealthReason.ReportMissingOrOld);
        }

        if (status.RestorePoints?.StaleCount > 0)
        {
            reasons.Add(HealthReason.RestorePointsStale);
        }

        var state = reasons.Count == 0 ? HealthState.Healthy
            : reasons.Any(Critical.Contains) ? HealthState.Critical
            : HealthState.Warning;
        return new ClusterHealth(state, reasons);
    }
}
