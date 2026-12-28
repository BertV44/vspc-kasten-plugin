using Microsoft.AspNetCore.Mvc;
using Veeam.VSPC.Plugin.SDK.Auth;
using Veeam.VSPC.Plugin.SDK.Vspc;

namespace VspcKastenPlugin.Controllers;

/// <param name="Answered">False when the REST API did not answer.</param>
public sealed record RestRoleLookup(bool Answered, string? Role);

/// <param name="Role">Role resolved by the SDK over the gRPC Users service.</param>
/// <param name="Rest">The same user read over the REST API v3 with the plugin API key.</param>
public sealed record SessionInfo(string Role, string? UserName, RestRoleLookup Rest);

/// <summary>Hosting proof: who the portal user is, over gRPC and over REST.</summary>
[ApiController]
[Route("api/v1/kasten/session")]
public sealed class SessionController(
    IVspcUserContextAccessor user, IVspcRestClient rest, ILogger<SessionController> logger) : ControllerBase
{
    private static readonly TimeSpan RestTimeout = TimeSpan.FromSeconds(10);

    [HttpGet]
    public async Task<ActionResult<SessionInfo>> Get(CancellationToken cancellationToken)
    {
        // The authorization policy guarantees a resolved user here.
        var current = user.Current!;
        return new SessionInfo($"{current.Role}", current.UserName, await LookupOverRestAsync(current.UserUid, cancellationToken));
    }

    private async Task<RestRoleLookup> LookupOverRestAsync(Guid userUid, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RestTimeout);
        try
        {
            var response = await rest.ExecuteAsync(
                (client, token) => client.Accounts.GetUserAsync(userUid, null, token), timeout.Token);
            return new RestRoleLookup(true, response.Data?.Role.ToString());
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(error, "Role lookup over the REST API failed");
            return new RestRoleLookup(false, null);
        }
    }
}
