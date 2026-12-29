using System.Net;
using NSubstitute;
using Veeam.VSPC.Plugin.SDK.Audit;
using Veeam.VSPC.Plugin.SDK.Testing;
using VspcKastenPlugin.Controllers;
using Xunit;

namespace VspcKastenPlugin.Tests;

internal static class SettingsApi
{
    public const string Settings = "/api/v1/kasten/settings";
}

[Collection(PluginHostCollection.Name)]
public sealed class SettingsBoundaryTests(PluginHost host) : IClassFixture<PluginHost>
{
    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public async Task The_settings_refuse_a_call_without_a_user(string method)
    {
        using var response = await host.SendAsync(new HttpMethod(method), SettingsApi.Settings, null, method == "PUT" ? new { } : null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class SettingsDefaultsTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    [Fact]
    public async Task The_defaults_are_off_and_the_unavailable_features_are_reported()
    {
        using var response = await host.SendAsync(HttpMethod.Get, SettingsApi.Settings, PluginTestUsers.ProviderAdmin);
        var settings = await response.ReadAsync<KastenSettingsView>();

        Assert.False(settings.SummaryEmailEnabled);
        Assert.True(settings.SummaryEmailOnlyWithProblems);
        Assert.False(settings.PerPolicyAlarmsEnabled);
        Assert.False(settings.BillingEnabled);
        Assert.Equal(new SettingsFeatures(false, false), settings.Features);
    }
}

[Collection(PluginHostCollection.Name)]
public sealed class SettingsTests(TrustedPluginHost host) : IClassFixture<TrustedPluginHost>
{
    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public async Task Other_roles_are_refused(string method)
    {
        foreach (var user in new[] { PluginTestUsers.ResellerAdmin, PluginTestUsers.CompanyAdmin, TrustedPluginHost.ReadonlyOperator })
        {
            using var response = await host.SendAsync(new HttpMethod(method), SettingsApi.Settings, user, method == "PUT" ? new { } : null);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task The_portal_operator_reads_but_cannot_save()
    {
        using var read = await host.SendAsync(HttpMethod.Get, SettingsApi.Settings, TrustedPluginHost.ProviderOperator);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        using var write = await host.SendAsync(HttpMethod.Put, SettingsApi.Settings, TrustedPluginHost.ProviderOperator, new KastenSettingsInput(true, null, null, null));
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task The_administrator_saves_and_the_change_is_audited_with_a_diff()
    {
        host.Audit.ClearReceivedCalls();

        using var response = await host.SendAsync(HttpMethod.Put, SettingsApi.Settings, PluginTestUsers.ProviderAdmin, new KastenSettingsInput(true, false, null, null));
        var saved = await response.ReadAsync<KastenSettingsView>();
        Assert.True(saved.SummaryEmailEnabled);
        Assert.False(saved.SummaryEmailOnlyWithProblems);

        await host.Audit.Received(1).RecordAsync(
            Arg.Is<VspcAuditEvent>(e => e.Code == "settings.changed" && e.Message.Contains("Summary e-mail")),
            Arg.Any<CancellationToken>());

        // A setting left out keeps its value, and a save that moves nothing leaves no record.
        host.Audit.ClearReceivedCalls();
        using var again = await host.SendAsync(HttpMethod.Put, SettingsApi.Settings, PluginTestUsers.ProviderAdmin, new KastenSettingsInput(true, null, null, null));
        var kept = await again.ReadAsync<KastenSettingsView>();
        Assert.True(kept.SummaryEmailEnabled);
        Assert.False(kept.SummaryEmailOnlyWithProblems);
        Assert.Empty(host.Audit.ReceivedCalls());

        using var read = await host.SendAsync(HttpMethod.Get, SettingsApi.Settings, TrustedPluginHost.ProviderOperator);
        Assert.True((await read.ReadAsync<KastenSettingsView>()).SummaryEmailEnabled);
    }

    [Fact]
    public async Task The_unavailable_features_are_stored_and_still_reported_as_unavailable()
    {
        using var response = await host.SendAsync(HttpMethod.Put, SettingsApi.Settings, PluginTestUsers.ProviderAdmin, new KastenSettingsInput(null, null, true, true));
        var saved = await response.ReadAsync<KastenSettingsView>();

        Assert.True(saved.PerPolicyAlarmsEnabled);
        Assert.True(saved.BillingEnabled);
        Assert.Equal(new SettingsFeatures(false, false), saved.Features);
    }
}
