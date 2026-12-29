using Veeam.AC.REST.Client.Models;
using Veeam.VSPC.Plugin.SDK.Billing;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Scheduling;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Settings;
using Veeam.VSPC.Plugin.SDK.Vspc;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// What the plugin sells: the application namespaces of the linked clusters that have a recent restore point. One
/// charge, registered only while billing is on. The provider sets its price in a VSPC subscription plan.
/// </summary>
public static class KastenCharges
{
    /// <summary>Never change it: the usage history and the plan prices refer to it.</summary>
    public static readonly Guid ProtectedNamespacesUid = new("694fda6f-efa2-4289-966f-3ffccced5548");

    /// <summary>The invoice shows this name next to the quantity. It is also the name of every usage value.</summary>
    public const string ProtectedNamespacesName = "Kasten protected namespaces";

    /// <summary>Never change it. The category groups the plugin's charges in VSPC.</summary>
    public const string CategoryId = "81de7bf5-d5f3-4375-99a5-448b9a5db2b9";

    public const string CategoryName = "Kasten K10 (community plugin)";

    /// <summary>A count of things, so the measure category is Units and the unit of every value is Units.</summary>
    public const VspcMeasureUnit Unit = VspcMeasureUnit.Units;

    /// <summary>
    /// Average: the plugin reports the number of protected namespaces as it stands on each day (a current value, like
    /// 42 GB stored), so VSPC bills the mean over the invoice period. Sum would add the daily counts up (30 namespaces
    /// for 30 days would bill 900). How Average treats a day without a report (left out or counted as 0) is not in the
    /// SDK docs (they only say that Sum does not bill it): assumed left out, not verified on a VSPC server.
    /// </summary>
    public static IReadOnlyList<VspcCharge> All { get; } =
    [
        new VspcCharge(
            Uid: ProtectedNamespacesUid,
            DisplayName: ProtectedNamespacesName,
            CategoryId: CategoryId,
            CategoryDisplayName: CategoryName,
            MeasureCategory: VspcMeasureCategory.Units,
            Aggregation: VspcAggregation.Average),
    ];
}

/// <summary>The protected namespaces measured for one company on one pass, all its clusters added up.</summary>
public sealed record MeasuredNamespaces(Guid CompanyUid, int Namespaces);

/// <param name="Usages">One value per company, on its default location, for the UTC day of the pass.</param>
/// <param name="CompaniesWithoutLocation">Measured companies that have no default location in the list: nothing is reported for them.</param>
public sealed record UsageComposition(IReadOnlyList<VspcUsage> Usages, IReadOnlyList<Guid> CompaniesWithoutLocation);

/// <summary>The billing decisions as pure functions, so that the tests can check them without VSPC.</summary>
public static class KastenUsage
{
    /// <summary>A cluster read older than this is not a basis for billing: the status job reads every 5 minutes.</summary>
    public static readonly TimeSpan MaxReadAge = TimeSpan.FromHours(1);

    /// <summary>
    /// The application namespaces with a restore point that is not stale (<c>Kasten:RestorePointMaxAgeHours</c>), or null
    /// when the read is not a basis for billing: no read yet, an old read, no restore point section, an error in it, or a
    /// list that was cut. Counts come from the section's totals, so a list capped for the browser does not change them.
    /// </summary>
    public static int? FreshNamespaces(ClusterStatus? status, DateTimeOffset now) =>
        status?.RestorePoints is { Error: null, Truncated: false } section && now - status.CheckedAt <= MaxReadAge
            ? Math.Max(0, section.NamespaceCount - section.StaleCount)
            : null;

    /// <summary>
    /// One value per measured company, on the default location of that company, for the UTC calendar day of
    /// <paramref name="now"/>. A company with no default location in <paramref name="locations"/> gets none, and the
    /// others are not held back.
    /// </summary>
    public static UsageComposition Compose(
        IReadOnlyCollection<MeasuredNamespaces> measured, IReadOnlyCollection<OrganizationLocation> locations, DateTimeOffset now)
    {
        var date = DateOnly.FromDateTime(now.UtcDateTime);
        var defaultLocation = locations
            .Where(location => location.Type == OrganizationLocationType.Default)
            .GroupBy(location => location.OrganizationUid)
            .ToDictionary(group => group.Key, group => group.First().InstanceUid);

        var usages = new List<VspcUsage>();
        var missing = new List<Guid>();
        foreach (var company in measured.GroupBy(item => item.CompanyUid))
        {
            if (!defaultLocation.TryGetValue(company.Key, out var locationUid))
            {
                missing.Add(company.Key);
                continue;
            }

            usages.Add(new VspcUsage(
                ChargeUid: KastenCharges.ProtectedNamespacesUid,
                DisplayName: KastenCharges.ProtectedNamespacesName,
                LocationUid: locationUid,
                Date: date,
                Quantity: company.Sum(item => item.Namespaces),
                Unit: KastenCharges.Unit));
        }

        return new UsageComposition(usages, missing);
    }
}

