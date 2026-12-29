using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Veeam.VSPC.Plugin.SDK.Audit;
using Veeam.VSPC.Plugin.SDK.Testing;
using VspcKastenPlugin.Controllers;
using VspcKastenPlugin.Kasten;
using Xunit;

namespace VspcKastenPlugin.Tests;

internal static class Api
{
    public const string Clusters = "/api/v1/kasten/clusters";
    public const string Overview = "/api/v1/kasten/overview";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static async Task<HttpResponseMessage> SendAsync(this PluginHost host, HttpMethod method, string path, Guid? user, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (user is not null)
        {
            request.Headers.Add("X-User-Uid", user.Value.ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }

        return await host.Client.SendAsync(request);
    }

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    /// <summary>The single error of a VSPC REST error body.</summary>
    public static async Task<ApiErrors.Error> ReadErrorAsync(this HttpResponseMessage response)
    {
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<ApiErrors.Body>(Json);
        return Assert.Single(body!.Errors);
    }

    public static async Task<ClusterSummary> CreateAsync(this PluginHost host, ClusterInput input)
    {
        using var response = await host.SendAsync(HttpMethod.Post, Clusters, PluginTestUsers.ProviderAdmin, input);
        return await response.ReadAsync<ClusterSummary>();
    }

    /// <summary>Reads the cluster now, through the refresh route.</summary>
    public static async Task<ClusterStatus> StatusAsync(this PluginHost host, Guid id, Guid? user = null) =>
        (await host.RefreshAsync(id, user)).Status!;

    public static async Task<ClusterDetail> RefreshAsync(this PluginHost host, Guid id, Guid? user = null)
    {
        using var response = await host.SendAsync(HttpMethod.Post, $"{Clusters}/{id}/refresh", user ?? PluginTestUsers.ProviderAdmin);
        return await response.ReadAsync<ClusterDetail>();
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class ClusterBoundaryTests(PluginHost host) : IClassFixture<PluginHost>
{
    private static readonly string Some = $"{Api.Clusters}/{Guid.NewGuid()}";

    public static TheoryData<string, string> Routes => new()
    {
        { "GET", Api.Clusters },
        { "GET", Api.Overview },
        { "GET", $"{Some}/status" },
        { "POST", $"{Some}/refresh" },
        { "POST", Api.Clusters },
        { "PUT", Some },
        { "DELETE", Some },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Every_route_refuses_a_call_without_a_user(string method, string path)
    {
        using var response = await host.SendAsync(new HttpMethod(method), path, null, method is "POST" or "PUT" ? new { } : null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task A_forged_user_header_is_ignored(string method, string path)
    {
        using var response = await host.SendAsync(new HttpMethod(method), path, PluginTestUsers.ProviderAdmin, method is "POST" or "PUT" ? new { } : null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class ClusterRoleTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private static readonly string Some = $"{Api.Clusters}/{Guid.NewGuid()}";

    private static readonly ClusterInput Input = new("lab", "https://api.lab.example:6443", null, "token", null);

    public static TheoryData<Guid, string, string> RefusedEverywhere()
    {
        var data = new TheoryData<Guid, string, string>();
        foreach (var user in new[] { PluginTestUsers.ResellerAdmin, PluginTestUsers.CompanyAdmin, TrustedPluginHost.ReadonlyOperator })
        {
            data.Add(user, "GET", Api.Clusters);
            data.Add(user, "GET", Api.Overview);
            data.Add(user, "GET", $"{Some}/status");
            data.Add(user, "POST", $"{Some}/refresh");
            data.Add(user, "POST", Api.Clusters);
            data.Add(user, "PUT", Some);
            data.Add(user, "DELETE", Some);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RefusedEverywhere))]
    public async Task Other_roles_are_refused(Guid user, string method, string path)
    {
        using var response = await host.SendAsync(new HttpMethod(method), path, user, method is "POST" or "PUT" ? Input : null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("POST", "")]
    [InlineData("PUT", "/00000000-0000-0000-0000-000000000001")]
    [InlineData("DELETE", "/00000000-0000-0000-0000-000000000001")]
    public async Task The_portal_operator_cannot_change_clusters(string method, string suffix)
    {
        using var response = await host.SendAsync(new HttpMethod(method), Api.Clusters + suffix, TrustedPluginHost.ProviderOperator, method == "DELETE" ? null : Input);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_portal_operator_reads_the_overview()
    {
        var created = await host.CreateAsync(Input with { Name = "operator-overview", Endpoint = "https://api.operator-overview.example:6443" });

        using var response = await host.SendAsync(HttpMethod.Get, Api.Overview, TrustedPluginHost.ProviderOperator);
        var overview = await response.ReadAsync<List<ClusterOverview>>();
        var row = Assert.Single(overview, cluster => cluster.Id == created.Id);
        Assert.Equal(HealthState.Unknown, row.Health.State);
        Assert.Null(row.CheckedAt);
    }

    [Fact]
    public async Task The_portal_operator_reads_the_clusters()
    {
        var created = await host.CreateAsync(Input with { Name = "operator-visible", Endpoint = "https://api.operator.example:6443" });

        using var response = await host.SendAsync(HttpMethod.Get, Api.Clusters, TrustedPluginHost.ProviderOperator);
        var clusters = await response.ReadAsync<List<ClusterSummary>>();
        Assert.Contains(clusters, cluster => cluster.Id == created.Id);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class ClusterSettingsTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private const string Secret = "eyJhbGciOiJSUzI1NiJ9.e30.c2VjcmV0LXRva2VuLXZhbHVl";

    [Fact]
    public async Task The_token_never_comes_back()
    {
        var created = await host.CreateAsync(new ClusterInput("secret", "https://api.secret.example:6443", null, Secret, null));

        using var list = await host.SendAsync(HttpMethod.Get, Api.Clusters, PluginTestUsers.ProviderAdmin);
        Assert.DoesNotContain(Secret, await list.Content.ReadAsStringAsync());
        using var update = await host.SendAsync(HttpMethod.Put, $"{Api.Clusters}/{created.Id}", PluginTestUsers.ProviderAdmin,
            new ClusterInput("secret-renamed", "https://api.secret.example:6443", null, null, null));
        var body = await update.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.DoesNotContain(Secret, body);
        Assert.Contains("secret-renamed", body);
    }

    [Fact]
    public async Task The_token_is_encrypted_at_rest()
    {
        await host.CreateAsync(new ClusterInput("at-rest", "https://api.at-rest.example:6443", null, Secret, null));

        var files = Directory.GetFiles(host.DataRoot, "*", SearchOption.AllDirectories);
        Assert.Contains(files, file => File.ReadAllText(file).Contains("api.at-rest.example", StringComparison.Ordinal));
        Assert.DoesNotContain(files, file => File.ReadAllText(file).Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_new_address_needs_the_token_again()
    {
        var created = await host.CreateAsync(new ClusterInput("moved", "https://api.moved.example:6443", null, Secret, null));

        using var response = await host.SendAsync(HttpMethod.Put, $"{Api.Clusters}/{created.Id}", PluginTestUsers.ProviderAdmin,
            new ClusterInput("moved", "https://attacker.example:6443", null, null, null));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_new_CA_needs_the_token_again()
    {
        var created = await host.CreateAsync(new ClusterInput("new-ca", "https://api.new-ca.example:6443", null, Secret, null));

        using var response = await host.SendAsync(HttpMethod.Put, $"{Api.Clusters}/{created.Id}", PluginTestUsers.ProviderAdmin,
            new ClusterInput("new-ca", "https://api.new-ca.example:6443", null, null, TestPki.Shared.CaPem));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    public static TheoryData<ClusterInput> Invalid => new()
    {
        new ClusterInput("plain-http", "http://api.example:6443", null, "token", null),
        new ClusterInput("with-path", "https://api.example:6443/api", null, "token", null),
        new ClusterInput("with-user", "https://user@api.example:6443", null, "token", null),
        new ClusterInput("no-token", "https://api.example:6443", null, null, null),
        new ClusterInput("", "https://api.example:6443", null, "token", null),
        new ClusterInput("bad-namespace", "https://api.example:6443", "Kasten_IO", "token", null),
        new ClusterInput("bad-ca", "https://api.example:6443", null, "token", "not a certificate"),
        new ClusterInput("spaced-token", "https://api.example:6443", null, "two words", null),
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task Invalid_input_is_refused_in_the_VSPC_error_body(ClusterInput input)
    {
        using var response = await host.SendAsync(HttpMethod.Post, Api.Clusters, PluginTestUsers.ProviderAdmin, input);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.ReadErrorAsync();
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.Equal(400, error.Code);
    }

    [Fact]
    public async Task One_host_has_one_CA()
    {
        await host.CreateAsync(new ClusterInput("first", "https://api.shared.example:6443", null, "token", TestPki.Shared.CaPem));

        using var response = await host.SendAsync(HttpMethod.Post, Api.Clusters, PluginTestUsers.ProviderAdmin,
            new ClusterInput("second", "https://api.shared.example:7443", null, "token", null));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Changes_are_audited_and_delete_removes_the_cluster()
    {
        var created = await host.CreateAsync(new ClusterInput("audited", "https://api.audited.example:6443", null, "token", null));

        using var delete = await host.SendAsync(HttpMethod.Delete, $"{Api.Clusters}/{created.Id}", PluginTestUsers.ProviderAdmin);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using var status = await host.SendAsync(HttpMethod.Get, $"{Api.Clusters}/{created.Id}/status", PluginTestUsers.ProviderAdmin);
        Assert.Equal(HttpStatusCode.NotFound, status.StatusCode);
        Assert.Equal("The cluster does not exist.", (await status.ReadErrorAsync()).Message);
        await host.Audit.Received().RecordAsync(Arg.Is<VspcAuditEvent>(e => e.Code == "cluster.created"), Arg.Any<CancellationToken>());
        await host.Audit.Received().RecordAsync(Arg.Is<VspcAuditEvent>(e => e.Code == "cluster.deleted"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_token_expiry_comes_from_the_exp_claim()
    {
        var expires = DateTimeOffset.UtcNow.AddDays(10);
        var created = await host.CreateAsync(new ClusterInput("expiring", "https://api.expiring.example:6443", null, KastenSamples.Token(expires), null));

        Assert.Equal(TokenState.ExpiringSoon, created.Token.State);
        Assert.True(created.Token.FromClaim);
        Assert.Equal(expires.ToUnixTimeSeconds(), created.Token.ExpiresAt!.Value.ToUnixTimeSeconds());
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class ClusterStatusTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private Task<ClusterSummary> AddAsync(FakeKubernetes cluster, string name, string? ca = null, string hostName = "localhost") =>
        host.CreateAsync(new ClusterInput(name, cluster.Endpoint(hostName), null, KastenSamples.Token(DateTimeOffset.UtcNow.AddDays(90)), ca ?? TestPki.Shared.CaPem));

    [Fact]
    public async Task A_healthy_cluster_is_read_through_its_CA()
    {
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now));
        var added = await AddAsync(cluster, "healthy");

        var status = await host.StatusAsync(added.Id, TrustedPluginHost.ProviderOperator);

        Assert.Equal(TokenState.Valid, status.Token.State);
        Assert.Null(status.Policies.Error);
        var daily = Assert.Single(status.Policies.Items!, policy => policy.Name == "daily-apps");
        Assert.False(daily.Paused);
        Assert.Equal(["backup", "export"], daily.Actions);
        Assert.Equal("Success", daily.Validation);
        Assert.Equal("Complete", daily.LastRun!.State);
        Assert.Equal(now.AddHours(-6).ToUnixTimeSeconds(), daily.LastRun.StartTime!.Value.ToUnixTimeSeconds());
        Assert.True(status.Policies.Items!.Single(policy => policy.Name == "paused-apps").Paused);
        Assert.Equal("Skipped", status.Policies.Items!.Single(policy => policy.Name == "paused-apps").LastRun!.State);

        Assert.Equal("Failed", status.Profiles.Items!.Single(profile => profile.Name == "vsphere").Validation);

        var report = status.Report.Latest!;
        Assert.Equal("scheduled-new", report.Name);
        Assert.Equal("9.0.13", report.K10Version);
        Assert.Equal("Valid", report.Licensing!.Status);
        Assert.Equal(505, report.Licensing.NodeLimit);
        Assert.Equal(73, report.Compliance!.UnmanagedCount);

        var backups = status.Actions.Single(actions => actions.Kind == "backup");
        Assert.Equal(1, backups.ByState!["Complete"]);
        var failure = Assert.Single(backups.Failures!);
        Assert.Equal(("backup-2", "billing", "daily-apps", "Failed to snapshot volume"), (failure.Name, failure.AppNamespace, failure.Policy, failure.Error));

        // Seven exports, three per page: every page is read.
        Assert.Equal(7, status.Actions.Single(actions => actions.Kind == "export").ByState!["Complete"]);
        Assert.Equal(3, cluster.Requests.Count(request => request.Path == KastenSamples.ExportActionsPath));

        Assert.All(cluster.Requests, request => Assert.Equal("GET", request.Method));
        Assert.All(cluster.Requests, request => Assert.True(request.HasBearer));
    }

    [Fact]
    public async Task A_long_list_is_marked_truncated()
    {
        var now = DateTimeOffset.UtcNow;
        var many = KastenSamples.ExportActions(now, 30);
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, context =>
            context.Request.Path == KastenSamples.ExportActionsPath ? KastenSamples.WriteListAsync(context, many) : KastenSamples.Cluster(now)(context));
        var added = await AddAsync(cluster, "long");

        var exports = (await host.StatusAsync(added.Id)).Actions.Single(actions => actions.Kind == "export");

        // Kasten:MaxPages is 4 in the test host.
        Assert.True(exports.Truncated);
        Assert.Equal(12, exports.ByState!["Complete"]);
    }

    [Fact]
    public async Task Another_CA_is_refused_before_the_token_is_sent()
    {
        var other = TestPki.Create("someone-else");
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(DateTimeOffset.UtcNow));
        var added = await AddAsync(cluster, "wrong-ca", other.CaPem, "127.0.0.1");

        var status = await host.StatusAsync(added.Id);

        Assert.Equal(ReadErrorKind.CertificateUntrusted, status.Policies.Error!.Kind);
        Assert.Equal(ReadErrorKind.CertificateUntrusted, status.Report.Error!.Kind);
        Assert.Empty(cluster.Requests);
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, context =>
        {
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = "/elsewhere";
            return Task.CompletedTask;
        });
        var added = await AddAsync(cluster, "redirect");

        var status = await host.StatusAsync(added.Id);

        Assert.Equal(new ReadError(ReadErrorKind.RedirectRefused, 302), status.Policies.Error);
        Assert.DoesNotContain(cluster.Requests, request => request.Path == "/elsewhere");
    }

    [Fact]
    public async Task A_rejected_token_and_a_missing_permission_are_told_apart()
    {
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, context => context.Request.Path.Value switch
        {
            KastenSamples.ReportsPath => KastenSamples.Status(context, 403),
            KastenSamples.ProfilesPath => KastenSamples.Status(context, 401),
            _ => KastenSamples.Cluster(now)(context),
        });
        var added = await AddAsync(cluster, "partial");

        var status = await host.StatusAsync(added.Id);

        Assert.Equal(new ReadError(ReadErrorKind.Forbidden, 403), status.Report.Error);
        Assert.Equal(new ReadError(ReadErrorKind.TokenRejected, 401), status.Profiles.Error);
        Assert.Null(status.Policies.Error);
    }

    [Fact]
    public async Task An_unreachable_cluster_is_reported()
    {
        int port;
        await using (var gone = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(DateTimeOffset.UtcNow)))
        {
            port = gone.Port;
        }

        var added = await host.CreateAsync(new ClusterInput("gone", $"https://localhost:{port}", null, "token", TestPki.Shared.CaPem));

        var status = await host.StatusAsync(added.Id);

        Assert.Equal(ReadErrorKind.Unreachable, status.Policies.Error!.Kind);
    }

    [Fact]
    public async Task A_cluster_that_does_not_answer_times_out()
    {
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, context => Task.Delay(TimeSpan.FromSeconds(20), context.RequestAborted));
        var added = await AddAsync(cluster, "silent");

        var status = await host.StatusAsync(added.Id);

        Assert.Equal(ReadErrorKind.Timeout, status.Policies.Error!.Kind);
    }

    [Fact]
    public async Task The_client_sends_nothing_but_a_GET_on_a_listed_path()
    {
        var now = DateTimeOffset.UtcNow;
        await using var cluster = await FakeKubernetes.StartAsync(TestPki.Shared.Server, KastenSamples.Cluster(now));
        var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(KastenApiClient.HttpClientName);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.PostAsync(new Uri(cluster.Endpoint() + KastenSamples.PoliciesPath), new StringContent("{}")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.DeleteAsync(new Uri(cluster.Endpoint() + KastenSamples.PoliciesPath + "/daily-apps")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.GetAsync(new Uri(cluster.Endpoint() + "/api/v1/namespaces/kasten-io/secrets")));
        Assert.Empty(cluster.Requests);
    }
}
