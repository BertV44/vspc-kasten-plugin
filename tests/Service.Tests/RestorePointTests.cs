using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Veeam.VSPC.Plugin.SDK.Alarms;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Settings;
using Veeam.VSPC.Plugin.SDK.Testing;
using VspcKastenPlugin.Controllers;
using VspcKastenPlugin.Kasten;
using Xunit;

namespace VspcKastenPlugin.Tests;

/// <summary>Restore point freshness: the mapping from samples shaped like Kasten 9.0.13, and the read through the API.</summary>
public sealed class RestorePointMappingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(48);

    private static (KastenList?, ReadError?) List(JsonArray items, bool truncated = false) =>
        (new KastenList([.. items.Select(item => JsonSerializer.SerializeToElement(item))], truncated), null);

    [Fact]
    public void Restore_points_are_summarized_per_application_namespace_oldest_first()
    {
        var section = ClusterStatusReader.ToRestorePoints(List(KastenSamples.RestorePoints(Now)), MaxAge, Now);

        Assert.Null(section.Error);
        Assert.Equal((3, 0, false, false), (section.NamespaceCount, section.StaleCount, section.Truncated, section.Capped));
        // Oldest newest-restore-point first: mysql (12 h), then billing (6 h), then shop (5 h).
        Assert.Equal(["k10-test-mysql", "billing", "shop"], section.Items!.Select(item => item.Namespace));
        var shop = section.Items!.Single(item => item.Namespace == "shop");
        Assert.Equal(2, shop.Count);
        Assert.Equal(Now.AddHours(-5), shop.Newest);
        Assert.Equal(["daily-apps"], shop.Policies);
        Assert.False(shop.Stale);
    }

    [Fact]
    public void A_namespace_whose_newest_restore_point_is_older_than_the_limit_is_stale()
    {
        JsonArray points =
        [
            KastenSamples.RestorePoint("old-1", "legacy", Now.AddHours(-100), "weekly"),
            KastenSamples.RestorePoint("old-2", "legacy", Now.AddHours(-49), "weekly"),
            KastenSamples.RestorePoint("new-1", "shop", Now.AddHours(-47), "daily"),
        ];

        var section = ClusterStatusReader.ToRestorePoints(List(points), MaxAge, Now);

        Assert.Equal(1, section.StaleCount);
        Assert.True(section.Items!.Single(item => item.Namespace == "legacy").Stale);
        Assert.False(section.Items!.Single(item => item.Namespace == "shop").Stale);
        Assert.Equal("legacy", section.Items![0].Namespace);
    }

    [Fact]
    public void The_namespace_label_wins_over_the_object_namespace_and_the_creation_time_is_the_fallback()
    {
        JsonArray points =
        [
            // No appNamespace label: the namespace of the object. No actionTime: the creation time (2 minutes after the nominal time).
            KastenSamples.RestorePoint("a", "plain", Now.AddHours(-3), "p1", appNamespace: null, withActionTime: false),
            KastenSamples.RestorePoint("b", "holder", Now.AddHours(-2), policy: null, appNamespace: "labelled"),
        ];

        var section = ClusterStatusReader.ToRestorePoints(List(points), MaxAge, Now);

        var plain = section.Items!.Single(item => item.Namespace == "plain");
        Assert.Equal(Now.AddHours(-3).AddMinutes(2), plain.Newest);
        var labelled = section.Items!.Single(item => item.Namespace == "labelled");
        Assert.Empty(labelled.Policies);
        Assert.DoesNotContain(section.Items!, item => item.Namespace == "holder");
    }

    [Fact]
    public void A_long_list_is_cut_after_the_oldest_namespaces_and_marked_capped()
    {
        var points = new JsonArray([.. Enumerable.Range(0, 250).Select(i =>
            KastenSamples.RestorePoint($"rp-{i}", $"ns-{i:000}", Now.AddHours(i < 3 ? -100 : -1).AddMinutes(-i), "daily"))]);

        var section = ClusterStatusReader.ToRestorePoints(List(points, truncated: true), MaxAge, Now);

        Assert.Equal(200, section.Items!.Count);
        Assert.True(section.Capped);
        Assert.True(section.Truncated);
        Assert.Equal((250, 3), (section.NamespaceCount, section.StaleCount));
        // The stale ones are in the part that is kept.
        Assert.Equal(3, section.Items.Count(item => item.Stale));
    }

    [Fact]
    public void A_failed_read_is_an_error_and_no_items()
    {
        var section = ClusterStatusReader.ToRestorePoints((null, new ReadError(ReadErrorKind.Forbidden, 403)), MaxAge, Now);

        Assert.Null(section.Items);
        Assert.Equal(ReadErrorKind.Forbidden, section.Error!.Kind);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class RestorePointReadTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private Task<ClusterSummary> AddAsync(FakeKubernetes cluster, string name, DateTimeOffset now) =>
        host.CreateAsync(new ClusterInput(name, cluster.Endpoint(), null, KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem));

    [Fact]
    public async Task The_cluster_wide_list_is_read_with_a_GET_and_summarized()
    {
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now));
        var added = await AddAsync(cluster, "restore-points", now);

        var status = await host.StatusAsync(added.Id);

        var restorePoints = status.RestorePoints!;
        Assert.Null(restorePoints.Error);
        Assert.Equal(3, restorePoints.NamespaceCount);
        Assert.Equal(0, restorePoints.StaleCount);
        Assert.Equal(2, restorePoints.Items!.Single(item => item.Namespace == "shop").Count);
        Assert.Contains(cluster.Requests, request => request.Path == KastenSamples.RestorePointsPath && request.Method == "GET");
    }

    [Fact]
    public async Task A_stale_namespace_gives_a_warning_and_the_text_of_the_reason()
    {
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, context =>
            context.Request.Path == KastenSamples.RestorePointsPath
                ? KastenSamples.WriteListAsync(context, [.. KastenSamples.RestorePoints(now).Select(item => item!.DeepClone()), KastenSamples.RestorePoint("old", "legacy", now.AddHours(-72), "weekly")])
                : KastenSamples.Cluster(now)(context));
        var added = await AddAsync(cluster, "stale", now);

        var detail = await host.RefreshAsync(added.Id);

        Assert.Equal(1, detail.Status!.RestorePoints!.StaleCount);
        Assert.Contains(HealthReason.RestorePointsStale, detail.Health.Reasons);
        Assert.Equal("An application has no recent restore point", ClusterAlarms.Describe(new ClusterHealth(HealthState.Warning, [HealthReason.RestorePointsStale])));
        Assert.Equal("legacy", detail.Status.RestorePoints.Items![0].Namespace);
    }

    [Fact]
    public async Task A_missing_right_on_restore_points_leaves_the_cluster_readable()
    {
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, context =>
            context.Request.Path == KastenSamples.RestorePointsPath ? KastenSamples.Status(context, 403) : KastenSamples.Cluster(now)(context));
        var added = await AddAsync(cluster, "no-right", now);

        var detail = await host.RefreshAsync(added.Id);

        Assert.Equal(ReadErrorKind.Forbidden, detail.Status!.RestorePoints!.Error!.Kind);
        Assert.Null(detail.Status.RestorePoints.Items);
        Assert.Null(detail.Status.Policies.Error);
        Assert.Contains(HealthReason.ReadIncomplete, detail.Health.Reasons);
        Assert.DoesNotContain(HealthReason.ClusterUnreadable, detail.Health.Reasons);
        Assert.DoesNotContain(HealthReason.RestorePointsStale, detail.Health.Reasons);
    }
}

