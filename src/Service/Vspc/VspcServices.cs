using System.Net.Http.Headers;
using System.Text.Json;
using Grpc.Net.Client;
using Veeam.AC.Service.PluginManager;
using Veeam.AC.Service.Users;
using VspcKastenPlugin.Hosting;
using VspcKastenPlugin.Security;

namespace VspcKastenPlugin.Vspc;

public sealed record PortalUserRecord(string InstanceUid, string Role);

/// <summary>Read-only access to VSPC: user lookup over gRPC and over the REST API v3.</summary>
public interface IVspcUsers
{
    Task<string?> GetRoleOverGrpcAsync(string userUid, CancellationToken cancellationToken);

    Task<string?> GetRoleOverRestAsync(string userUid, CancellationToken cancellationToken);

    /// <summary>The user owning a portal access token, or null when VSPC rejects the token.</summary>
    Task<PortalUserRecord?> GetTokenOwnerAsync(string accessToken, CancellationToken cancellationToken);
}

public sealed class VspcServices(PluginRegistry.PluginRegistryClient registry, PluginPackage package, VspcTls tls)
    : IVspcUsers, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (GrpcChannel Channel, UserService.UserServiceClient Client)? _users;
    private (HttpClient Client, string ApiKey)? _rest;

    public async Task<string?> GetRoleOverGrpcAsync(string userUid, CancellationToken cancellationToken)
    {
        var users = await GetUsersClientAsync(cancellationToken);
        var reply = await users.getUserAsync(
            new UserRequest { PluginId = package.Manifest.PluginId, InstanceUid = userUid },
            deadline: DateTime.UtcNow.AddSeconds(10),
            cancellationToken: cancellationToken);
        return reply.User?.Role switch
        {
            null => null,
            UserRole.Administrator => "PortalAdministrator",
            UserRole.Operator => "PortalOperator",
            UserRole.ReadonlyOperator => "PortalReadonlyOperator",
            var other => other.ToString(),
        };
    }

    public async Task<string?> GetRoleOverRestAsync(string userUid, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(userUid, out var uid))
        {
            return null;
        }

        var (client, apiKey) = await GetRestClientAsync(cancellationToken);
        return (await GetUserAsync(client, $"users/{uid}", apiKey, cancellationToken))?.Role;
    }

    public async Task<PortalUserRecord?> GetTokenOwnerAsync(string accessToken, CancellationToken cancellationToken)
    {
        var (client, _) = await GetRestClientAsync(cancellationToken);
        return await GetUserAsync(client, "users/me", accessToken, cancellationToken);
    }

    private static async Task<PortalUserRecord?> GetUserAsync(
        HttpClient client, string path, string bearer, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (!AuthenticationHeaderValue.TryParse($"Bearer {bearer}", out var authorization))
        {
            return null;
        }

        request.Headers.Authorization = authorization;
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var data = document.RootElement.GetProperty("data");
        return new PortalUserRecord(
            data.GetProperty("instanceUid").GetString() ?? string.Empty,
            data.GetProperty("role").GetString() ?? "Unknown");
    }

    private Task<PluginDiscoverServiceReply> DiscoverAsync(VspcServiceName service, CancellationToken cancellationToken) =>
        registry.discoverServiceAsync(
            new PluginDiscoverServiceRequest { PluginId = package.Manifest.PluginId, Service = service },
            deadline: DateTime.UtcNow.AddSeconds(10),
            cancellationToken: cancellationToken).ResponseAsync;

    private async Task<UserService.UserServiceClient> GetUsersClientAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_users is null)
            {
                var found = await DiscoverAsync(VspcServiceName.Users, cancellationToken);
                var channel = GrpcChannel.ForAddress(found.ServiceEndpoint, new GrpcChannelOptions
                {
                    HttpHandler = tls.CreateHandler(found.TrustedTlsCertificateHash),
                    DisposeHttpClient = true,
                });
                _users = (channel, new UserService.UserServiceClient(channel));
            }

            return _users.Value.Client;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(HttpClient Client, string ApiKey)> GetRestClientAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_rest is null)
            {
                var found = await DiscoverAsync(VspcServiceName.Rest, cancellationToken);
                var key = await registry.getApiKeyAsync(
                    new PluginGetApiKeyRequest { PluginId = package.Manifest.PluginId },
                    deadline: DateTime.UtcNow.AddSeconds(10),
                    cancellationToken: cancellationToken);
                var client = new HttpClient(tls.CreateHandler(found.TrustedTlsCertificateHash))
                {
                    BaseAddress = RestBaseAddress(found.ServiceEndpoint),
                    Timeout = TimeSpan.FromSeconds(15),
                };
                _rest = (client, key.ApiKey);
            }

            return _rest.Value;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static Uri RestBaseAddress(string endpoint)
    {
        var url = endpoint.TrimEnd('/');
        return new Uri(url.EndsWith("/api/v3", StringComparison.OrdinalIgnoreCase) ? $"{url}/" : $"{url}/api/v3/");
    }

    public void Dispose()
    {
        _users?.Channel.Dispose();
        _rest?.Client.Dispose();
        _gate.Dispose();
    }
}
