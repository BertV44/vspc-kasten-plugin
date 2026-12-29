using VspcKastenPlugin.Kasten;
using Xunit;

namespace VspcKastenPlugin.Tests;

public sealed class TokenExpiryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero);
    private static readonly KastenOptions Options = new();

    [Fact]
    public void The_exp_claim_is_read_from_an_unpadded_payload()
    {
        // exp - iat was exactly 90 days for `oc create token --duration=2160h` on OpenShift 4.22.
        var expires = Now.AddDays(90);
        Assert.Equal(expires, TokenExpiry.ReadExpiry(KastenSamples.Token(expires)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("opaque-token")]
    [InlineData("a.b")]
    [InlineData("a.!!!.c")]
    [InlineData("a.e30.c")]
    public void A_token_without_a_readable_exp_has_no_expiry(string? token) => Assert.Null(TokenExpiry.ReadExpiry(token));

    [Theory]
    [InlineData(30, TokenState.Valid)]
    [InlineData(14, TokenState.ExpiringSoon)]
    [InlineData(1, TokenState.ExpiringSoon)]
    [InlineData(0, TokenState.Expired)]
    [InlineData(-1, TokenState.Expired)]
    public void The_state_follows_the_warning_window(int days, TokenState expected)
    {
        var cluster = new KastenCluster { Token = KastenSamples.Token(Now.AddDays(days)) };
        Assert.Equal(expected, TokenExpiry.Describe(cluster, Options, Now).State);
    }

    [Fact]
    public void A_token_without_exp_is_assumed_to_live_the_configured_lifetime()
    {
        var cluster = new KastenCluster { Token = "opaque-token", TokenSavedAt = Now.AddDays(-80) };

        var info = TokenExpiry.Describe(cluster, Options, Now);

        Assert.Equal((TokenState.ExpiringSoon, Now.AddDays(10), false), (info.State, info.ExpiresAt, info.FromClaim));
    }

    [Fact]
    public void A_missing_token_is_reported() =>
        Assert.Equal(TokenState.Missing, TokenExpiry.Describe(new KastenCluster(), Options, Now).State);
}

public sealed class KastenPathsTests
{
    [Theory]
    [InlineData("https://api.lab:6443/apis/config.kio.kasten.io/v1alpha1/namespaces/kasten-io/policies?limit=500")]
    [InlineData("https://api.lab:6443/apis/config.kio.kasten.io/v1alpha1/namespaces/kasten-io/profiles")]
    [InlineData("https://api.lab:6443/apis/reporting.kio.kasten.io/v1alpha1/namespaces/kasten-io/reports?limit=500&continue=abc")]
    [InlineData("https://api.lab:6443/apis/actions.kio.kasten.io/v1alpha1/runactions")]
    [InlineData("https://api.lab:6443/apis/actions.kio.kasten.io/v1alpha1/backupactions")]
    [InlineData("https://api.lab:6443/apis/actions.kio.kasten.io/v1alpha1/exportactions")]
    [InlineData("https://api.lab:6443/apis/apps.kio.kasten.io/v1alpha1/restorepoints")]
    [InlineData("https://api.lab:6443/apis/apps.kio.kasten.io/v1alpha1/restorepoints?limit=500&continue=abc")]
    public void The_listed_reads_are_allowed(string uri) => Assert.True(KastenPaths.IsAllowed(HttpMethod.Get, new Uri(uri)));

    [Theory]
    [InlineData("GET", "https://api.lab:6443/api/v1/namespaces/kasten-io/secrets")]
    [InlineData("GET", "https://api.lab:6443/apis/config.kio.kasten.io/v1alpha1/namespaces/kasten-io/policies/daily")]
    [InlineData("GET", "https://api.lab:6443/apis/actions.kio.kasten.io/v1alpha1/restoreactions")]
    [InlineData("GET", "https://api.lab:6443/apis/apps.kio.kasten.io/v1alpha1/namespaces/shop/restorepoints")]
    [InlineData("GET", "https://api.lab:6443/apis/apps.kio.kasten.io/v1alpha1/restorepoints/shop-1")]
    [InlineData("GET", "https://api.lab:6443/apis/apps.kio.kasten.io/v1alpha1/restorepoints?watch=true")]
    [InlineData("GET", "https://api.lab:6443/apis/apps.kio.kasten.io/v1alpha1/restorepointcontents")]
    [InlineData("GET", "https://api.lab:6443/apis/apps.kio.kasten.io/v1alpha1/applications")]
    [InlineData("POST", "https://api.lab:6443/apis/apps.kio.kasten.io/v1alpha1/restorepoints")]
    [InlineData("DELETE", "https://api.lab:6443/apis/apps.kio.kasten.io/v1alpha1/restorepoints")]
    [InlineData("GET", "https://api.lab:6443/apis/actions.kio.kasten.io/v1alpha1/namespaces/kasten-io/runactions")]
    [InlineData("GET", "https://api.lab:6443/apis/config.kio.kasten.io/v1alpha1/policies")]
    [InlineData("GET", "https://api.lab:6443/apis/config.kio.kasten.io/v1alpha1/namespaces/kasten-io/policies?watch=true")]
    [InlineData("GET", "https://api.lab:6443/apis/config.kio.kasten.io/v1alpha1/namespaces/../policies")]
    [InlineData("GET", "https://user@api.lab:6443/apis/actions.kio.kasten.io/v1alpha1/runactions")]
    [InlineData("POST", "https://api.lab:6443/apis/actions.kio.kasten.io/v1alpha1/runactions")]
    [InlineData("PUT", "https://api.lab:6443/apis/config.kio.kasten.io/v1alpha1/namespaces/kasten-io/policies")]
    [InlineData("PATCH", "https://api.lab:6443/apis/config.kio.kasten.io/v1alpha1/namespaces/kasten-io/policies")]
    [InlineData("DELETE", "https://api.lab:6443/apis/config.kio.kasten.io/v1alpha1/namespaces/kasten-io/policies")]
    public void Anything_else_is_refused(string method, string uri) => Assert.False(KastenPaths.IsAllowed(new HttpMethod(method), new Uri(uri)));

    [Fact]
    public void A_namespace_that_is_not_a_name_is_refused() =>
        Assert.Throws<ArgumentException>(() => KastenPaths.ListPath(KastenResource.Policies, "../secrets"));
}
