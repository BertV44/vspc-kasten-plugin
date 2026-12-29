using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Veeam.VSPC.Plugin.SDK.Notifications;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Settings;
using VspcKastenPlugin.Kasten;
using VspcKastenPlugin.Localized;
using VspcKastenPlugin.Notifications;
using Xunit;

namespace VspcKastenPlugin.Tests;

public sealed class SummaryEmailTests
{
    private static readonly PluginEmailLimits Limits = new(MaxRecipients: 100, MaxBlocks: 100, MaxTableRows: 3, MaxContentBytes: 256 * 1024, MaxAttachmentBytes: 10 * 1024 * 1024);
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 7, 0, 0, TimeSpan.Zero);

    private static ClusterOverview Row(string name, HealthState state, HealthReason[]? reasons = null, TokenState token = TokenState.Valid, DateTimeOffset? expires = null) =>
        new(Guid.NewGuid(), name, $"https://{name}.example", new TokenInfo(token, expires, true), new ClusterHealth(state, reasons ?? []), Now, "9.0.13", 3, 0, 0, 10);

    private static readonly KastenSettings OnlyProblems = new() { SummaryEmailEnabled = true, SummaryEmailOnlyWithProblems = true };
    private static readonly KastenSettings Always = new() { SummaryEmailEnabled = true, SummaryEmailOnlyWithProblems = false };

    [Fact]
    public void Compose_says_nothing_without_a_cluster_or_when_every_cluster_is_healthy_and_only_problems_are_wanted()
    {
        Assert.Null(SummaryEmail.Compose([], Always, Limits));
        Assert.Null(SummaryEmail.Compose([Row("a", HealthState.Healthy), Row("b", HealthState.Healthy)], OnlyProblems, Limits));
    }

    [Fact]
    public void Compose_sends_the_all_healthy_summary_when_problems_only_is_off()
    {
        var email = SummaryEmail.Compose([Row("a", HealthState.Healthy)], Always, Limits)!;

        var table = email.Blocks.OfType<PluginEmailTableBlock>().Single();
        Assert.Equal("a", Assert.Single(table.Rows)[0]);
    }

    [Fact]
    public void Compose_states_the_counts_and_lists_the_clusters_that_need_a_look_worst_first()
    {
        var soon = new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var rows = new[]
        {
            Row("ok", HealthState.Healthy),
            Row("warn", HealthState.Warning, [HealthReason.TokenExpiringSoon], TokenState.ExpiringSoon, soon),
            Row("crit", HealthState.Critical, [HealthReason.ActionsFailed, HealthReason.ProfileInvalid]),
            Row("fresh", HealthState.Unknown, token: TokenState.Missing),
        };

        var email = SummaryEmail.Compose(rows, OnlyProblems, Limits)!;

        Assert.Equal(ResourcesTemplates.SummaryEmailSubject.Format(critical: 1, warning: 1, unknown: 1, healthy: 1), email.Subject);
        var facts = email.Blocks.OfType<PluginEmailFactsBlock>().Single().Facts;
        Assert.Equal([(Resources.EmailHealthCritical, "1"), (Resources.EmailHealthWarning, "1"), (Resources.EmailHealthUnknown, "1"), (Resources.EmailHealthHealthy, "1")],
            facts.Select(fact => (fact.Label, fact.Value)));

        var table = email.Blocks.OfType<PluginEmailTableBlock>().Single();
        Assert.Equal([Resources.EmailColumnCluster, Resources.EmailColumnHealth, Resources.EmailColumnReasons, Resources.EmailColumnTokenExpiry], table.Headers);
        Assert.Equal(["crit", "warn", "fresh"], table.Rows.Select(row => row[0]));
        Assert.All(table.Rows, row => Assert.Equal(table.Headers.Count, row.Count));
        Assert.Equal(ClusterAlarms.Describe(new ClusterHealth(HealthState.Critical, [HealthReason.ActionsFailed, HealthReason.ProfileInvalid])), table.Rows[0][2]);
        Assert.Equal("2027-01-05", table.Rows[1][3]);
        Assert.Equal(Resources.EmailTokenMissing, table.Rows[2][2]);
        Assert.Null(table.Caption);
        Assert.Contains(email.Recipients, recipient => recipient.Role == PluginEmailRecipientRole.PortalAdmins);
        Assert.DoesNotContain("ok", table.Rows.Select(row => row[0]));
    }

    [Fact]
    public void Compose_cuts_the_table_at_the_limit_and_says_so()
    {
        var rows = Enumerable.Range(1, 5).Select(i => Row($"c{i}", HealthState.Critical)).ToList();

        var table = SummaryEmail.Compose(rows, OnlyProblems, Limits)!.Blocks.OfType<PluginEmailTableBlock>().Single();

        Assert.Equal(Limits.MaxTableRows, table.Rows.Count);
        Assert.Equal(ResourcesTemplates.EmailTableCaption.Format(shown: 3, total: 5), table.Caption);
    }

    [Fact]
    public void Compose_keeps_the_subject_and_the_table_inside_the_VSPC_limits()
    {
        var email = SummaryEmail.Compose([Row(new string('x', 300), HealthState.Critical)], OnlyProblems, Limits)!;

        Assert.True(email.Subject.Length <= SummaryEmail.MaxSubjectLength);
        Assert.True(email.Blocks.OfType<PluginEmailTableBlock>().Single().Headers.Count <= 10);
    }
}

