using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Veeam.VSPC.Plugin.SDK.Status;
using Veeam.VSPC.Plugin.SDK.Testing;
using VspcKastenPlugin.Controllers;
using VspcKastenPlugin.Kasten;
using Xunit;

namespace VspcKastenPlugin.Tests;

[Collection(PluginHostCollection.Name)]
public sealed class ForwardedCallGuardTests(PluginHost host) : IClassFixture<PluginHost>
{
    [Theory]
    [InlineData("GET", "/api/v1/service/health")]
    [InlineData("GET", "/api/v1/service/ready")]
    [InlineData("GET", "/api/v1/service/logs")]
    [InlineData("DELETE", "/api/v1/service/localdata")]
    [InlineData("GET", "/api/v1/service/configuration")]
    [InlineData("GET", "/content/any/any/ui-content/index.html")]
    [InlineData("GET", "/CONTENT/x")]
    public async Task A_forwarded_browser_call_to_a_service_endpoint_is_refused(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Calls to the plugin API always come forwarded: the guard must not touch them.</summary>
    [Fact]
    public async Task A_forwarded_call_to_the_plugin_API_reaches_the_authorization()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Api.Clusters);
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class StatusJobTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private KastenStatusSource StatusSource => host.Services.GetServices<IPluginStatusSource>().OfType<KastenStatusSource>().Single();

    private async Task RunJobAsync()
    {
        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ClusterStatusJob>().RunAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_job_fills_the_overview_and_the_plugin_card_tells_plugin_problems_only()
    {
        Assert.Equal(PluginConfigurationStatus.NotConfigured, (await StatusSource.GetStatusAsync()).Status);

        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now));
        var good = await host.CreateAsync(new ClusterInput("reachable", cluster.Endpoint(), null, KastenSamples.Token(now.AddDays(10)), TestPki.Shared.CaPem));
        int port;
        await using (var gone = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now)))
        {
            port = gone.Port;
        }

        var bad = await host.CreateAsync(new ClusterInput("gone", $"https://localhost:{port}", null, KastenSamples.Token(now.AddDays(60)), TestPki.Shared.CaPem));

        await RunJobAsync();

        using var response = await host.SendAsync(HttpMethod.Get, Api.Overview, TrustedPluginHost.ProviderOperator);
        var overview = await response.ReadAsync<List<ClusterOverview>>();
        var reachable = overview.Single(row => row.Id == good.Id);
        Assert.Equal(HealthState.Critical, reachable.Health.State);
        Assert.Equal(
            [HealthReason.TokenExpiringSoon, HealthReason.ActionsFailed, HealthReason.ProfileInvalid],
            reachable.Health.Reasons);
        Assert.Equal(("9.0.13", 3, 1, 1), (reachable.K10Version, reachable.PolicyCount, reachable.PausedPolicyCount, reachable.FailedActions));
        Assert.NotNull(reachable.CheckedAt);
        var unreachable = overview.Single(row => row.Id == bad.Id);
        Assert.Equal([HealthReason.ClusterUnreadable], unreachable.Health.Reasons);

        // The card: the unreadable cluster and the token to renew, not the failed backup on the cluster.
        var card = await StatusSource.GetStatusAsync();
        Assert.Equal(PluginConfigurationStatus.ConfiguredWithIssues, card.Status);
        Assert.Equal(
            [(KastenStatusSource.TokenExpiringCode, PluginIssueLevel.Warning), (KastenStatusSource.ClusterUnreadableCode, PluginIssueLevel.Error)],
            card.Issues.Select(issue => (issue.Code, issue.Level)).OrderBy(issue => issue.Level));

        // The cached detail, without reading the cluster again.
        var requests = cluster.Requests.Count;
        using var detail = await host.SendAsync(HttpMethod.Get, $"{Api.Clusters}/{good.Id}/status", TrustedPluginHost.ProviderOperator);
        Assert.Equal(HealthState.Critical, (await detail.ReadAsync<ClusterDetail>()).Health.State);
        Assert.Equal(requests, cluster.Requests.Count);

        // A removed cluster leaves the overview and the card.
        using (await host.SendAsync(HttpMethod.Delete, $"{Api.Clusters}/{bad.Id}", PluginTestUsers.ProviderAdmin))
        {
        }

        Assert.DoesNotContain(await StatusSource.GetStatusAsync() is { } after ? after.Issues : [], issue => issue.Code == KastenStatusSource.ClusterUnreadableCode);
    }
}

