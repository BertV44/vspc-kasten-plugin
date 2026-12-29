using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.Audit;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Scoping;
using VspcKastenPlugin.Kasten;
using VspcKastenPlugin.Localized;

namespace VspcKastenPlugin.Controllers;

/// <param name="Token">Required to add a cluster. Left empty on a change, the saved token is kept, but only
/// while the address and the CA stay the same.</param>
/// <param name="CaCertificatePem">The CA of the API server certificate, in PEM. Empty: the trust store of the
/// VSPC server decides.</param>
/// <param name="CompanyUid">The VSPC company to link the cluster to; null for no company. A company that VSPC does not
/// return is refused, except the one the cluster is already linked to.</param>
public sealed record ClusterInput(string? Name, string? Endpoint, string? KastenNamespace, string? Token, string? CaCertificatePem, Guid? CompanyUid = null);

/// <summary>The body of the connection test: the fields of the dialog, and the saved cluster being edited, if any.</summary>
/// <param name="Id">The saved cluster being edited. With an empty <c>Token</c>, its saved token is used, but only
/// while the address and the CA stay the same.</param>
public sealed record ClusterTestInput(string? Name, string? Endpoint, string? KastenNamespace, string? Token, string? CaCertificatePem, Guid? Id = null)
{
    public ClusterInput ToInput() => new(Name, Endpoint, KastenNamespace, Token, CaCertificatePem);
}