public sealed class SummaryEmailSenderTests
{
    private static readonly PluginEmailLimits Limits = new(100, 100, 500, 256 * 1024, 10 * 1024 * 1024);

    private readonly IPluginSettings<KastenSettings> _settings = Substitute.For<IPluginSettings<KastenSettings>>();
    private readonly IClusterOverviews _overviews = Substitute.For<IClusterOverviews>();
    private readonly IPluginEmailNotifier _notifier = Substitute.For<IPluginEmailNotifier>();

    private SummaryEmailSender Sender(KastenSettings settings, bool canSend = true, params ClusterOverview[] rows)
    {
        _settings.Get(PluginOwners.Provider).Returns(settings);
        _overviews.ListAsync(PluginOwners.Provider, Arg.Any<CancellationToken>()).Returns(rows);
        _notifier.GetEmailCapabilitiesAsync(Arg.Any<CancellationToken>()).Returns(new PluginEmailCapabilities(canSend, canSend, canSend, canSend, "vspc@example.com", Limits));
        _notifier.SendEmailAsync(Arg.Any<PluginEmail>(), Arg.Any<CancellationToken>()).Returns(new PluginEmailResult(true, 2, null));
        return new SummaryEmailSender(_settings, _overviews, _notifier, NullLogger<SummaryEmailSender>.Instance);
    }

    private static ClusterOverview Row(string name, HealthState state) =>
        new(Guid.NewGuid(), name, $"https://{name}.example", new TokenInfo(TokenState.Valid, null, false), new ClusterHealth(state, state == HealthState.Critical ? [HealthReason.ActionsFailed] : []), null, null, null, null, null, null);

    [Fact]
    public async Task When_disabled_nothing_is_sent_and_VSPC_is_not_asked()
    {
        var sender = Sender(new KastenSettings { SummaryEmailEnabled = false }, rows: Row("bad", HealthState.Critical));

        Assert.False(await sender.SendAsync(CancellationToken.None));

        await _notifier.DidNotReceiveWithAnyArgs().SendEmailAsync(default!, default);
        await _notifier.DidNotReceiveWithAnyArgs().GetEmailCapabilitiesAsync(default);
    }

    [Fact]
    public async Task When_every_cluster_is_healthy_and_only_problems_are_wanted_nothing_is_sent()
    {
        var sender = Sender(new KastenSettings { SummaryEmailEnabled = true }, rows: [Row("a", HealthState.Healthy), Row("b", HealthState.Healthy)]);

        Assert.False(await sender.SendAsync(CancellationToken.None));

        await _notifier.DidNotReceiveWithAnyArgs().SendEmailAsync(default!, default);
    }

    [Fact]
    public async Task A_critical_cluster_sends_one_message_to_the_portal_administrators()
    {
        var sender = Sender(new KastenSettings { SummaryEmailEnabled = true }, rows: [Row("a", HealthState.Healthy), Row("bad", HealthState.Critical)]);

        Assert.True(await sender.SendAsync(CancellationToken.None));

        var sent = Assert.Single(_notifier.ReceivedCalls(), call => call.GetMethodInfo().Name == nameof(IPluginEmailNotifier.SendEmailAsync));
        var email = (PluginEmail)sent.GetArguments()[0]!;
        Assert.Equal("bad", Assert.Single(email.Blocks.OfType<PluginEmailTableBlock>().Single().Rows)[0]);
        Assert.Contains(email.Recipients, recipient => recipient.Role == PluginEmailRecipientRole.PortalAdmins);
        Assert.Equal(Resources.EmailHealthCritical, email.Blocks.OfType<PluginEmailFactsBlock>().Single().Facts.First().Label);
    }

    [Fact]
    public async Task When_VSPC_cannot_send_nothing_is_sent()
    {
        var sender = Sender(new KastenSettings { SummaryEmailEnabled = true }, canSend: false, rows: Row("bad", HealthState.Critical));

        Assert.False(await sender.SendAsync(CancellationToken.None));

        await _notifier.DidNotReceiveWithAnyArgs().SendEmailAsync(default!, default);
    }

    [Fact]
    public async Task A_message_that_VSPC_suppresses_is_not_an_error()
    {
        var sender = Sender(new KastenSettings { SummaryEmailEnabled = true }, rows: Row("bad", HealthState.Critical));
        _notifier.SendEmailAsync(Arg.Any<PluginEmail>(), Arg.Any<CancellationToken>()).Returns(new PluginEmailResult(false, 0, "Notifications are off."));

        Assert.False(await sender.SendAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_job_logs_a_failed_send_and_does_not_throw()
    {
        var sender = Sender(new KastenSettings { SummaryEmailEnabled = true }, rows: Row("bad", HealthState.Critical));
        _notifier.SendEmailAsync(Arg.Any<PluginEmail>(), Arg.Any<CancellationToken>()).Returns<PluginEmailResult>(_ => throw new InvalidOperationException("VSPC is down"));

        await new SummaryEmailJob(sender, NullLogger<SummaryEmailJob>.Instance).RunAsync(CancellationToken.None);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class SummaryEmailJobTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    [Fact]
    public async Task The_job_is_registered_and_with_the_default_settings_asks_nothing_of_VSPC()
    {
        await using var scope = host.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<SummaryEmailJob>().RunAsync(CancellationToken.None);
    }
}
