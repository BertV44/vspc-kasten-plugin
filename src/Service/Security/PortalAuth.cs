using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using VspcKastenPlugin.Vspc;

namespace VspcKastenPlugin.Security;

public sealed record RoleLookup(bool Answered, string? Role);

/// <param name="Source">"header" (X-User-Uid) or "token" (portal access token).</param>
public sealed record PortalIdentity(string? Role, string Source, RoleLookup Grpc, RoleLookup Rest)
{
    public bool IsAdministrator => Role == "PortalAdministrator";

    public bool IsAllowed => Role is "PortalAdministrator" or "PortalOperator";
}

/// <summary>
/// Identifies the portal user behind a proxied request and resolves the role. Deny by default.
/// gRPC is authoritative; REST is used when gRPC does not answer.
/// </summary>
public sealed class PortalAuth(IVspcUsers users, TimeProvider time, ILogger<PortalAuth> logger)
{
    public const string UserUidHeader = "X-User-Uid";

    // Used when VSPC does not add X-User-Uid. The portal proxy of VSPC 9.2 and 9.3 is reported to reject
    // Authorization on plugin routes, so the UI sends the token in this header instead.
    public const string AccessTokenHeader = "X-Vspc-Access-Token";

    private const int MaxCacheEntries = 1000;
    private readonly ConcurrentDictionary<string, (PortalIdentity? Identity, DateTimeOffset Until)> _cache = new();

    public async Task<PortalIdentity?> AuthenticateAsync(IHeaderDictionary headers, CancellationToken cancellationToken)
    {
        var uid = headers[UserUidHeader].ToString();
        var token = uid.Length == 0 ? headers[AccessTokenHeader].ToString() : string.Empty;
        if (uid.Length == 0 && token.Length == 0)
        {
            return null;
        }

        var key = uid.Length > 0 ? $"uid:{uid}" : $"token:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))}";
        if (_cache.TryGetValue(key, out var cached) && time.GetUtcNow() < cached.Until)
        {
            return cached.Identity;
        }

        var identity = uid.Length > 0
            ? await ResolveUidAsync(uid, cancellationToken)
            : await ResolveTokenAsync(token, cancellationToken);
        if (_cache.Count >= MaxCacheEntries)
        {
            _cache.Clear();
        }

        var lifetime = identity?.IsAllowed == true ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30);
        _cache[key] = (identity, time.GetUtcNow() + lifetime);
        logger.LogInformation(
            "Portal user resolved from {Source}: role {Role}, allowed {Allowed}, gRPC answered {Grpc}, REST answered {Rest}",
            identity?.Source, identity?.Role, identity?.IsAllowed, identity?.Grpc.Answered, identity?.Rest.Answered);
        return identity;
    }

    private async Task<PortalIdentity> ResolveUidAsync(string uid, CancellationToken cancellationToken)
    {
        var grpc = LookupAsync("gRPC", () => users.GetRoleOverGrpcAsync(uid, cancellationToken));
        var rest = LookupAsync("REST", () => users.GetRoleOverRestAsync(uid, cancellationToken));
        return Identity("header", await grpc, await rest);
    }

    private async Task<PortalIdentity?> ResolveTokenAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            var owner = await users.GetTokenOwnerAsync(token, cancellationToken);
            if (owner == null)
            {
                return null;
            }

            var grpc = await LookupAsync("gRPC", () => users.GetRoleOverGrpcAsync(owner.InstanceUid, cancellationToken));
            return Identity("token", grpc, new RoleLookup(true, owner.Role));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "Portal token verification failed");
            return null;
        }
    }

    private static PortalIdentity Identity(string source, RoleLookup grpc, RoleLookup rest) =>
        new(grpc.Answered ? grpc.Role : rest.Role, source, grpc, rest);

    private async Task<RoleLookup> LookupAsync(string channel, Func<Task<string?>> lookup)
    {
        try
        {
            return new RoleLookup(true, await lookup());
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "Role lookup over {Channel} failed", channel);
            return new RoleLookup(false, null);
        }
    }
}
