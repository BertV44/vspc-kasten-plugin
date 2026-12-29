using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Veeam.AC.REST.Client.Models;
using Veeam.VSPC.Plugin.SDK.Alarms;
using Veeam.VSPC.Plugin.SDK.Audit;
using Veeam.VSPC.Plugin.SDK.Testing;
using Veeam.VSPC.Plugin.SDK.Vspc;
using VspcKastenPlugin.Controllers;
using VspcKastenPlugin.Kasten;
using Xunit;

namespace VspcKastenPlugin.Tests;

internal static class CompanyFakes
{
    public static Company Company(Guid uid, string name) => new() { InstanceUid = uid, Name = name };

    /// <summary>VSPC answers with these companies, and the directory forgets what it kept.</summary>
    public static void Return(this TrustedPluginHost host, bool truncated = false, params Company[] companies)
    {
        host.Companies.ListAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new VspcPage<Company>(companies, truncated));
        host.Services.GetRequiredService<CompanyDirectory>().Invalidate();
    }

    public static void Fail(this TrustedPluginHost host)
    {
        host.Companies.ListAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns<Task<VspcPage<Company>>>(_ => throw new InvalidOperationException("VSPC did not answer"));
        host.Services.GetRequiredService<CompanyDirectory>().Invalidate();
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class CompanyListTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private static readonly Guid Acme = new("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid Beta = new("b0000000-0000-0000-0000-00000000000b");

    [Fact]
    public async Task The_administrator_gets_uid_and_name_by_name_and_nothing_else()
    {
        host.Return(false, CompanyFakes.Company(Beta, "beta"), CompanyFakes.Company(Acme, "Acme"));

        using var response = await host.SendAsync(HttpMethod.Get, Api.Companies, PluginTestUsers.ProviderAdmin);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.True(response.IsSuccessStatusCode);
        Assert.False(json.GetProperty("truncated").GetBoolean());
        var items = json.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["Acme", "beta"], items.Select(item => item.GetProperty("name").GetString()));
        Assert.Equal(["name", "uid"], items[0].EnumerateObject().Select(property => property.Name).Order());
    }

    [Fact]
    public async Task The_list_is_cut_at_500_and_marked_truncated()
    {
        host.Return(false, [.. Enumerable.Range(0, 520).Select(i => CompanyFakes.Company(Guid.NewGuid(), $"company-{i:000}"))]);

        using var response = await host.SendAsync(HttpMethod.Get, Api.Companies, PluginTestUsers.ProviderAdmin);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(500, body.RootElement.GetProperty("items").GetArrayLength());
        Assert.True(body.RootElement.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task A_list_that_VSPC_cut_is_marked_truncated()
    {
        host.Return(true, CompanyFakes.Company(Acme, "Acme"));

        using var response = await host.SendAsync(HttpMethod.Get, Api.Companies, PluginTestUsers.ProviderAdmin);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.True(body.RootElement.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task The_portal_operator_is_refused()
    {
        using var response = await host.SendAsync(HttpMethod.Get, Api.Companies, TrustedPluginHost.ProviderOperator);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_VSPC_that_does_not_answer_is_a_502_with_the_VSPC_error_body()
    {
        host.Fail();

        using var response = await host.SendAsync(HttpMethod.Get, Api.Companies, PluginTestUsers.ProviderAdmin);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("list of companies", (await response.ReadErrorAsync()).Message);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class ClusterCompanyTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private static readonly Guid Acme = new("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid Beta = new("b0000000-0000-0000-0000-00000000000b");
    private static readonly Guid Gone = new("c0000000-0000-0000-0000-00000000000c");

    private static ClusterInput Input(string name, Guid? company) => new(name, $"https://api.{name}.example:6443", null, "token", null, company);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null) =>
        await host.SendAsync(method, path, PluginTestUsers.ProviderAdmin, body);

    [Fact]
    public async Task A_cluster_linked_to_a_company_shows_its_name_and_is_audited_under_the_company()
    {
        host.Return(false, CompanyFakes.Company(Acme, "Acme"));
        host.Audit.ClearReceivedCalls();

        var created = await host.CreateAsync(Input("linked", Acme));

        Assert.Equal((Acme, "Acme", false), (created.CompanyUid, created.CompanyName, created.CompanyUnknown));
        await host.Audit.Received(1).RecordAsync(
            Arg.Is<VspcAuditEvent>(e => e.Code == "cluster.created" && e.OrganizationUid == Acme && e.Metadata!.Values.Contains(Acme.ToString())),
            Arg.Any<CancellationToken>());

        using var list = await SendAsync(HttpMethod.Get, Api.Clusters);
        var row = (await list.ReadAsync<List<ClusterSummary>>()).Single(cluster => cluster.Id == created.Id);
        Assert.Equal("Acme", row.CompanyName);

        using var overview = await SendAsync(HttpMethod.Get, Api.Overview);
        var overviewRow = (await overview.ReadAsync<List<ClusterOverview>>()).Single(cluster => cluster.Id == created.Id);
        Assert.Equal((Acme, "Acme", false), (overviewRow.CompanyUid, overviewRow.CompanyName, overviewRow.CompanyUnknown));

        host.Audit.ClearReceivedCalls();
        using (await SendAsync(HttpMethod.Delete, $"{Api.Clusters}/{created.Id}"))
        {
        }

        await host.Audit.Received(1).RecordAsync(
            Arg.Is<VspcAuditEvent>(e => e.Code == "cluster.deleted" && e.OrganizationUid == Acme),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_cluster_without_a_company_is_audited_under_the_provider_and_asks_VSPC_for_nothing()
    {
        host.Companies.ClearReceivedCalls();
        host.Audit.ClearReceivedCalls();

        var created = await host.CreateAsync(Input("unlinked", null));

        Assert.Null(created.CompanyUid);
        await host.Audit.Received(1).RecordAsync(Arg.Is<VspcAuditEvent>(e => e.Code == "cluster.created" && e.OrganizationUid == null), Arg.Any<CancellationToken>());
        using (await SendAsync(HttpMethod.Get, Api.Clusters))
        {
        }

        Assert.Empty(host.Companies.ReceivedCalls());
    }

    [Fact]
    public async Task A_company_that_VSPC_does_not_return_is_refused_with_a_400()
    {
        host.Return(false, CompanyFakes.Company(Acme, "Acme"));

        using var unknown = await SendAsync(HttpMethod.Post, Api.Clusters, Input("unknown-company", Beta));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Contains("does not exist", (await unknown.ReadErrorAsync()).Message);

        using var empty = await SendAsync(HttpMethod.Post, Api.Clusters, Input("empty-company", Guid.Empty));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        using var list = await SendAsync(HttpMethod.Get, Api.Clusters);
        Assert.DoesNotContain(await list.ReadAsync<List<ClusterSummary>>(), cluster => cluster.Name is "unknown-company" or "empty-company");
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task A_company_created_a_moment_ago_can_be_linked_because_a_miss_reads_VSPC_again()
    {
        // The directory on its own, with a clock the test moves: no wall-clock wait.
        var vspc = Substitute.For<IVspcCompanies>();
        vspc.ListAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new VspcPage<Company>([CompanyFakes.Company(Acme, "Acme")], false));
        var clock = new ManualTime(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));
        var directory = new CompanyDirectory(vspc, clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<CompanyDirectory>.Instance);
        Assert.Null((await directory.ListAsync(CancellationToken.None))!.Find(Beta));

        // VSPC now knows Beta. Within 10 seconds of the last read, a miss does not read VSPC again.
        vspc.ListAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new VspcPage<Company>([CompanyFakes.Company(Acme, "Acme"), CompanyFakes.Company(Beta, "Beta")], false));
        clock.Now += TimeSpan.FromSeconds(5);
        Assert.Null((await directory.ListContainingAsync(Beta, CancellationToken.None))!.Find(Beta));
        await vspc.Received(1).ListAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());

        // After 10 seconds, the miss reads VSPC again and finds it, while the plain list is still the kept one.
        clock.Now += TimeSpan.FromSeconds(6);
        Assert.Equal("Beta", (await directory.ListContainingAsync(Beta, CancellationToken.None))!.Find(Beta)?.Name);
        await vspc.Received(2).ListAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_VSPC_that_does_not_answer_refuses_a_new_link_with_a_502_but_not_a_cluster_without_company()
    {
        host.Fail();

        using var linked = await SendAsync(HttpMethod.Post, Api.Clusters, Input("no-answer", Acme));
        Assert.Equal(HttpStatusCode.BadGateway, linked.StatusCode);

        var plain = await host.CreateAsync(Input("no-answer-plain", null));
        Assert.Null(plain.CompanyUid);
    }

    [Fact]
    public async Task A_company_that_disappeared_is_kept_and_shown_as_unknown_and_other_fields_stay_editable()
    {
        host.Return(false, CompanyFakes.Company(Gone, "Gone Inc"));
        var created = await host.CreateAsync(Input("orphan", Gone));

        host.Return(false, CompanyFakes.Company(Acme, "Acme"));
        using var list = await SendAsync(HttpMethod.Get, Api.Clusters);
        var row = (await list.ReadAsync<List<ClusterSummary>>()).Single(cluster => cluster.Id == created.Id);
        Assert.Equal((Gone, null, true), (row.CompanyUid, row.CompanyName, row.CompanyUnknown));

        using var update = await SendAsync(HttpMethod.Put, $"{Api.Clusters}/{created.Id}", Input("orphan", Gone) with { Token = null, Name = "orphan-renamed" });
        var saved = await update.ReadAsync<ClusterSummary>();
        Assert.Equal(("orphan-renamed", Gone, true), (saved.Name, saved.CompanyUid, saved.CompanyUnknown));

        // A list that VSPC cut cannot say that the company is gone.
        host.Return(true, CompanyFakes.Company(Acme, "Acme"));
        using var cut = await SendAsync(HttpMethod.Get, Api.Clusters);
        var cutRow = (await cut.ReadAsync<List<ClusterSummary>>()).Single(cluster => cluster.Id == created.Id);
        Assert.False(cutRow.CompanyUnknown);
        Assert.Null(cutRow.CompanyName);
    }

    [Fact]
    public async Task Changing_the_company_resolves_the_raised_alarms_and_audits_the_change_under_the_new_company()
    {
        host.Return(false, CompanyFakes.Company(Acme, "Acme"), CompanyFakes.Company(Beta, "Beta"));
        var created = await host.CreateAsync(Input("moving", Acme));
        host.Alarms.ClearReceivedCalls();
        host.Audit.ClearReceivedCalls();

        using var response = await SendAsync(HttpMethod.Put, $"{Api.Clusters}/{created.Id}", Input("moving", Beta) with { Token = null });
        Assert.Equal(Beta, (await response.ReadAsync<ClusterSummary>()).CompanyUid);

        await host.Alarms.Received(1).ResolveAsync(
            ClusterAlarmTemplates.ActivationId(created.Id), Arg.Is<string>(text => text.Contains("another company")), Arg.Any<CancellationToken>());
        await host.Audit.Received(1).RecordAsync(
            Arg.Is<VspcAuditEvent>(e => e.Code == "cluster.updated" && e.OrganizationUid == Beta && e.Message.Contains("moving")
                && e.Metadata!.Values.Contains(Acme.ToString()) && e.Metadata!.Values.Contains(Beta.ToString())),
            Arg.Any<CancellationToken>());

        // Saved again with the same company: no resolution.
        host.Alarms.ClearReceivedCalls();
        using (await SendAsync(HttpMethod.Put, $"{Api.Clusters}/{created.Id}", Input("moving", Beta) with { Token = null }))
        {
        }

        Assert.Empty(host.Alarms.ReceivedCalls());

        // Unlinked: the event goes to the company it left, once.
        host.Audit.ClearReceivedCalls();
        using (await SendAsync(HttpMethod.Put, $"{Api.Clusters}/{created.Id}", Input("moving", null) with { Token = null }))
        {
        }

        await host.Audit.Received(1).RecordAsync(Arg.Is<VspcAuditEvent>(e => e.Code == "cluster.updated" && e.OrganizationUid == Beta), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_company_changed_while_the_cluster_is_read_never_gets_an_alarm_for_the_old_company(bool throughRefresh)
    {
        var now = DateTimeOffset.UtcNow;
        host.Return(false, CompanyFakes.Company(Acme, "Acme"), CompanyFakes.Company(Beta, "Beta"));
        var gate = new TaskCompletionSource();
        await using var kubernetes = await FakeKubernetes.StartAsync(TestPki.Shared.Server, async context =>
        {
            await gate.Task;
            await KastenSamples.Cluster(now)(context);
        });
        var added = await host.CreateAsync(new ClusterInput($"race-{throughRefresh}", kubernetes.Endpoint(), null, KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem, Acme));
        var activationId = ClusterAlarmTemplates.ActivationId(added.Id);

        // The read starts with Acme and blocks inside the cluster.
        using var scope = host.Services.CreateScope();
        var read = throughRefresh
            ? Task.Run(async () => { using var response = await host.SendAsync(HttpMethod.Post, $"{Api.Clusters}/{added.Id}/refresh", PluginTestUsers.ProviderAdmin); })
            : Task.Run(() => scope.ServiceProvider.GetRequiredService<ClusterStatusJob>().RunAsync(CancellationToken.None));
        for (var i = 0; i < 100 && kubernetes.Requests.IsEmpty; i++)
        {
            await Task.Delay(50);
        }

        Assert.False(kubernetes.Requests.IsEmpty);

        // An administrator links the cluster to Beta while the read is in flight, then the read completes.
        host.Alarms.ClearReceivedCalls();
        using (await SendAsync(HttpMethod.Put, $"{Api.Clusters}/{added.Id}", Input($"race-{throughRefresh}", Beta) with { Endpoint = kubernetes.Endpoint(), Token = null, CaCertificatePem = TestPki.Shared.CaPem }))
        {
        }

        gate.SetResult();
        await read;

        await host.Alarms.DidNotReceive().ActivateAsync(
            activationId, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Acme.ToString(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>());
        await host.Alarms.Received().ActivateAsync(
            activationId, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Beta.ToString(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_cluster_whose_address_changed_or_that_was_removed_during_the_read_is_dropped()
    {
        var now = DateTimeOffset.UtcNow;
        host.Return(false, CompanyFakes.Company(Acme, "Acme"));
        var gate = new TaskCompletionSource();
        await using var kubernetes = await FakeKubernetes.StartAsync(TestPki.Shared.Server, async context =>
        {
            await gate.Task;
            await KastenSamples.Cluster(now)(context);
        });
        var added = await host.CreateAsync(new ClusterInput("race-removed", kubernetes.Endpoint(), null, KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem, Acme));
        var cache = host.Services.GetRequiredService<ClusterStatusCache>();
        using var scope = host.Services.CreateScope();
        var read = Task.Run(() => scope.ServiceProvider.GetRequiredService<ClusterStatusJob>().RunAsync(CancellationToken.None));
        for (var i = 0; i < 100 && kubernetes.Requests.IsEmpty; i++)
        {
            await Task.Delay(50);
        }

        using (await SendAsync(HttpMethod.Delete, $"{Api.Clusters}/{added.Id}"))
        {
        }

        host.Alarms.ClearReceivedCalls();
        gate.SetResult();
        await read;

        Assert.Null(cache.Get(added.Id));
        await host.Alarms.DidNotReceive().ActivateAsync(
            ClusterAlarmTemplates.ActivationId(added.Id), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_cluster_alarm_and_the_policy_alarms_go_to_the_company_and_fall_back_to_none_when_VSPC_refuses()
    {
        var now = DateTimeOffset.UtcNow;
        host.Return(false, CompanyFakes.Company(Acme, "Acme"));
        await using var kubernetes = await FakeKubernetes.StartAsync(TestPki.Shared.Server, context =>
            context.Request.Path == KastenSamples.RunActionsPath
                ? KastenSamples.WriteListAsync(context, [KastenSamples.Action("run-bad", "kasten-io", "Failed", now.AddHours(-2), policy: "daily-apps", app: null, error: "snapshot failed")])
                : KastenSamples.Cluster(now)(context));
        var added = await host.CreateAsync(new ClusterInput("company-alarm", kubernetes.Endpoint(), null, KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem, Acme));
        using (await SendAsync(HttpMethod.Put, SettingsApi.Settings, new KastenSettingsInput(null, null, true, null)))
        {
        }

        host.Alarms.ClearReceivedCalls();
        await host.RefreshAsync(added.Id);

        await host.Alarms.Received().ActivateAsync(
            ClusterAlarmTemplates.ActivationId(added.Id), ClusterAlarmTemplates.ClusterHealthTemplateId, Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Acme.ToString(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>());
        await host.Alarms.Received().ActivateAsync(
            Arg.Is<string>(id => id.StartsWith(ClusterAlarmTemplates.PolicyFailedTemplateId)), ClusterAlarmTemplates.PolicyFailedTemplateId, Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Acme.ToString(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>());
        await host.Alarms.DidNotReceive().ActivateAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), null, Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>());

        // VSPC refuses the company: the alarm is raised again without an organization.
        host.Alarms.ClearReceivedCalls();
        host.Alarms
            .ActivateAsync(ClusterAlarmTemplates.ActivationId(added.Id), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Acme.ToString(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("unknown organization"));
        await host.RefreshAsync(added.Id);

        await host.Alarms.Received(1).ActivateAsync(
            ClusterAlarmTemplates.ActivationId(added.Id), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<PluginAlarmSeverity>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), null, Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>());
        Assert.True(host.Services.GetRequiredService<ClusterStatusCache>().IsAlarmed(added.Id));
    }
}