public sealed class HealthRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly KastenOptions Options = new();
    private static readonly TokenInfo GoodToken = new(TokenState.Valid, Now.AddDays(60), true);

    private static ClusterStatus Status(
        ReadError? policiesError = null,
        ReadError? reportError = null,
        string? policyValidation = "Success",
        string? license = "Valid",
        DateTimeOffset? reportTime = null,
        IReadOnlyDictionary<string, int>? backups = null,
        bool truncated = false) => new(
            Guid.NewGuid(),
            "cluster",
            Now,
            GoodToken,
            reportError is null
                ? new ReportSection(new ReportSummary("r", reportTime ?? Now.AddHours(-12), "9.0.13", "c", new LicensingSummary(license, null, 1, 10, null), null), false, null)
                : new ReportSection(null, false, reportError),
            policiesError is null
                ? new Section<PolicyStatus>([new PolicyStatus("p", "@daily", false, ["backup"], policyValidation, null)], truncated, null)
                : new Section<PolicyStatus>(null, false, policiesError),
            new Section<ProfileStatus>([new ProfileStatus("loc", "Location", "Success")], false, null),
            [new ActionSummary("backup", Now.AddDays(-1), backups ?? new Dictionary<string, int> { ["Complete"] = 3 }, [], false, null)]);

    private static ClusterHealth Evaluate(ClusterStatus status, TokenInfo? token = null) =>
        ClusterHealthRules.Evaluate(status, token ?? GoodToken, Options, Now);

    [Fact]
    public void A_clean_read_is_healthy() => Assert.Equal(new ClusterHealth(HealthState.Healthy, []).State, Evaluate(Status()).State);

    public static TheoryData<string, HealthState, HealthReason> Cases => new()
    {
        { "unreachable", HealthState.Critical, HealthReason.ClusterUnreadable },
        { "untrusted", HealthState.Critical, HealthReason.ClusterUnreadable },
        { "rejected", HealthState.Critical, HealthReason.TokenRejected },
        { "forbidden", HealthState.Warning, HealthReason.ReadIncomplete },
        { "truncated", HealthState.Warning, HealthReason.ReadIncomplete },
        { "failed", HealthState.Critical, HealthReason.ActionsFailed },
        { "retrying", HealthState.Warning, HealthReason.ActionsRetrying },
        { "policy", HealthState.Warning, HealthReason.PolicyInvalid },
        { "license", HealthState.Critical, HealthReason.LicenseNotValid },
        { "old-report", HealthState.Warning, HealthReason.ReportMissingOrOld },
        { "expiring", HealthState.Warning, HealthReason.TokenExpiringSoon },
        { "expired", HealthState.Critical, HealthReason.TokenRejected },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_rule_gives_its_reason_and_level(string name, HealthState state, HealthReason reason)
    {
        var (status, token) = name switch
        {
            "unreachable" => (Status(policiesError: new ReadError(ReadErrorKind.Unreachable)), GoodToken),
            "untrusted" => (Status(policiesError: new ReadError(ReadErrorKind.CertificateUntrusted)), GoodToken),
            "rejected" => (Status(policiesError: new ReadError(ReadErrorKind.TokenRejected, 401)), GoodToken),
            "forbidden" => (Status(reportError: new ReadError(ReadErrorKind.Forbidden, 403)), GoodToken),
            "truncated" => (Status(truncated: true), GoodToken),
            "failed" => (Status(backups: new Dictionary<string, int> { ["Complete"] = 2, ["Failed"] = 1 }), GoodToken),
            "retrying" => (Status(backups: new Dictionary<string, int> { ["AttemptFailed"] = 1 }), GoodToken),
            "policy" => (Status(policyValidation: "Failed"), GoodToken),
            "license" => (Status(license: "Expired"), GoodToken),
            "old-report" => (Status(reportTime: Now.AddHours(-49)), GoodToken),
            "expiring" => (Status(), new TokenInfo(TokenState.ExpiringSoon, Now.AddDays(3), true)),
            "expired" => (Status(), new TokenInfo(TokenState.Expired, Now.AddDays(-1), true)),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        var health = Evaluate(status, token);

        Assert.Equal(state, health.State);
        Assert.Equal([reason], health.Reasons);
    }
}