/// <summary>
/// The clusters the plugin reads. Reading is for the Portal Administrator and the Portal Operator;
/// adding, changing and removing a cluster is for the Portal Administrator. Nothing here writes to a
/// cluster.
/// </summary>
[ApiController]
[Route("api/v1/kasten/clusters")]
public sealed class ClustersController(
    IPluginConnectionStore<KastenCluster> store,
    IPluginOwnerScopeAccessor owner,
    ClusterStatusReader reader,
    ClusterStatusCache cache,
    IClusterOverviews overviews,
    ClusterAlarms alarms,
    CompanyDirectory companies,
    ReadHistoryStore history,
    KastenClusterTester tester,
    IVspcAuditLog audit,
    IOptions<KastenOptions> options,
    TimeProvider time) : ControllerBase
{
    private const int MaxNameLength = 100;
    private const int MaxTokenLength = 16 * 1024;
    private const int MaxCaLength = 64 * 1024;

    private Guid OwnerUid => owner.Require().OwnerUid;

    [HttpGet]
    public async Task<IReadOnlyList<ClusterSummary>> List(CancellationToken cancellationToken)
    {
        var clusters = await store.ListAsync(OwnerUid, cancellationToken);
        var list = await CompaniesOfAsync(clusters, cancellationToken);
        return [.. clusters.OrderBy(cluster => cluster.Name, StringComparer.OrdinalIgnoreCase).Select(cluster => Summarize(cluster, list))];
    }

    /// <summary>Every cluster with its health from the last read. Reads no cluster.</summary>
    [HttpGet("~/api/v1/kasten/overview")]
    public Task<IReadOnlyList<ClusterOverview>> Overview(CancellationToken cancellationToken) =>
        overviews.ListAsync(OwnerUid, cancellationToken);

    /// <summary>
    /// The last read of a cluster. Reads no cluster. Until the service has read the cluster since it started, the last
    /// recorded read stands in (<see cref="ClusterDetail.FromHistory"/>, health and counts only, as in the overview).
    /// </summary>
    [HttpGet("{id:guid}/status")]
    public async Task<ActionResult<ClusterDetail>> Status(Guid id, CancellationToken cancellationToken)
    {
        var cluster = await store.GetAsync(OwnerUid, id, cancellationToken);
        if (cluster is null)
        {
            return NotFoundError();
        }

        var list = await CompaniesOfAsync([cluster], cancellationToken);
        var status = cache.Get(id);
        if (status is null && (await history.LatestAsync([id], cancellationToken)).TryGetValue(id, out var read))
        {
            return new ClusterDetail(Summarize(cluster, list), new ClusterHealth(read.Health, read.Reasons), null, true, read.ReadAt, read.K10Version);
        }

        return Detail(cluster, status, list);
    }

    /// <summary>The daily trend of a cluster from the recorded reads: <c>days</c> is 7 or 30. Reads no cluster.</summary>
    [HttpGet("{id:guid}/history")]
    public async Task<ActionResult<ClusterHistory>> History(Guid id, string? days, CancellationToken cancellationToken)
    {
        var period = days switch
        {
            null or "7" => 7,
            "30" => 30,
            _ => 0,
        };
        if (period == 0)
        {
            return ApiErrors.BadRequest(Resources.InvalidHistoryDays);
        }

        return await store.GetAsync(OwnerUid, id, cancellationToken) is null
            ? NotFoundError()
            : await history.TrendAsync(id, period, cancellationToken);
    }

    /// <summary>Reads the cluster now (within 25 seconds) and keeps the result. Changes nothing on the cluster.</summary>
    [HttpPost("{id:guid}/refresh")]
    public async Task<ActionResult<ClusterDetail>> Refresh(Guid id, CancellationToken cancellationToken)
    {
        var cluster = await store.GetAsync(OwnerUid, id, cancellationToken);
        if (cluster is null)
        {
            return NotFoundError();
        }

        // No token (restored from a configuration backup): there is nothing to read, and no alarm to raise for it.
        if (!cluster.IsComplete)
        {
            return ApiErrors.BadRequest(Resources.EnterToken);
        }

        var status = await reader.ReadAsync(cluster, cancellationToken);
        // An edit saved while the cluster was read makes the read stale (as in ClusterStatusJob): reload, and use the
        // saved cluster, so that the alarm goes to its current company.
        var current = await store.GetAsync(OwnerUid, id, cancellationToken);
        if (current is null)
        {
            return NotFoundError();
        }

        if (!cluster.IsSameReadTarget(current))
        {
            return Detail(current, null, await CompaniesOfAsync([current], cancellationToken));
        }

        cache.Set(status);
        await history.RecordAsync(current, status, cancellationToken);
        await alarms.ReportAsync(current, status, cancellationToken);
        return Detail(current, status, await CompaniesOfAsync([current], cancellationToken));
    }

    [HttpPost]
    [Authorize(Policy = PluginPolicies.PortalAdministrator)]
    public async Task<ActionResult<ClusterSummary>> Create(ClusterInput input, CancellationToken cancellationToken)
    {
        var existing = await store.ListAsync(OwnerUid, cancellationToken);
        if (existing.Count >= options.Value.MaxClusters)
        {
            return ApiErrors.BadRequest(ResourcesTemplates.ClusterLimit.Format(maximum: options.Value.MaxClusters));
        }

        if (string.IsNullOrWhiteSpace(input.Token))
        {
            return ApiErrors.BadRequest(Resources.EnterToken);
        }

        var cluster = new KastenCluster { Id = Guid.NewGuid() };
        if (Apply(cluster, input, existing) is { } problem)
        {
            return ApiErrors.BadRequest(problem);
        }

        var (list, refused) = await CheckCompanyAsync(input.CompanyUid, null, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        await store.SaveAsync(OwnerUid, cluster, cancellationToken);
        await RecordAsync("cluster.created", "Added", cluster, cancellationToken);
        return Summarize(cluster, list);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = PluginPolicies.PortalAdministrator)]
    public async Task<ActionResult<ClusterSummary>> Update(Guid id, ClusterInput input, CancellationToken cancellationToken)
    {
        var cluster = await store.GetAsync(OwnerUid, id, cancellationToken);
        if (cluster is null)
        {
            return NotFoundError();
        }

        var others = (await store.ListAsync(OwnerUid, cancellationToken)).Where(other => other.Id != id).ToList();
        var endpoint = cluster.Endpoint;
        var ca = cluster.CaCertificatePem;
        var hadToken = !string.IsNullOrWhiteSpace(cluster.Token);
        var previousCompany = cluster.CompanyUid;
        if (Apply(cluster, input, others) is { } problem)
        {
            return ApiErrors.BadRequest(problem);
        }

        // A cluster restored from a configuration backup has no token: it needs one before it can be read.
        if (string.IsNullOrWhiteSpace(input.Token) && !hadToken)
        {
            return ApiErrors.BadRequest(Resources.EnterToken);
        }

        if (string.IsNullOrWhiteSpace(input.Token) && Moved(cluster, endpoint, ca))
        {
            return ApiErrors.BadRequest(Resources.TokenAgain);
        }

        var (list, refused) = await CheckCompanyAsync(input.CompanyUid, previousCompany, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        await store.SaveAsync(OwnerUid, cluster, cancellationToken);
        cache.Remove(id);
        if (previousCompany != cluster.CompanyUid)
        {
            // The alarms raised for the old company are resolved; the next read raises them again for the new one.
            await alarms.ResolveForCompanyChangeAsync(id, cluster.Name, cancellationToken);
        }

        await RecordAsync("cluster.updated", "Changed", cluster, cancellationToken, previousCompany);
        return Summarize(cluster, list);
    }

    /// <summary>
    /// Reads the policies of the cluster of the dialog now, with the token of the dialog or, when it is left empty,
    /// the saved token of the cluster being edited. Stores nothing, audits nothing, and never returns the token.
    /// A failed test is an answer with <c>succeeded</c> false, not an error; only input that the dialog would
    /// not save is a 400.
    /// </summary>
    [HttpPost("test")]
    [Authorize(Policy = PluginPolicies.PortalAdministrator)]
    public async Task<ActionResult<ClusterTestResult>> Test(ClusterTestInput input, CancellationToken cancellationToken)
    {
        var saved = await store.ListAsync(OwnerUid, cancellationToken);
        var current = input.Id is { } id ? saved.FirstOrDefault(cluster => cluster.Id == id) : null;
        if (input.Id is not null && current is null)
        {
            return NotFoundError();
        }

        // A copy: the saved cluster is not touched, and the test has its own client and trust (KastenClusterTester).
        var candidate = new KastenCluster { Id = current?.Id ?? Guid.NewGuid() };
        var others = saved.Where(other => other.Id != current?.Id).ToList();
        if (Apply(candidate, input.ToInput(), others) is { } problem)
        {
            return ApiErrors.BadRequest(problem);
        }

        if (string.IsNullOrWhiteSpace(input.Token))
        {
            if (current is null)
            {
                return ApiErrors.BadRequest(Resources.EnterToken);
            }

            if (string.IsNullOrWhiteSpace(current.Token))
            {
                return ApiErrors.BadRequest(Resources.EnterToken);
            }

            if (Moved(candidate, current.Endpoint, current.CaCertificatePem))
            {
                return ApiErrors.BadRequest(Resources.TokenAgain);
            }

            candidate.Token = current.Token;
            candidate.TokenSavedAt = current.TokenSavedAt;
        }

        return await tester.TestAsync(candidate, cancellationToken);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = PluginPolicies.PortalAdministrator)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var cluster = await store.GetAsync(OwnerUid, id, cancellationToken);
        if (cluster is null)
        {
            return NotFoundError();
        }

        await store.DeleteAsync(OwnerUid, id, cancellationToken);
        cache.Remove(id);
        await history.DeleteClusterAsync(id, cancellationToken);
        await alarms.ResolveRemovedAsync(id, cluster.Name, cancellationToken);
        await RecordAsync("cluster.deleted", "Removed", cluster, cancellationToken);
        return NoContent();
    }

    /// <summary>True when the address or the CA of the cluster is not the given one: the saved token no longer applies.</summary>
    private static bool Moved(KastenCluster cluster, string? endpoint, string? ca) =>
        cluster.Endpoint != endpoint || cluster.CaCertificatePem != ca;

    private static ObjectResult NotFoundError() => ApiErrors.NotFound(Resources.ClusterNotFound);

    private ClusterHealth HealthOf(ClusterStatus? status, TokenInfo token, DateTimeOffset now) =>
        status is null
            ? new ClusterHealth(HealthState.Unknown, [])
            : ClusterHealthRules.Evaluate(status, token, options.Value, now);

    private ClusterDetail Detail(KastenCluster cluster, ClusterStatus? status, CompanyList? list)
    {
        var summary = Summarize(cluster, list);
        return new ClusterDetail(summary, HealthOf(status, summary.Token, time.GetUtcNow()), status);
    }

    private ClusterSummary Summarize(KastenCluster cluster, CompanyList? list)
    {
        var (companyName, companyUnknown) = CompanyDirectory.Describe(cluster.CompanyUid, list);
        return new(
            cluster.Id,
            cluster.Name ?? string.Empty,
            cluster.Endpoint ?? string.Empty,
            cluster.KastenNamespace,
            !string.IsNullOrWhiteSpace(cluster.CaCertificatePem),
            cluster.CaCertificatePem,
            TokenExpiry.Describe(cluster, options.Value, time.GetUtcNow()),
            cluster.CompanyUid,
            companyName,
            companyUnknown);
    }

    /// <summary>The company list, read only when a cluster is linked to a company. Null when none is, or VSPC did not answer.</summary>
    private Task<CompanyList?> CompaniesOfAsync(IEnumerable<KastenCluster> clusters, CancellationToken cancellationToken) =>
        clusters.Any(cluster => cluster.CompanyUid is not null) ? companies.ListAsync(cancellationToken) : Task.FromResult<CompanyList?>(null);

    /// <summary>
    /// Checks the company of the body: VSPC must return it, and the caller must be allowed to see it. The company a
    /// cluster is already linked to passes even when VSPC no longer returns it, so that the other fields can still be edited.
    /// </summary>
    private async Task<(CompanyList? List, ObjectResult? Refused)> CheckCompanyAsync(Guid? uid, Guid? current, CancellationToken cancellationToken)
    {
        if (uid is null)
        {
            return (null, null);
        }

        if (uid == Guid.Empty)
        {
            return (null, ApiErrors.BadRequest(Resources.CompanyUnknown));
        }

        var list = await companies.ListContainingAsync(uid.Value, cancellationToken);
        if (uid == current)
        {
            return (list, null);
        }

        if (list is null)
        {
            return (null, ApiErrors.BadGateway(Resources.CompaniesUnavailable));
        }

        return list.Find(uid.Value) is not null && owner.Require().CanSee(uid.Value)
            ? (list, null)
            : (list, ApiErrors.BadRequest(Resources.CompanyUnknown));
    }

    /// <summary>Copies the input onto the cluster; returns the problem for the operator, or null.</summary>
    private string? Apply(KastenCluster cluster, ClusterInput input, IReadOnlyCollection<KastenCluster> others)
    {
        var name = input.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength)
        {
            return ResourcesTemplates.InvalidName.Format(maximum: MaxNameLength);
        }

        if (!Uri.TryCreate(input.Endpoint?.Trim(), UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(endpoint.UserInfo)
            || endpoint.AbsolutePath != "/"
            || !string.IsNullOrEmpty(endpoint.Query)
            || !string.IsNullOrEmpty(endpoint.Fragment))
        {
            return Resources.InvalidEndpoint;
        }

        var kastenNamespace = string.IsNullOrWhiteSpace(input.KastenNamespace) ? KastenCluster.DefaultNamespace : input.KastenNamespace.Trim();
        if (!KastenPaths.IsNamespaceName(kastenNamespace))
        {
            return Resources.InvalidNamespace;
        }

        var ca = string.IsNullOrWhiteSpace(input.CaCertificatePem) ? null : input.CaCertificatePem.Trim();
        if (ca is not null)
        {
            if (ca.Length > MaxCaLength)
            {
                return Resources.CaTooLong;
            }

            try
            {
                ClusterTrust.ParsePem(ca);
            }
            catch (FormatException)
            {
                return Resources.CaNotPem;
            }
        }

        // The CA is chosen by host name during the TLS handshake, so one host has one CA.
        if (others.Any(other => Uri.TryCreate(other.Endpoint, UriKind.Absolute, out var otherUri)
                && string.Equals(otherUri.IdnHost, endpoint.IdnHost, StringComparison.OrdinalIgnoreCase)
                && other.CaCertificatePem != ca))
        {
            return Resources.CaConflict;
        }

        var token = input.Token?.Trim();
        if (!string.IsNullOrEmpty(token))
        {
            if (token.Length > MaxTokenLength || token.Any(char.IsWhiteSpace))
            {
                return Resources.InvalidToken;
            }

            cluster.Token = token;
            cluster.TokenSavedAt = time.GetUtcNow();
        }

        cluster.Name = name;
        cluster.Endpoint = endpoint.GetLeftPart(UriPartial.Authority);
        cluster.KastenNamespace = kastenNamespace;
        cluster.CaCertificatePem = ca;
        cluster.CompanyUid = input.CompanyUid;
        return null;
    }

    /// <summary>
    /// Filed under the company of the cluster, so that its administrators see the record; a cluster with no company is
    /// filed under the provider. A cluster just unlinked is filed under the company it left, once.
    /// </summary>
    private Task RecordAsync(string code, string verb, KastenCluster cluster, CancellationToken cancellationToken, Guid? previousCompany = null)
    {
        var record = new VspcAuditEvent(code, $"{verb} the Kasten cluster {cluster.Name}.")
            .Subject("KastenCluster", cluster.Name ?? string.Empty, id: cluster.Id.ToString());
        record.OrganizationUid = cluster.CompanyUid ?? previousCompany;
        if (previousCompany != cluster.CompanyUid)
        {
            record = record.Changed("Company", previousCompany?.ToString(), cluster.CompanyUid?.ToString());
        }

        return audit.RecordAsync(record, cancellationToken);
    }
}
