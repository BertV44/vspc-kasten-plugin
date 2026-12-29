using System.Globalization;
using Microsoft.Extensions.Logging;
using Veeam.VSPC.Plugin.SDK.Notifications;
using Veeam.VSPC.Plugin.SDK.Scheduling;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Settings;
using VspcKastenPlugin.Kasten;
using VspcKastenPlugin.Localized;

namespace VspcKastenPlugin.Notifications;

/// <summary>
/// The message of the summary e-mail, composed from the overview as plain values, so that a test asserts the blocks
/// without a notifier. Texts follow the portal language (the service resources).
/// </summary>
public static class SummaryEmail
{
    /// <summary>VSPC refuses a subject of more than 255 characters, which the capabilities answer does not list.</summary>
    public const int MaxSubjectLength = 255;

    /// <summary>VSPC refuses a table of more than 10 columns, which the capabilities answer does not list.</summary>
    public const int Columns = 4;

    /// <returns>The message, or null when there is nothing to say: no cluster, or only healthy clusters and the setting
    /// asks for problems only.</returns>
    public static PluginEmail? Compose(IReadOnlyList<ClusterOverview> overview, KastenSettings settings, PluginEmailLimits limits)
    {
        if (overview.Count == 0)
        {
            return null;
        }

        int Count(HealthState state) => overview.Count(row => row.Health.State == state);
        var problems = overview.Where(row => row.Health.State != HealthState.Healthy).ToList();
        if (settings.SummaryEmailOnlyWithProblems && problems.Count == 0)
        {
            return null;
        }

        var subject = ResourcesTemplates.SummaryEmailSubject.Format(
            critical: Count(HealthState.Critical),
            warning: Count(HealthState.Warning),
            unknown: Count(HealthState.Unknown),
            healthy: Count(HealthState.Healthy));

        // With "only with problems" the table lists the clusters that need a look; otherwise every cluster.
        var listed = (settings.SummaryEmailOnlyWithProblems ? problems : [.. overview])
            .OrderByDescending(row => Severity(row.Health.State))
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var shown = listed.Take(Math.Max(0, limits.MaxTableRows)).ToList();

        return PluginEmail.Create(subject.Length > MaxSubjectLength ? subject[..MaxSubjectLength] : subject)
            .Title(Resources.SummaryEmailTitle)
            .Paragraph(Resources.SummaryEmailIntro)
            .Facts(
                (Resources.EmailHealthCritical, Count(HealthState.Critical).ToString(CultureInfo.InvariantCulture)),
                (Resources.EmailHealthWarning, Count(HealthState.Warning).ToString(CultureInfo.InvariantCulture)),
                (Resources.EmailHealthUnknown, Count(HealthState.Unknown).ToString(CultureInfo.InvariantCulture)),
                (Resources.EmailHealthHealthy, Count(HealthState.Healthy).ToString(CultureInfo.InvariantCulture)))
            .Table(
                [Resources.EmailColumnCluster, Resources.EmailColumnHealth, Resources.EmailColumnReasons, Resources.EmailColumnTokenExpiry],
                shown.Select(row => (IReadOnlyList<string>)[row.Name, HealthText(row.Health.State), Reasons(row), Expiry(row.Token)]),
                // Say what was cut: a table that stops at the cap reads as the whole list.
                caption: shown.Count < listed.Count
                    ? ResourcesTemplates.EmailTableCaption.Format(shown: shown.Count, total: listed.Count)
                    : null)
            .To(PluginEmailRecipients.PortalAdmins)
            .Build();
    }

    private static int Severity(HealthState state) => state switch
    {
        HealthState.Critical => 3,
        HealthState.Warning => 2,
        HealthState.Unknown => 1,
        _ => 0,
    };

    private static string HealthText(HealthState state) => state switch
    {
        HealthState.Critical => Resources.EmailHealthCritical,
        HealthState.Warning => Resources.EmailHealthWarning,
        HealthState.Healthy => Resources.EmailHealthHealthy,
        _ => Resources.EmailHealthUnknown,
    };

    private static string Reasons(ClusterOverview row)
    {
        if (row.Health.Reasons.Count > 0)
        {
            return ClusterAlarms.Describe(row.Health);
        }

        // No reason without a read: say why, so that an Unknown row is not an empty one.
        return row.Health.State == HealthState.Unknown
            ? row.Token.State == TokenState.Missing ? Resources.EmailTokenMissing : Resources.EmailNotRead
            : string.Empty;
    }

    private static string Expiry(TokenInfo token) => token.State == TokenState.Missing
        ? Resources.EmailTokenMissing
        : token.ExpiresAt is { } at ? at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "-";
}

/// <summary>
/// Sends the summary unless it is off, VSPC cannot send, or there is nothing to say. VSPC is asked first whether a
/// send would go out, so that a provider without a mail server does not fail the job on every run.
/// </summary>
public sealed class SummaryEmailSender(
    IPluginSettings<KastenSettings> settings,
    IClusterOverviews overviews,
    IPluginEmailNotifier notifier,
    ILogger<SummaryEmailSender> logger)
{
    /// <returns>True when a message was handed to VSPC and sent.</returns>
    public async Task<bool> SendAsync(CancellationToken ct)
    {
        var current = settings.Get(PluginOwners.Provider);
        if (!current.SummaryEmailEnabled)
        {
            return false;
        }

        var capabilities = await notifier.GetEmailCapabilitiesAsync(ct);
        if (!capabilities.CanSend)
        {
            logger.LogWarning(
                "Not sending the Kasten summary e-mail: VSPC cannot send e-mail (smtp={Smtp}, sender={Sender}, enabled={Enabled}).",
                capabilities.SmtpConfigured, capabilities.SenderConfigured, capabilities.NotificationsEnabled);
            return false;
        }

        var email = SummaryEmail.Compose(await overviews.ListAsync(PluginOwners.Provider, ct), current, capabilities.Limits);
        if (email is null)
        {
            logger.LogInformation("No Kasten summary e-mail to send: no cluster, or every cluster is healthy.");
            return false;
        }

        var result = await notifier.SendEmailAsync(email, ct);
        if (!result.Sent)
        {
            logger.LogInformation("VSPC did not send the Kasten summary e-mail: {Reason}", result.SkippedReason);
            return false;
        }

        logger.LogInformation("Sent the Kasten summary e-mail to {RecipientCount} recipient(s).", result.RecipientCount);
        return true;
    }
}

/// <summary>
/// Daily at 07:00 UTC; an operator changes it under <c>VspcPlugin:Jobs:SummaryEmailJob:Cron</c>. A failed send is logged and
/// not raised: the job state and the plugin card describe the plugin's own health, not the mail pipeline of VSPC.
/// </summary>
public sealed class SummaryEmailJob(SummaryEmailSender sender, ILogger<SummaryEmailJob> logger) : IPluginJob
{
    public const string DefaultCron = "0 7 * * *";

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await sender.SendAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not send the Kasten summary e-mail");
        }
    }
}
