using Veeam.VSPC.Plugin.SDK.Connections;

namespace VspcKastenPlugin.Kasten;

/// <summary>
/// The connection test the SDK asks for. The plugin does not map the SDK connection routes, so nothing
/// calls it through the browser today; it lists the policies, a read the ServiceAccount must have.
/// </summary>
public sealed class KastenClusterProbe(KastenApiClient api) : IPluginConnectionProbe<KastenCluster>
{
    public async Task<PluginConnectionTestResult> TestAsync(KastenCluster connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!connection.IsComplete)
        {
            return PluginConnectionTestResult.Failed("Enter the API address and the token.");
        }

        try
        {
            await api.ListAsync(connection, KastenResource.Policies, ct);
            return PluginConnectionTestResult.Ok($"Read the Kasten policies of {connection.Endpoint}.");
        }
        catch (KastenReadException error)
        {
            return PluginConnectionTestResult.Failed($"Reading the Kasten policies failed: {error.Error.Kind}.");
        }
    }
}
