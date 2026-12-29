using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Veeam.VSPC.Plugin.SDK.Alarms;
using Veeam.VSPC.Plugin.SDK.Configuration;
using Veeam.VSPC.Plugin.SDK.Connections;
using Veeam.VSPC.Plugin.SDK.Scoping;
using Veeam.VSPC.Plugin.SDK.Status;
using Veeam.VSPC.Plugin.SDK.Testing;
using VspcKastenPlugin.Controllers;
using VspcKastenPlugin.Kasten;
using Xunit;

namespace VspcKastenPlugin.Tests;

[Collection(PluginHostCollection.Name)]
public sealed class ConfigurationBackupTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    private const string FirstToken = "eyJhbGciOiJSUzI1NiJ9.e30.Zmlyc3QtdG9rZW4tc2lnbmF0dXJl";
    private const string SecondToken = "eyJhbGciOiJSUzI1NiJ9.e30.c2Vjb25kLXRva2VuLXNpZ25hdHVyZQ";
    private const string ClustersEntry = "kasten-clusters/clusters.json";

    private IPluginConnectionStore<KastenCluster> Store => host.Services.GetRequiredService<IPluginConnectionStore<KastenCluster>>();

    private async Task ResetAsync()
    {
        foreach (var cluster in await Store.ListAsync(PluginOwners.Provider, CancellationToken.None))
        {
            await Store.DeleteAsync(PluginOwners.Provider, cluster.Id, CancellationToken.None);
        }
    }

    private async Task<byte[]> ExportAsync()
    {
        using var response = await host.Client.GetAsync(PluginConfigurationEndpoints.Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync();
    }

    private async Task<HttpStatusCode> ImportAsync(byte[] archive)
    {
        var content = new ByteArrayContent(archive);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        using var response = await host.Client.PutAsync(PluginConfigurationEndpoints.Route, content);
        return response.StatusCode;
    }

    private async Task<List<ClusterSummary>> ListAsync()
    {
        using var response = await host.SendAsync(HttpMethod.Get, Api.Clusters, PluginTestUsers.ProviderAdmin);
        return await response.ReadAsync<List<ClusterSummary>>();
    }

    private static string Entry(byte[] archive, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(archive));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static byte[] Replace(byte[] archive, string name, string content)
    {
        var output = new MemoryStream();
        using (var input = new ZipArchive(new MemoryStream(archive)))
        using (var copy = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in input.Entries)
            {
                var created = copy.CreateEntry(entry.FullName);
                using var target = created.Open();
                if (entry.FullName == name)
                {
                    target.Write(Encoding.UTF8.GetBytes(content));
                }
                else
                {
                    using var source = entry.Open();
                    source.CopyTo(target);
                }
            }
        }

        return output.ToArray();
    }

    private async Task<(ClusterSummary First, ClusterSummary Second)> SeedAsync()
    {
        await ResetAsync();
        var first = await host.CreateAsync(new ClusterInput("backup-one", "https://api.backup-one.example:6443", "kasten-io", FirstToken, TestPki.Shared.CaPem));
        var second = await host.CreateAsync(new ClusterInput("backup-two", "https://api.backup-two.example:6443", "k10", SecondToken, null));
        return (first, second);
    }

    [Fact]
    public async Task The_archive_names_the_clusters_part_and_the_settings_part()
    {
        await SeedAsync();

        using var zip = new MemoryStream(await ExportAsync());
        var info = PluginConfigurationArchiveInfo.TryRead(zip, out var error);

        Assert.Null(error);
        Assert.Contains(ClusterConfigurationPart.PartName, info!.Parts);
        Assert.Contains("settings-KastenSettings", info.Parts);
        // The SDK connections part would carry the tokens in clear: it is not registered.
        Assert.DoesNotContain(info.Parts, part => part.StartsWith("connections-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_export_holds_no_token_anywhere()
    {
        await SeedAsync();

        var archive = await ExportAsync();

        // Entries are compressed, so the bytes alone prove little: scan what each entry holds, and the whole archive.
        using var zip = new ZipArchive(new MemoryStream(archive));
        var everything = new StringBuilder(Encoding.Latin1.GetString(archive));
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            everything.Append(await reader.ReadToEndAsync());
        }

        var text = everything.ToString();
        foreach (var secret in new[] { FirstToken, SecondToken, "Zmlyc3QtdG9rZW4t", "c2Vjb25kLXRva2Vu" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("token", Entry(archive, ClustersEntry), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("api.backup-one.example", Entry(archive, ClustersEntry));
        Assert.Contains("BEGIN CERTIFICATE", Entry(archive, ClustersEntry));
    }

    [Fact]
    public async Task Import_restores_the_clusters_without_a_token_and_the_job_leaves_them_alone()
    {
        var (first, second) = await SeedAsync();
        var archive = await ExportAsync();
        await ResetAsync();
        Assert.Empty(await ListAsync());

        Assert.Equal(HttpStatusCode.NoContent, await ImportAsync(archive));

        var restored = await ListAsync();
        Assert.Equal(2, restored.Count);
        var one = restored.Single(cluster => cluster.Id == first.Id);
        Assert.Equal(("backup-one", "https://api.backup-one.example:6443", "kasten-io", TestPki.Shared.CaPem.Trim()), (one.Name, one.Endpoint, one.KastenNamespace, one.CaCertificatePem?.Trim()));
        Assert.Equal(TokenState.Missing, one.Token.State);
        var two = restored.Single(cluster => cluster.Id == second.Id);
        Assert.Equal("k10", two.KastenNamespace);
        Assert.False(two.HasCaCertificate);
        Assert.Equal(TokenState.Missing, two.Token.State);
        Assert.All(await Store.ListAsync(PluginOwners.Provider, CancellationToken.None), cluster => Assert.False(cluster.IsComplete));

        // The job skips them: no read, so the overview stays Unknown with no date; the plugin card asks for a token.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ClusterStatusJob>().RunAsync(CancellationToken.None);
        }

        using var response = await host.SendAsync(HttpMethod.Get, Api.Overview, TrustedPluginHost.ProviderOperator);
        var overview = await response.ReadAsync<List<ClusterOverview>>();
        Assert.All(overview, row => Assert.Equal((HealthState.Unknown, TokenState.Missing, null), (row.Health.State, row.Token.State, row.CheckedAt)));

        var card = await host.Services.GetServices<IPluginStatusSource>().OfType<KastenStatusSource>().Single().GetStatusAsync();
        Assert.Equal(PluginConfigurationStatus.ConfiguredWithIssues, card.Status);
        Assert.Equal(2, card.Issues.Count(issue => issue.Code == KastenStatusSource.TokenMissingCode));
    }

    [Fact]
    public async Task Importing_twice_gives_the_same_clusters()
    {
        await SeedAsync();
        var archive = await ExportAsync();
        await ResetAsync();

        Assert.Equal(HttpStatusCode.NoContent, await ImportAsync(archive));
        var once = await ListAsync();
        Assert.Equal(HttpStatusCode.NoContent, await ImportAsync(archive));
        var twice = await ListAsync();

        Assert.Equal(once.Select(cluster => (cluster.Id, cluster.Name, cluster.Endpoint, cluster.KastenNamespace, cluster.CaCertificatePem, cluster.Token.State)),
            twice.Select(cluster => (cluster.Id, cluster.Name, cluster.Endpoint, cluster.KastenNamespace, cluster.CaCertificatePem, cluster.Token.State)));
        Assert.Equal(2, twice.Count);
        // The archive of the restored state is the same archive: nothing drifts.
        Assert.Equal(Entry(archive, ClustersEntry), Entry(await ExportAsync(), ClustersEntry));
    }

    [Fact]
    public async Task Import_replaces_and_keeps_a_token_only_while_the_address_and_the_CA_stay()
    {
        var (first, second) = await SeedAsync();
        var archive = await ExportAsync();

        // After the backup: one cluster is added, one moves to another address (with its new token).
        var added = await host.CreateAsync(new ClusterInput("backup-added", "https://api.backup-added.example:6443", null, "token", null));
        using (var move = await host.SendAsync(HttpMethod.Put, $"{Api.Clusters}/{second.Id}", PluginTestUsers.ProviderAdmin,
            new ClusterInput("backup-two", "https://api.moved-two.example:6443", "k10", "moved-token", null)))
        {
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NoContent, await ImportAsync(archive));

        var restored = await ListAsync();
        Assert.DoesNotContain(restored, cluster => cluster.Id == added.Id);
        Assert.Equal(TokenState.Valid, restored.Single(cluster => cluster.Id == first.Id).Token.State);
        var two = restored.Single(cluster => cluster.Id == second.Id);
        Assert.Equal("https://api.backup-two.example:6443", two.Endpoint);
        Assert.Equal(TokenState.Missing, two.Token.State);
    }

    [Fact]
    public async Task Import_drops_the_token_when_only_the_CA_differs()
    {
        var (first, _) = await SeedAsync();
        var archive = await ExportAsync();

        // After the backup the first cluster keeps its address and loses its CA, with a new token.
        using (var change = await host.SendAsync(HttpMethod.Put, $"{Api.Clusters}/{first.Id}", PluginTestUsers.ProviderAdmin,
            new ClusterInput("backup-one", "https://api.backup-one.example:6443", "kasten-io", "new-token", null)))
        {
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NoContent, await ImportAsync(archive));

        var one = (await ListAsync()).Single(cluster => cluster.Id == first.Id);
        Assert.True(one.HasCaCertificate);
        Assert.Equal(TokenState.Missing, one.Token.State);
    }

    [Fact]
    public async Task A_bad_archive_changes_nothing()
    {
        await SeedAsync();
        var archive = await ExportAsync();
        var broken = Replace(archive, ClustersEntry,
            """{"version":1,"clusters":[{"id":"11111111-1111-1111-1111-111111111111","name":"plain","endpoint":"http://api.plain.example"}]}""");

        Assert.False((await ImportAsync(broken)).Equals(HttpStatusCode.NoContent));

        Assert.Equal(["backup-one", "backup-two"], (await ListAsync()).Select(cluster => cluster.Name).Order());
    }

    [Fact]
    public async Task The_settings_travel_in_the_backup()
    {
        using (var save = await host.SendAsync(HttpMethod.Put, SettingsApi.Settings, PluginTestUsers.ProviderAdmin, new KastenSettingsInput(true, false, null, null)))
        {
            Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        }

        var archive = await ExportAsync();
        using (var reset = await host.SendAsync(HttpMethod.Put, SettingsApi.Settings, PluginTestUsers.ProviderAdmin, new KastenSettingsInput(false, true, null, null)))
        {
            Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NoContent, await ImportAsync(archive));

        using var read = await host.SendAsync(HttpMethod.Get, SettingsApi.Settings, PluginTestUsers.ProviderAdmin);
        var settings = await read.ReadAsync<KastenSettingsView>();
        Assert.True(settings.SummaryEmailEnabled);
        Assert.False(settings.SummaryEmailOnlyWithProblems);
    }

    [Fact]
    public async Task A_restored_cluster_needs_a_token_before_it_can_be_edited_or_tested_and_then_accepts_one()
    {
        var (first, _) = await SeedAsync();
        var archive = await ExportAsync();
        await ResetAsync();
        await ImportAsync(archive);
        var input = new ClusterInput("backup-one", "https://api.backup-one.example:6443", "kasten-io", null, TestPki.Shared.CaPem);

        using var noToken = await host.SendAsync(HttpMethod.Put, $"{Api.Clusters}/{first.Id}", PluginTestUsers.ProviderAdmin, input);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var noTokenTest = await host.SendAsync(HttpMethod.Post, $"{Api.Clusters}/test", PluginTestUsers.ProviderAdmin, new ClusterTestInput(input.Name, input.Endpoint, input.KastenNamespace, null, input.CaCertificatePem, first.Id));
        Assert.Equal(HttpStatusCode.BadRequest, noTokenTest.StatusCode);

        using var refresh = await host.SendAsync(HttpMethod.Post, $"{Api.Clusters}/{first.Id}/refresh", PluginTestUsers.ProviderAdmin);
        Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);

        using var withToken = await host.SendAsync(HttpMethod.Put, $"{Api.Clusters}/{first.Id}", PluginTestUsers.ProviderAdmin, input with { Token = FirstToken });
        var saved = await withToken.ReadAsync<ClusterSummary>();
        Assert.Equal(TokenState.Valid, saved.Token.State);
        Assert.True((await Store.GetAsync(PluginOwners.Provider, first.Id, CancellationToken.None))!.IsComplete);
    }

    private static readonly Guid Acme = new("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid Beta = new("b0000000-0000-0000-0000-00000000000b");

    [Fact]
    public async Task The_company_link_travels_in_the_archive_and_a_restored_change_of_company_resolves_the_alarms()
    {
        await ResetAsync();
        host.Return(false, CompanyFakes.Company(Acme, "Acme"), CompanyFakes.Company(Beta, "Beta"));
        var created = await host.CreateAsync(new ClusterInput("backup-company", "https://api.backup-company.example:6443", null, FirstToken, null, Acme));
        var archive = await ExportAsync();
        Assert.Contains(Acme.ToString(), Entry(archive, ClustersEntry));
        Assert.DoesNotContain("token", Entry(archive, ClustersEntry), StringComparison.OrdinalIgnoreCase);

        using (var change = await host.SendAsync(HttpMethod.Put, $"{Api.Clusters}/{created.Id}", PluginTestUsers.ProviderAdmin,
            new ClusterInput("backup-company", "https://api.backup-company.example:6443", null, null, null, Beta)))
        {
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        }

        host.Alarms.ClearReceivedCalls();
        Assert.Equal(HttpStatusCode.NoContent, await ImportAsync(archive));

        var restored = (await ListAsync()).Single(cluster => cluster.Id == created.Id);
        Assert.Equal((Acme, "Acme"), (restored.CompanyUid, restored.CompanyName));
        Assert.Equal(TokenState.Valid, restored.Token.State);
        await host.Alarms.Received(1).ResolveAsync(
            ClusterAlarmTemplates.ActivationId(created.Id), Arg.Is<string>(text => text.Contains("another company")), Arg.Any<CancellationToken>());

        // An older archive has no company: the cluster comes back unlinked.
        var old = Replace(archive, ClustersEntry, Regex.Replace(Entry(archive, ClustersEntry), "\\s*,\\s*\"companyUid\"\\s*:\\s*\"[^\"]*\"|\"companyUid\"\\s*:\\s*\"[^\"]*\"\\s*,", string.Empty, RegexOptions.IgnoreCase));
        Assert.DoesNotContain(Acme.ToString(), Entry(old, ClustersEntry));
        Assert.Equal(HttpStatusCode.NoContent, await ImportAsync(old));
        Assert.Null((await ListAsync()).Single(cluster => cluster.Id == created.Id).CompanyUid);
    }
}
