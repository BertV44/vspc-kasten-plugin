using System.Net;
using System.Net.Http.Json;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Veeam.AC.REST.Client;
using Veeam.VSPC.Plugin.SDK.Testing;
using VspcKastenPlugin.Controllers;
using Xunit;

namespace VspcKastenPlugin.Tests;

[Collection(PluginHostCollection.Name)]
public sealed class BoundaryTests(PluginHost host) : IClassFixture<PluginHost>
{
    [Theory]
    [InlineData("/api/v1/service/health")]
    [InlineData("/api/v1/service/ready")]
    public async Task Probes_answer_without_a_user(string path)
    {
        using var response = await host.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Logs_are_refused_to_a_caller_that_is_not_VSPC()
    {
        using var response = await host.Client.GetAsync("/api/v1/service/logs");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Purge_is_refused_to_a_caller_that_is_not_VSPC()
    {
        using var response = await host.Client.DeleteAsync("/api/v1/service/localdata");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>A forged X-User-Uid on a connection without VSPC's certificate is ignored.</summary>
    [Fact]
    public async Task A_forged_user_header_is_ignored()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/kasten/session");
        request.Headers.Add("X-User-Uid", PluginTestUsers.ProviderAdmin.ToString());
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Session_without_a_user_is_refused()
    {
        using var response = await host.Client.GetAsync("/api/v1/kasten/session");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class SessionTests : IClassFixture<TrustedPluginHost>
{
    private readonly TrustedPluginHost _host;

    public SessionTests(TrustedPluginHost host)
    {
        _host = host;
        _host.Rest.ExecuteAsync(Arg.Any<Func<RestClient, CancellationToken, Task<Veeam.AC.REST.Client.Models.GetUserResponse>>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("VSPC REST API not reachable in tests"));
    }

    private async Task<HttpResponseMessage> GetSessionAsync(Guid user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/kasten/session");
        request.Headers.Add("X-User-Uid", user.ToString());
        return await _host.Client.SendAsync(request);
    }

    [Fact]
    public async Task The_portal_administrator_gets_the_role()
    {
        using var response = await GetSessionAsync(PluginTestUsers.ProviderAdmin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionInfo>();
        Assert.Equal("Administrator", session!.Role);
        Assert.False(session.Rest.Answered);
    }

    [Fact]
    public async Task The_portal_operator_gets_the_role()
    {
        using var response = await GetSessionAsync(TrustedPluginHost.ProviderOperator);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Operator", (await response.Content.ReadFromJsonAsync<SessionInfo>())!.Role);
    }

    public static TheoryData<Guid> RefusedUsers => new()
    {
        PluginTestUsers.ResellerAdmin,
        PluginTestUsers.CompanyAdmin,
        TrustedPluginHost.ReadonlyOperator,
        Guid.Parse("99999999-9999-9999-9999-999999999999"),
    };

    [Theory]
    [MemberData(nameof(RefusedUsers))]
    public async Task Other_roles_are_refused(Guid user)
    {
        using var response = await GetSessionAsync(user);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
