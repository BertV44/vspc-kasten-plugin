using Grpc.Core;
using Veeam.AC.Service.PluginManager;

namespace VspcKastenPlugin.Hosting;

/// <summary>Registers with the Plugin Registry at startup, retrying until it answers, and unregisters on stop.</summary>
public sealed class RegistrationService(
    PluginRegistry.PluginRegistryClient registry, PluginPackage package, ILogger<RegistrationService> logger)
    : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    private volatile bool _registered;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var request = new PluginRegisterRequest { PluginId = package.Manifest.PluginId, Manifest = package.Manifest };
        for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                await registry.registerAsync(
                    request, deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: stoppingToken);
                _registered = true;
                logger.LogInformation("Registered plugin {PluginId} {Version}", request.PluginId, request.Manifest.Version);
                return;
            }
            catch (RpcException error) when (!stoppingToken.IsCancellationRequested)
            {
                // First failure, then once every 5 minutes.
                if (attempt % 60 == 1)
                {
                    logger.LogWarning(error, "Registration failed, retrying every {Seconds} seconds", RetryDelay.TotalSeconds);
                }

                await Task.Delay(RetryDelay, stoppingToken);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (!_registered)
        {
            return;
        }

        try
        {
            await registry.unregisterAsync(
                new PluginUnregisterRequest { PluginId = package.Manifest.PluginId },
                deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: cancellationToken);
        }
        catch (RpcException error)
        {
            logger.LogWarning(error, "Unregistration failed");
        }
    }
}
