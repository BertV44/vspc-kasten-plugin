using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Veeam.VSPC.Plugin.SDK.Audit;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Scoping;
using VspcKastenPlugin.Kasten;

namespace VspcKastenPlugin.Controllers;

/// <param name="Token">Required to add a cluster. Left empty on a change, the saved token is kept, but only
/// while the address and the CA stay the same.</param>
/// <param name="CaCertificatePem">The CA of the API server certificate, in PEM. Empty: the trust store of the
/// VSPC server decides.</param>
public sealed record ClusterInput(string? Name, string? Endpoint, string? KastenNamespace, string? Token, string? CaCertificatePem);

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
    ClusterAlarms alarms,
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
        return [.. clusters.OrderBy(cluster => cluster.Name, StringComparer.OrdinalIgnoreCase).Select(Summarize)];
    }

    /// <summary>Every cluster with its health from the last read. Reads no cluster.</summary>
    [HttpGet("~/api/v1/kasten/overview")]
    public async Task<IReadOnlyList<ClusterOverview>> Overview(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var clusters = await store.ListAsync(OwnerUid, cancellationToken);
        return [.. clusters.OrderBy(cluster => cluster.Name, StringComparer.OrdinalIgnoreCase).Select(cluster =>
        {
            var status = cache.Get(cluster.Id);
            var token = TokenExpiry.Describe(cluster, options.Value, now);
            var actions = status?.Actions.Where(summary => summary.ByState is not null).ToList();
            return new ClusterOverview(
                cluster.Id,
                cluster.Name ?? string.Empty,
                cluster.Endpoint ?? string.Empty,
                token,
                HealthOf(status, token, now),
                status?.CheckedAt,
                status?.Report.Latest?.K10Version,
                status?.Policies.Items?.Count,
                status?.Policies.Items?.Count(policy => policy.Paused),
                actions?.Sum(summary => summary.ByState!.GetValueOrDefault("Failed")),
                actions?.Sum(summary => summary.ByState!.GetValueOrDefault("Complete")));
        })];
    }

    /// <summary>The last read of a cluster. Reads no cluster.</summary>
    [HttpGet("{id:guid}/status")]
    public async Task<ActionResult<ClusterDetail>> Status(Guid id, CancellationToken cancellationToken)
    {
        var cluster = await store.GetAsync(OwnerUid, id, cancellationToken);
        return cluster is null ? NotFoundError() : Detail(cluster, cache.Get(id));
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

        var status = await reader.ReadAsync(cluster, cancellationToken);
        cache.Set(status);
        await alarms.ReportAsync(cluster, status, cancellationToken);
        return Detail(cluster, status);
    }

    [HttpPost]
    [Authorize(Policy = PluginPolicies.PortalAdministrator)]
    public async Task<ActionResult<ClusterSummary>> Create(ClusterInput input, CancellationToken cancellationToken)
    {
        var existing = await store.ListAsync(OwnerUid, cancellationToken);
        if (existing.Count >= options.Value.MaxClusters)
        {
            return ApiErrors.BadRequest($"At most {options.Value.MaxClusters} clusters.");
        }

        if (string.IsNullOrWhiteSpace(input.Token))
        {
            return ApiErrors.BadRequest("Enter the token.");
        }

        var cluster = new KastenCluster { Id = Guid.NewGuid() };
        if (Apply(cluster, input, existing) is { } problem)
        {
            return ApiErrors.BadRequest(problem);
        }

        await store.SaveAsync(OwnerUid, cluster, cancellationToken);
        await RecordAsync("cluster.created", "Added", cluster, cancellationToken);
        return Summarize(cluster);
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
        if (Apply(cluster, input, others) is { } problem)
        {
            return ApiErrors.BadRequest(problem);
        }

        if (string.IsNullOrWhiteSpace(input.Token) && (cluster.Endpoint != endpoint || cluster.CaCertificatePem != ca))
        {
            return ApiErrors.BadRequest("The address or the CA changed: enter the token again.");
        }

        await store.SaveAsync(OwnerUid, cluster, cancellationToken);
        cache.Remove(id);
        await RecordAsync("cluster.updated", "Changed", cluster, cancellationToken);
        return Summarize(cluster);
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
        await alarms.ResolveRemovedAsync(id, cluster.Name, cancellationToken);
        await RecordAsync("cluster.deleted", "Removed", cluster, cancellationToken);
        return NoContent();
    }

    private static ObjectResult NotFoundError() => ApiErrors.NotFound("The cluster does not exist.");

    private ClusterHealth HealthOf(ClusterStatus? status, TokenInfo token, DateTimeOffset now) =>
        status is null
            ? new ClusterHealth(HealthState.Unknown, [])
            : ClusterHealthRules.Evaluate(status, token, options.Value, now);

    private ClusterDetail Detail(KastenCluster cluster, ClusterStatus? status)
    {
        var summary = Summarize(cluster);
        return new ClusterDetail(summary, HealthOf(status, summary.Token, time.GetUtcNow()), status);
    }

    private ClusterSummary Summarize(KastenCluster cluster) => new(
        cluster.Id,
        cluster.Name ?? string.Empty,
        cluster.Endpoint ?? string.Empty,
        cluster.KastenNamespace,
        !string.IsNullOrWhiteSpace(cluster.CaCertificatePem),
        cluster.CaCertificatePem,
        TokenExpiry.Describe(cluster, options.Value, time.GetUtcNow()));

    /// <summary>Copies the input onto the cluster; returns the problem for the operator, or null.</summary>
    private string? Apply(KastenCluster cluster, ClusterInput input, IReadOnlyCollection<KastenCluster> others)
    {
        var name = input.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength)
        {
            return $"Enter a name of at most {MaxNameLength} characters.";
        }

        if (!Uri.TryCreate(input.Endpoint?.Trim(), UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(endpoint.UserInfo)
            || endpoint.AbsolutePath != "/"
            || !string.IsNullOrEmpty(endpoint.Query)
            || !string.IsNullOrEmpty(endpoint.Fragment))
        {
            return "Enter the API address as https://host:port, with no path.";
        }

        var kastenNamespace = string.IsNullOrWhiteSpace(input.KastenNamespace) ? KastenCluster.DefaultNamespace : input.KastenNamespace.Trim();
        if (!KastenPaths.IsNamespaceName(kastenNamespace))
        {
            return "Enter the Kasten namespace as a Kubernetes namespace name.";
        }

        var ca = string.IsNullOrWhiteSpace(input.CaCertificatePem) ? null : input.CaCertificatePem.Trim();
        if (ca is not null)
        {
            if (ca.Length > MaxCaLength)
            {
                return "The CA certificate is too long.";
            }

            try
            {
                ClusterTrust.ParsePem(ca);
            }
            catch (FormatException)
            {
                return "Enter the CA certificate in PEM format.";
            }
        }

        // The CA is chosen by host name during the TLS handshake, so one host has one CA.
        if (others.Any(other => Uri.TryCreate(other.Endpoint, UriKind.Absolute, out var otherUri)
                && string.Equals(otherUri.IdnHost, endpoint.IdnHost, StringComparison.OrdinalIgnoreCase)
                && other.CaCertificatePem != ca))
        {
            return "Another cluster on this host has a different CA.";
        }

        var token = input.Token?.Trim();
        if (!string.IsNullOrEmpty(token))
        {
            if (token.Length > MaxTokenLength || token.Any(char.IsWhiteSpace))
            {
                return "The token is not valid.";
            }

            cluster.Token = token;
            cluster.TokenSavedAt = time.GetUtcNow();
        }

        cluster.Name = name;
        cluster.Endpoint = endpoint.GetLeftPart(UriPartial.Authority);
        cluster.KastenNamespace = kastenNamespace;
        cluster.CaCertificatePem = ca;
        return null;
    }

    private Task RecordAsync(string code, string verb, KastenCluster cluster, CancellationToken cancellationToken) =>
        audit.RecordAsync(
            new VspcAuditEvent(code, $"{verb} the Kasten cluster {cluster.Name}.").Subject("KastenCluster", cluster.Name ?? string.Empty, id: cluster.Id.ToString()),
            cancellationToken);
}
