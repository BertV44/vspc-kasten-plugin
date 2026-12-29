using Veeam.VSPC.Plugin.SDK.Testing;
using VspcKastenPlugin.Controllers;
using VspcKastenPlugin.Kasten;
using Xunit;
using Xunit.Abstractions;

namespace VspcKastenPlugin.Tests;

/// <summary>Runs only when the three KASTEN_LIVE_* variables are set; skipped otherwise.</summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (LiveCluster.Endpoint is null || LiveCluster.TokenFile is null || LiveCluster.CaFile is null)
        {
            Skip = "Set KASTEN_LIVE_ENDPOINT, KASTEN_LIVE_TOKEN_FILE and KASTEN_LIVE_CA_FILE to read a real cluster.";
        }
    }
}

public static class LiveCluster
{
    public static string? Endpoint => Environment.GetEnvironmentVariable("KASTEN_LIVE_ENDPOINT");

    public static string? TokenFile => Environment.GetEnvironmentVariable("KASTEN_LIVE_TOKEN_FILE");

    public static string? CaFile => Environment.GetEnvironmentVariable("KASTEN_LIVE_CA_FILE");
}

/// <summary>
/// The whole read against a real cluster, through the plugin routes, the SDK HTTP client and the CA check.
/// Use the token of the read-only ServiceAccount (deploy/vspc-kasten-reader.yaml). The output holds no token.
/// </summary>
[Collection(PluginHostCollection.Name)]
public sealed class LiveClusterTests(TrustedPluginHost host, ITestOutputHelper output) : IClassFixture<TrustedPluginHost>
{
    [LiveFact]
    public async Task A_real_cluster_is_read_without_errors()
    {
        var added = await host.CreateAsync(new ClusterInput(
            "live", LiveCluster.Endpoint, null, File.ReadAllText(LiveCluster.TokenFile!).Trim(), File.ReadAllText(LiveCluster.CaFile!)));

        var status = await host.StatusAsync(added.Id, PluginTestUsers.ProviderAdmin);

        output.WriteLine($"token: {status.Token.State}, expires {status.Token.ExpiresAt:u} (from claim: {status.Token.FromClaim})");
        output.WriteLine($"report: {status.Report.Latest?.Name} at {status.Report.Latest?.ReportTime:u}, K10 {status.Report.Latest?.K10Version}, "
            + $"license {status.Report.Latest?.Licensing?.Status}, compliance {status.Report.Latest?.Compliance}, error {status.Report.Error}");
        foreach (var policy in status.Policies.Items ?? [])
        {
            output.WriteLine($"policy {policy.Name}: {policy.Frequency}, paused {policy.Paused}, [{string.Join(",", policy.Actions)}], "
                + $"{policy.Validation}, last run {policy.LastRun?.State} {policy.LastRun?.StartTime:u}");
        }

        foreach (var profile in status.Profiles.Items ?? [])
        {
            output.WriteLine($"profile {profile.Name}: {profile.Type}, {profile.Validation}");
        }

        foreach (var actions in status.Actions)
        {
            output.WriteLine($"{actions.Kind} since {actions.Since:u}: {string.Join(", ", actions.ByState?.Select(state => $"{state.Key}={state.Value}") ?? [])}, "
                + $"failures {actions.Failures?.Count}, truncated {actions.Truncated}, error {actions.Error}");
        }

        var restorePoints = status.RestorePoints;
        output.WriteLine($"restore points: {restorePoints?.NamespaceCount} namespaces, {restorePoints?.StaleCount} stale, "
            + $"truncated {restorePoints?.Truncated}, error {restorePoints?.Error}");
        foreach (var item in restorePoints?.Items ?? [])
        {
            output.WriteLine($"  {item.Namespace}: {item.Count} restore points, newest {item.Newest:u}, stale {item.Stale}, "
                + $"policies [{string.Join(",", item.Policies)}]");
        }

        using var overviewResponse = await host.SendAsync(HttpMethod.Get, Api.Overview, PluginTestUsers.ProviderAdmin);
        var row = (await overviewResponse.ReadAsync<List<ClusterOverview>>()).Single(cluster => cluster.Id == added.Id);
        output.WriteLine($"health: {row.Health.State} [{string.Join(", ", row.Health.Reasons)}], policies {row.PolicyCount} "
            + $"({row.PausedPolicyCount} paused), actions failed {row.FailedActions}, completed {row.CompletedActions}");

        Assert.Null(status.Policies.Error);
        Assert.Null(status.Profiles.Error);
        Assert.Null(status.Report.Error);
        Assert.All(status.Actions, actions => Assert.Null(actions.Error));
        Assert.NotNull(restorePoints);
        Assert.Null(restorePoints.Error);
        Assert.NotEmpty(status.Policies.Items!);
        Assert.NotNull(status.Report.Latest?.K10Version);
    }
}