/// <summary>A cancellation in the middle of the per-policy alarms of one pass.</summary>
public sealed class PolicyAlarmCancellationTests
{
    [Fact]
    public async Task An_alarm_raised_before_a_cancellation_is_still_remembered_so_that_it_can_be_resolved_later()
    {
        var now = DateTimeOffset.UtcNow;
        var clusterId = Guid.NewGuid();
        var cluster = new KastenCluster { Id = clusterId, Name = "cancelled", Endpoint = "https://api.cancelled.example:6443", Token = "token", TokenSavedAt = now };
        PolicyStatus Policy(string name) => new(name, "@daily", false, ["backup"], "Success", new ActionRun("Failed", now.AddHours(-1), now.AddHours(-1), "boom"));
        var status = new ClusterStatus(
            clusterId, "cancelled", now, TokenExpiry.Describe(cluster, new KastenOptions(), now),
            new ReportSection(null, false, null),
            new Section<PolicyStatus>([Policy("first"), Policy("second"), Policy("third")], false, null),
            new Section<ProfileStatus>([], false, null),
            [new ActionSummary("run", now.AddHours(-24), new Dictionary<string, int>(), [], false, null)]);

        using var cancellation = new CancellationTokenSource();
        var reporter = Substitute.For<IPluginAlarmReporter>();
        var policyCalls = 0;
        reporter
            .ActivateAsync(Arg.Any<string>(), ClusterAlarmTemplates.PolicyFailedTemplateId, Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (++policyCalls == 1)
                {
                    return Task.CompletedTask;
                }

                cancellation.Cancel();
                return Task.FromException(new OperationCanceledException(cancellation.Token));
            });
        var settings = Substitute.For<IPluginSettings<KastenSettings>>();
        settings.Get(Arg.Any<Guid>()).Returns(new KastenSettings { PerPolicyAlarmsEnabled = true });
        var cache = new ClusterStatusCache();
        var alarms = new ClusterAlarms(reporter, cache, settings, Options.Create(new KastenOptions()), TimeProvider.System, NullLogger<ClusterAlarms>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => alarms.ReportAsync(cluster, status, cancellation.Token));