/// <summary>
/// Billing, off until a Portal Administrator turns it on. It registers the charge and reports, once a day, how many
/// application namespaces of the clusters linked to a company have a recent restore point. Nothing is reported for a
/// cluster without a company.
/// </summary>
public sealed class KastenBilling(
    IVspcBilling billing,
    IVspcCompanies companies,
    IPluginSettings<KastenSettings> settings,
    IPluginConnectionStore<KastenCluster> store,
    ClusterStatusCache cache,
    TimeProvider time,
    ILogger<KastenBilling> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _registered;

    public bool Enabled => settings.Get(PluginOwners.Provider).BillingEnabled;

    /// <summary>
    /// Registers the charge when billing is on and it was not registered since the service started. RegisterChargesAsync
    /// replaces the plugin's whole set: the set is exactly this one charge. Turning billing off does not unregister it
    /// (removing the charge would orphan its usage history and the prices in the subscription plans); it only stops the
    /// reports. A failure is logged and the next call, the next job run or the next start tries again.
    /// </summary>
    /// <returns>True when billing is on and the charge is registered.</returns>
    public async Task<bool> EnsureChargesAsync(CancellationToken ct)
    {
        if (!Enabled)
        {
            return false;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_registered)
            {
                return true;
            }

            await billing.RegisterChargesAsync(KastenCharges.All, ct);
            _registered = true;
            logger.LogInformation("Registered the Kasten billing charge");
            return true;
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not register the Kasten billing charge; the next start, save of the setting or daily run tries again");
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Reports the day's value for every company that has a linked cluster, from the last read of each cluster. A company
    /// is left out when any of its linked clusters has no complete recent read (a partial sum would be a wrong amount on
    /// the invoice), and when it has no default location.
    /// </summary>
    /// <returns>The number of values handed to VSPC.</returns>
    public async Task<int> ReportUsageAsync(CancellationToken ct)
    {
        if (!Enabled)
        {
            logger.LogDebug("Kasten billing is off: no usage reported");
            return 0;
        }

        if (!await EnsureChargesAsync(ct))
        {
            logger.LogWarning("The Kasten billing charge is not registered, so no usage is reported this time: VSPC does not bill usage of a charge nobody registered");
            return 0;
        }

        var now = time.GetUtcNow();
        var linked = (await store.ListAsync(PluginOwners.Provider, ct)).Where(cluster => cluster.CompanyUid is not null).ToList();
        var measured = new List<MeasuredNamespaces>();
        foreach (var company in linked.GroupBy(cluster => cluster.CompanyUid!.Value))
        {
            var counts = company.Select(cluster => (Cluster: cluster, Count: KastenUsage.FreshNamespaces(cache.Get(cluster.Id), now))).ToList();
            if (counts.Any(item => item.Count is null))
            {
                logger.LogWarning(
                    "No Kasten usage reported for the company {CompanyUid}: no complete recent read of the cluster(s) {Clusters}",
                    company.Key, string.Join(", ", counts.Where(item => item.Count is null).Select(item => item.Cluster.Name)));
                continue;
            }

            measured.Add(new MeasuredNamespaces(company.Key, counts.Sum(item => item.Count!.Value)));
        }

        if (measured.Count == 0)
        {
            return 0;
        }

        var locations = await companies.ListLocationsAsync(ct: ct);
        if (locations.Truncated)
        {
            logger.LogWarning("VSPC returned a truncated location list ({Count} items): a company whose location was not read gets no usage this time", locations.Items.Count);
        }

        var composition = KastenUsage.Compose(measured, locations.Items, now);
        foreach (var company in composition.CompaniesWithoutLocation)
        {
            logger.LogWarning("No Kasten usage reported for the company {CompanyUid}: its default location was not found in VSPC", company);
        }

        if (composition.Usages.Count > 0)
        {
            await billing.SaveUsageAsync(composition.Usages, ct);
            logger.LogInformation("Reported the Kasten protected namespaces of {Count} companies for {Date}", composition.Usages.Count, composition.Usages[0].Date);
        }

        return composition.Usages.Count;
    }
}

/// <summary>Registers the charge at start while billing is on. A failure only logs a warning (<see cref="KastenBilling.EnsureChargesAsync"/>).</summary>
public sealed class BillingChargePublisher(KastenBilling billing) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await billing.EnsureChargesAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}

/// <summary>
/// Daily at 01:30 UTC; an operator changes it under <c>VspcPlugin:Jobs:BillingUsageJob:Cron</c>. The value is the state at the
/// time of the run, for the UTC day of the run; a later run on the same day replaces it. A failure is raised, so that the job
/// state shows it, and the SDK runs a cron job again at start when its last run failed.
/// </summary>
public sealed class BillingUsageJob(KastenBilling billing) : IPluginJob
{
    public const string DefaultCron = "30 1 * * *";

    public async Task RunAsync(CancellationToken ct) => await billing.ReportUsageAsync(ct);
}
