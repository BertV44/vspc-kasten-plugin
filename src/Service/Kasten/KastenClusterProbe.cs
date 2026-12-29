using Veeam.VSPC.Plugin.SDK.Connections;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// The connection test the SDK asks for. The plugin does not map the SDK connection routes; the test of
/// the cluster dialog is <c>POST /api/v1/kasten/clusters/test</c>, which uses the same
/// <see cref="KastenClusterTester"/>: it lists the policies, a read the ServiceAccount must have.
/// </summary>
public sealed class KastenClusterProbe(KastenClusterTester tester) : IPluginConnectionProbe<KastenCluster>
{
    public async Task<PluginConnectionTestResult> TestAsync(KastenCluster connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var result = await tester.TestAsync(connection, ct);
        return result.Succeeded ? PluginConnectionTestResult.Ok(result.Message) : PluginConnectionTestResult.Failed(result.Message);
    }
}
