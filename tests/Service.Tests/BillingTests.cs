using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using Veeam.AC.REST.Client.Models;
using Veeam.VSPC.Plugin.SDK.Billing;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Testing;
using Veeam.VSPC.Plugin.SDK.Vspc;
using VspcKastenPlugin.Controllers;
using VspcKastenPlugin.Kasten;
using Xunit;

namespace VspcKastenPlugin.Tests;

/// <summary>The billing decisions as pure functions: which count, and which value on which location and day.</summary>
public sealed class KastenUsageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 1, 30, 0, TimeSpan.Zero);
    private static readonly Guid Acme = new("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid Beta = new("b0000000-0000-0000-0000-00000000000b");
    private static readonly Guid AcmeLocation = new("a1000000-0000-0000-0000-00000000000a");

    private static OrganizationLocation Location(Guid uid, Guid organization) =>
        new() { InstanceUid = uid, OrganizationUid = organization, Type = OrganizationLocationType.Default };

    private static ClusterStatus Status(RestorePointSection? section, DateTimeOffset? checkedAt = null) =>
        new(Guid.NewGuid(), "c", checkedAt ?? Now, new TokenInfo(TokenState.Valid, null, false),
            new ReportSection(null, false, null), new Section<PolicyStatus>([], false, null), new Section<ProfileStatus>([], false, null), [], section);

    private static RestorePointSection Section(int namespaces, int stale, bool truncated = false, bool capped = false, ReadError? error = null) =>
        new(error is null ? [] : null, truncated, capped, namespaces, stale, error);

    [Fact]
    public void The_charge_is_one_count_billed_as_an_average_with_stable_identifiers()
    {
        var charge = Assert.Single(KastenCharges.All);

        Assert.Equal(new Guid("694fda6f-efa2-4289-966f-3ffccced5548"), charge.Uid);
        Assert.Equal("Kasten protected namespaces", charge.DisplayName);
        Assert.Equal("81de7bf5-d5f3-4375-99a5-448b9a5db2b9", charge.CategoryId);
        Assert.Equal("Kasten K10 (community plugin)", charge.CategoryDisplayName);
        Assert.Equal((VspcMeasureCategory.Units, VspcAggregation.Average, VspcMeasureUnit.Units), (charge.MeasureCategory, charge.Aggregation, KastenCharges.Unit));
    }

    [Fact]
    public void The_count_is_the_namespaces_with_a_restore_point_that_is_not_stale_whatever_the_cap_of_the_list()
    {
        Assert.Equal(7, KastenUsage.FreshNamespaces(Status(Section(10, 3, capped: true)), Now));
        Assert.Equal(0, KastenUsage.FreshNamespaces(Status(Section(2, 2)), Now));
        Assert.Equal(0, KastenUsage.FreshNamespaces(Status(Section(0, 0)), Now));
    }

    public static TheoryData<string> Incomplete => new() { "never read", "no section", "error", "truncated", "old read" };

    [Theory]
    [MemberData(nameof(Incomplete))]
    public void An_incomplete_read_is_no_basis_for_billing(string case_)
    {
        ClusterStatus? status = case_ switch
        {
            "never read" => null,
            "no section" => Status(null),
            "error" => Status(Section(0, 0, error: new ReadError(ReadErrorKind.Forbidden, 403))),
            "truncated" => Status(Section(5, 0, truncated: true)),
            _ => Status(Section(5, 0), Now - KastenUsage.MaxReadAge - TimeSpan.FromMinutes(1)),
        };

        Assert.Null(KastenUsage.FreshNamespaces(status, Now));
    }

    [Fact]
    public void One_value_per_company_on_its_default_location_for_the_UTC_day_and_a_missing_location_holds_nobody_back()
    {
        var west = new DateTimeOffset(2026, 12, 28, 20, 30, 0, TimeSpan.FromHours(-5)); // 01:30 on the 29th in UTC
        var other = new OrganizationLocation { InstanceUid = Guid.NewGuid(), OrganizationUid = Acme };

        var composition = KastenUsage.Compose(
            [new MeasuredNamespaces(Acme, 3), new MeasuredNamespaces(Acme, 4), new MeasuredNamespaces(Beta, 9)],
            [other, Location(AcmeLocation, Acme)],
            west);

        var usage = Assert.Single(composition.Usages);
        Assert.Equal((KastenCharges.ProtectedNamespacesUid, KastenCharges.ProtectedNamespacesName, AcmeLocation, new DateOnly(2026, 12, 29), 7d, VspcMeasureUnit.Units),
            (usage.ChargeUid, usage.DisplayName, usage.LocationUid, usage.Date, usage.Quantity, usage.Unit));
        Assert.Equal([Beta], composition.CompaniesWithoutLocation);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class BillingTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>, IAsyncLifetime
{
    private static readonly Guid Acme = new("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid Beta = new("b0000000-0000-0000-0000-00000000000b");
    private static readonly Guid Gamma = new("c0000000-0000-0000-0000-00000000000c");
    private static readonly Guid AcmeLocation = new("a1000000-0000-0000-0000-00000000000a");
    private static readonly Guid BetaLocation = new("b1000000-0000-0000-0000-00000000000b");
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 1, 30, 0, TimeSpan.Zero);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private IPluginConnectionStore<KastenCluster> Store => host.Services.GetRequiredService<IPluginConnectionStore<KastenCluster>>();

    private ClusterStatusCache Cache => host.Services.GetRequiredService<ClusterStatusCache>();

    /// <summary>A new instance, so that its "registered" state starts empty; it reads the real settings, store and cache.</summary>
    private KastenBilling NewBilling() => ActivatorUtilities.CreateInstance<KastenBilling>(host.Services, (TimeProvider)new FixedTime(Now));

    public async Task InitializeAsync()
    {
        foreach (var cluster in await Store.ListAsync(PluginOwners.Provider, CancellationToken.None))
        {
            await Store.DeleteAsync(PluginOwners.Provider, cluster.Id, CancellationToken.None);
            Cache.Remove(cluster.Id);
        }

        await SetBillingAsync(true);
        host.Billing.ClearReceivedCalls();
        host.Companies.ClearReceivedCalls();
        host.Billing.RegisterChargesAsync(Arg.Any<IReadOnlyCollection<VspcCharge>>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        host.Companies.ListLocationsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new VspcPage<OrganizationLocation>(
            [
                new OrganizationLocation { InstanceUid = AcmeLocation, OrganizationUid = Acme, Type = OrganizationLocationType.Default },
                new OrganizationLocation { InstanceUid = BetaLocation, OrganizationUid = Beta, Type = OrganizationLocationType.Default },
            ],
            false));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task SetBillingAsync(bool enabled)
    {
        using var response = await host.SendAsync(HttpMethod.Put, SettingsApi.Settings, PluginTestUsers.ProviderAdmin, new KastenSettingsInput(null, null, null, enabled));
        Assert.True(response.IsSuccessStatusCode);
        host.Billing.ClearReceivedCalls();
    }

    private async Task<Guid> AddAsync(string name, Guid? company, RestorePointSection? section, DateTimeOffset? checkedAt = null, bool read = true)
    {
        var cluster = new KastenCluster { Id = Guid.NewGuid(), Name = name, Endpoint = $"https://api.{name}.example:6443", Token = "token", CompanyUid = company };
        await Store.SaveAsync(PluginOwners.Provider, cluster, CancellationToken.None);
        if (read)
        {
            Cache.Set(new ClusterStatus(cluster.Id, name, checkedAt ?? Now.AddMinutes(-3), new TokenInfo(TokenState.Valid, null, false),
                new ReportSection(null, false, null), new Section<PolicyStatus>([], false, null), new Section<ProfileStatus>([], false, null), [], section));
        }

        return cluster.Id;
    }

    private static RestorePointSection Section(int namespaces, int stale) => new([], false, false, namespaces, stale, null);

    private static bool IsUsage(VspcUsage usage, Guid location, double quantity) =>
        usage.ChargeUid == KastenCharges.ProtectedNamespacesUid && usage.LocationUid == location && usage.Quantity == quantity
        && usage.Date == new DateOnly(2026, 12, 29) && usage.Unit == VspcMeasureUnit.Units && usage.DisplayName == KastenCharges.ProtectedNamespacesName;

    private async Task<IReadOnlyCollection<VspcUsage>> ReportedAsync()
    {
        var saved = host.Billing.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(IVspcBilling.SaveUsageAsync)).ToList();
        Assert.Single(saved);
        await Task.CompletedTask;
        return (IReadOnlyCollection<VspcUsage>)saved[0].GetArguments()[0]!;
    }

    [Fact]
    public async Task Disabled_registers_nothing_and_reports_nothing()
    {
        await SetBillingAsync(false);
        await AddAsync("off", Acme, Section(4, 0));
        var billing = NewBilling();

        Assert.False(await billing.EnsureChargesAsync(CancellationToken.None));
        Assert.Equal(0, await billing.ReportUsageAsync(CancellationToken.None));

        Assert.Empty(host.Billing.ReceivedCalls());
        Assert.Empty(host.Companies.ReceivedCalls());
    }

    [Fact]
    public async Task Enabled_registers_the_one_charge_once_with_the_stable_uid()
    {
        var billing = NewBilling();

        Assert.True(await billing.EnsureChargesAsync(CancellationToken.None));
        Assert.True(await billing.EnsureChargesAsync(CancellationToken.None));

        await host.Billing.Received(1).RegisterChargesAsync(
            Arg.Is<IReadOnlyCollection<VspcCharge>>(charges => charges.Count == 1 && charges.Single().Uid == new Guid("694fda6f-efa2-4289-966f-3ffccced5548")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_publisher_registers_at_start_only_while_billing_is_on()
    {
        var publisher = new BillingChargePublisher(NewBilling());
        await publisher.StartAsync(CancellationToken.None);
        await publisher.ExecuteTask!;
        await host.Billing.Received(1).RegisterChargesAsync(Arg.Any<IReadOnlyCollection<VspcCharge>>(), Arg.Any<CancellationToken>());

        await SetBillingAsync(false);
        var off = new BillingChargePublisher(NewBilling());
        await off.StartAsync(CancellationToken.None);
        await off.ExecuteTask!;
        Assert.Empty(host.Billing.ReceivedCalls());
    }

    [Fact]
    public async Task A_failed_registration_is_retried_and_no_usage_is_reported_meanwhile()
    {
        host.Billing.RegisterChargesAsync(Arg.Any<IReadOnlyCollection<VspcCharge>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("VSPC did not answer")), Task.CompletedTask);
        await AddAsync("retry", Acme, Section(4, 0));
        var billing = NewBilling();

        Assert.Equal(0, await billing.ReportUsageAsync(CancellationToken.None));
        Assert.DoesNotContain(host.Billing.ReceivedCalls(), call => call.GetMethodInfo().Name == nameof(IVspcBilling.SaveUsageAsync));

        Assert.Equal(1, await billing.ReportUsageAsync(CancellationToken.None));
        await host.Billing.Received(1).SaveUsageAsync(Arg.Any<IReadOnlyCollection<VspcUsage>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Usage_is_one_value_per_company_on_its_default_location_and_clusters_of_a_company_add_up()
    {
        await AddAsync("acme-1", Acme, Section(5, 2));
        await AddAsync("beta-1", Beta, Section(4, 0));
        await AddAsync("beta-2", Beta, Section(3, 1));

        Assert.Equal(2, await NewBilling().ReportUsageAsync(CancellationToken.None));

        var usages = await ReportedAsync();
        Assert.Equal(2, usages.Count);
        Assert.Contains(usages, usage => IsUsage(usage, AcmeLocation, 3));
        Assert.Contains(usages, usage => IsUsage(usage, BetaLocation, 6));
    }

    [Fact]
    public async Task A_company_with_no_fresh_namespace_is_reported_as_zero()
    {
        await AddAsync("acme-stale", Acme, Section(2, 2));

        await NewBilling().ReportUsageAsync(CancellationToken.None);

        Assert.Contains(await ReportedAsync(), usage => IsUsage(usage, AcmeLocation, 0));
    }

    [Fact]
    public async Task A_cluster_without_a_company_is_never_reported()
    {
        await AddAsync("lonely", null, Section(9, 0));
        await AddAsync("acme-1", Acme, Section(1, 0));

        await NewBilling().ReportUsageAsync(CancellationToken.None);

        var usage = Assert.Single(await ReportedAsync());
        Assert.True(IsUsage(usage, AcmeLocation, 1));
    }

    [Fact]
    public async Task Without_any_linked_cluster_nothing_is_asked_of_VSPC_and_nothing_is_saved()
    {
        await AddAsync("lonely", null, Section(9, 0));

        Assert.Equal(0, await NewBilling().ReportUsageAsync(CancellationToken.None));

        Assert.Empty(host.Companies.ReceivedCalls());
        Assert.DoesNotContain(host.Billing.ReceivedCalls(), call => call.GetMethodInfo().Name == nameof(IVspcBilling.SaveUsageAsync));
    }

    [Fact]
    public async Task Incomplete_data_is_skipped_and_a_company_with_an_incomplete_cluster_is_left_out_whole()
    {
        // Beta: one good cluster and one that was never read, so its sum would be partial.
        await AddAsync("beta-good", Beta, Section(8, 0));
        await AddAsync("beta-unread", Beta, null, read: false);
        // Acme: one cluster whose restore point read failed.
        await AddAsync("acme-failed", Acme, new RestorePointSection(null, false, false, 0, 0, new ReadError(ReadErrorKind.Forbidden, 403)));
        // Gamma: complete.
        var gammaLocation = Guid.NewGuid();
        host.Companies.ListLocationsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new VspcPage<OrganizationLocation>(
            [new OrganizationLocation { InstanceUid = gammaLocation, OrganizationUid = Gamma, Type = OrganizationLocationType.Default }], false));
        await AddAsync("gamma-ok", Gamma, Section(2, 0));

        Assert.Equal(1, await NewBilling().ReportUsageAsync(CancellationToken.None));

        Assert.True(IsUsage(Assert.Single(await ReportedAsync()), gammaLocation, 2));
    }

    [Fact]
    public async Task A_company_whose_default_location_is_not_found_is_skipped_and_the_others_are_reported()
    {
        await AddAsync("gamma-1", Gamma, Section(5, 0));
        await AddAsync("acme-1", Acme, Section(2, 0));

        Assert.Equal(1, await NewBilling().ReportUsageAsync(CancellationToken.None));

        Assert.True(IsUsage(Assert.Single(await ReportedAsync()), AcmeLocation, 2));
    }

    [Fact]
    public async Task The_daily_job_reports_through_the_same_path_and_runs_at_01_30_UTC_by_default()
    {
        await AddAsync("acme-1", Acme, Section(2, 0), checkedAt: DateTimeOffset.UtcNow);
        Assert.Equal("30 1 * * *", BillingUsageJob.DefaultCron);

        // The singleton the job uses has its own clock, so only the call is checked here, not the day.
        await new BillingUsageJob(host.Services.GetRequiredService<KastenBilling>()).RunAsync(CancellationToken.None);

        await host.Billing.Received(1).SaveUsageAsync(
            Arg.Is<IReadOnlyCollection<VspcUsage>>(usages => usages.Count == 1 && usages.Single().LocationUid == AcmeLocation),
            Arg.Any<CancellationToken>());
    }
}
