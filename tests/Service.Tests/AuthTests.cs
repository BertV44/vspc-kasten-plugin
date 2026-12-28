using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using VspcKastenPlugin.Security;
using VspcKastenPlugin.Vspc;
using Xunit;

namespace VspcKastenPlugin.Tests;

public sealed class AuthTests
{
    private const string Uid = "11111111-1111-1111-1111-111111111111";

    private sealed class Users(Func<string?> grpc, Func<string?> rest) : IVspcUsers
    {
        public Task<string?> GetRoleOverGrpcAsync(string userUid, CancellationToken cancellationToken) => Task.FromResult(grpc());

        public Task<string?> GetRoleOverRestAsync(string userUid, CancellationToken cancellationToken) => Task.FromResult(rest());

        public Task<PortalUserRecord?> GetTokenOwnerAsync(string accessToken, CancellationToken cancellationToken) =>
            Task.FromResult(accessToken == "good" ? new PortalUserRecord(Uid, "PortalOperator") : null);
    }

    private static Task<PortalIdentity?> Authenticate(IVspcUsers users, string header, string value) =>
        new PortalAuth(users, TimeProvider.System, NullLogger<PortalAuth>.Instance)
            .AuthenticateAsync(new HeaderDictionary { [header] = value }, CancellationToken.None);

    private static string? Fail() => throw new InvalidOperationException("unavailable");

    [Theory]
    [InlineData("PortalAdministrator", true)]
    [InlineData("PortalOperator", true)]
    [InlineData("PortalReadonlyOperator", false)]
    [InlineData("CompanyOwner", false)]
    [InlineData(null, false)]
    public async Task OnlyAdministratorsAndOperatorsAreAllowed(string? role, bool allowed)
    {
        var identity = await Authenticate(new Users(() => role, () => role), PortalAuth.UserUidHeader, Uid);
        Assert.Equal(allowed, identity!.IsAllowed);
    }

    [Fact]
    public async Task GrpcIsAuthoritativeOverRest()
    {
        var identity = await Authenticate(
            new Users(() => "CompanyOwner", () => "PortalAdministrator"), PortalAuth.UserUidHeader, Uid);
        Assert.False(identity!.IsAllowed);
    }

    [Fact]
    public async Task RestIsUsedWhenGrpcDoesNotAnswer()
    {
        var identity = await Authenticate(new Users(Fail, () => "PortalOperator"), PortalAuth.UserUidHeader, Uid);
        Assert.True(identity!.IsAllowed);
        Assert.False(identity.Grpc.Answered);
    }

    [Fact]
    public async Task AccessIsDeniedWhenNothingAnswers()
    {
        var identity = await Authenticate(new Users(Fail, Fail), PortalAuth.UserUidHeader, Uid);
        Assert.False(identity!.IsAllowed);
    }

    [Fact]
    public async Task InvalidAccessTokenGivesNoIdentity() =>
        Assert.Null(await Authenticate(new Users(Fail, Fail), PortalAuth.AccessTokenHeader, "bad"));
}