        Assert.Equal(2, policyCalls);
        var remembered = cache.GetPolicyAlarms(clusterId);
        Assert.Equal(["first"], remembered.Values);
        Assert.Equal([ClusterAlarmTemplates.PolicyActivationId(clusterId, "first")], remembered.Keys);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class PolicyAlarmTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private static readonly Guid Id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Fact]
    public void The_template_is_stable_and_the_activation_id_is_sanitized()
    {
        var template = new ClusterAlarmTemplates().Build().Single(item => item.TemplateId == "kasten.policy-failed");
        Assert.Equal("Kasten policy failed", template.Name);

        Assert.Equal("kasten.policy-failed.0f8fad5bd9cb469fa16570867728950e.daily-apps", ClusterAlarmTemplates.PolicyActivationId(Id, "daily-apps"));
        var odd = ClusterAlarmTemplates.PolicyActivationId(Id, "a:b c/dé.e_f-g");
        Assert.Equal("kasten.policy-failed.0f8fad5bd9cb469fa16570867728950e.a_b_c_d_.e_f-g", odd);
        Assert.DoesNotContain(':', odd);
    }

    private async Task SetEnabledAsync(bool enabled)
    {
        using var response = await host.SendAsync(HttpMethod.Put, SettingsApi.Settings, PluginTestUsers.ProviderAdmin, new KastenSettingsInput(null, null, enabled, null));
        Assert.Equal(enabled, (await response.ReadAsync<KastenSettingsView>()).PerPolicyAlarmsEnabled);
    }

    /// <summary>The sample cluster, with the last run of daily-apps (and of the paused policy) failed or not.</summary>
    private static Func<HttpContext, Task> Cluster(DateTimeOffset now, Func<bool> failing) => context =>
        context.Request.Path == KastenSamples.RunActionsPath
            ? KastenSamples.WriteListAsync(context, failing()
                ? [
                    KastenSamples.Action("run-ok", "kasten-io", "Complete", now.AddHours(-30), policy: "daily-apps", app: null),
                    KastenSamples.Action("run-bad", "kasten-io", "Failed", now.AddHours(-2), policy: "daily-apps", app: null, error: "snapshot failed"),
                    KastenSamples.Action("run-paused", "kasten-io", "Failed", now.AddHours(-2), policy: "paused-apps", app: null),
                ]
                : KastenSamples.RunActions(now))
            : KastenSamples.Cluster(now)(context);

    private Task<ClusterSummary> AddAsync(FakeKubernetes cluster, string name, DateTimeOffset now) =>
        host.CreateAsync(new ClusterInput(name, cluster.Endpoint(), null, KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem));

    private static string ActivationId(Guid clusterId, string policy) => ClusterAlarmTemplates.PolicyActivationId(clusterId, policy);

    private Task ReceivedActivationsAsync(int count, string? activationId = null)
    {
        host.Alarms.Received(count).ActivateAsync(
            activationId is null ? Arg.Any<string>() : Arg.Is<string>(id => id == activationId),
            ClusterAlarmTemplates.PolicyFailedTemplateId,
            Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>());
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Nothing_is_raised_while_the_setting_is_off()
    {
        await SetEnabledAsync(false);
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, Cluster(now, () => true));
        var added = await AddAsync(cluster, "off", now);
        host.Alarms.ClearReceivedCalls();

        await host.RefreshAsync(added.Id);

        await ReceivedActivationsAsync(0);
        await host.Alarms.DidNotReceive().ResolveAsync(Arg.Is<string>(id => id.StartsWith("kasten.policy-failed.")), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_failed_policy_raises_an_error_and_a_later_success_resolves_it()
    {
        await SetEnabledAsync(true);
        var now = DateTimeOffset.UtcNow;
        var failing = true;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, Cluster(now, () => failing));
        var added = await AddAsync(cluster, "policies", now);
        var id = ActivationId(added.Id, "daily-apps");
        host.Alarms.ClearReceivedCalls();

        await host.RefreshAsync(added.Id);

        // One alarm: the paused policy does not raise one even though its last run failed.
        await ReceivedActivationsAsync(1);
        await host.Alarms.Received(1).ActivateAsync(
            id,
            "kasten.policy-failed",
            "Kasten policy daily-apps on policies: last run failed",
            PluginAlarmSeverity.Error,
            Arg.Is<string>(text => text.Contains("snapshot failed")),
            Arg.Any<string>(),
            "policies/daily-apps",
            "Kasten policy",
            null,
            Arg.Any<DateTimeOffset?>(),
            Arg.Any<CancellationToken>());
        Assert.DoesNotContain(':', id);

        failing = false;
        await host.RefreshAsync(added.Id);

        await host.Alarms.Received(1).ResolveAsync(id, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Turning_the_setting_off_resolves_the_alarms_raised()
    {
        await SetEnabledAsync(true);
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, Cluster(now, () => true));
        var added = await AddAsync(cluster, "disabled-later", now);
        await host.RefreshAsync(added.Id);
        host.Alarms.ClearReceivedCalls();

        await SetEnabledAsync(false);

        await host.Alarms.Received(1).ResolveAsync(ActivationId(added.Id, "daily-apps"), Arg.Any<string>(), Arg.Any<CancellationToken>());

        // Read again with the setting off: nothing is raised again.
        host.Alarms.ClearReceivedCalls();
        await host.RefreshAsync(added.Id);
        await ReceivedActivationsAsync(0);
    }

    [Fact]
    public async Task Removing_the_cluster_resolves_its_policy_alarms()
    {
        await SetEnabledAsync(true);
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, Cluster(now, () => true));
        var added = await AddAsync(cluster, "removed", now);
        await host.RefreshAsync(added.Id);
        host.Alarms.ClearReceivedCalls();

        using (await host.SendAsync(HttpMethod.Delete, $"{Api.Clusters}/{added.Id}", PluginTestUsers.ProviderAdmin))
        {
        }

        await host.Alarms.Received(1).ResolveAsync(ActivationId(added.Id, "daily-apps"), Arg.Is<string>(text => text.Contains("removed")), Arg.Any<CancellationToken>());
        await SetEnabledAsync(false);
    }

    [Fact]
    public async Task A_policy_that_disappears_resolves_its_alarm_and_an_unreadable_cluster_keeps_it()
    {
        await SetEnabledAsync(true);
        var now = DateTimeOffset.UtcNow;
        var mode = "failing";
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, context => mode switch
        {
            "denied" => KastenSamples.Status(context, 403),
            "gone" when context.Request.Path == KastenSamples.PoliciesPath =>
                KastenSamples.WriteListAsync(context, [KastenSamples.Policies()[1]!.DeepClone()]),
            _ => Cluster(now, () => true)(context),
        });
        var added = await AddAsync(cluster, "vanishing", now);
        var id = ActivationId(added.Id, "daily-apps");
        await host.RefreshAsync(added.Id);
        host.Alarms.ClearReceivedCalls();

        // The state is unknown: the alarm stays.
        mode = "denied";
        await host.RefreshAsync(added.Id);
        await host.Alarms.DidNotReceive().ResolveAsync(id, Arg.Any<string>(), Arg.Any<CancellationToken>());

        mode = "gone";
        await host.RefreshAsync(added.Id);
        await host.Alarms.Received(1).ResolveAsync(id, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await SetEnabledAsync(false);
    }
}
