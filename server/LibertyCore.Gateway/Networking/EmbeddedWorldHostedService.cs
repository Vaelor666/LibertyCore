using LibertyCore.Gateway.Configuration;
using LibertyCore.World.Networking;
using LibertyCore.World.Simulation;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LibertyCore.Gateway.Networking;

/// <summary>
/// Optionally runs the 20Hz World simulation and multi-port World TCP server inside Gateway
/// when <see cref="GatewayOptions.EnableEmbeddedWorld"/> is true.
/// Disabled by default so standalone LibertyCore.World binds ports 11100 and 11103 directly.
/// </summary>
public sealed class EmbeddedWorldHostedService(
    IOptions<GatewayOptions> gatewayOptions,
    ILogger<EmbeddedWorldHostedService> logger,
    WorldSimulationEngine simulationEngine,
    WorldTcpServerEngine tcpServerEngine) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!gatewayOptions.Value.EnableEmbeddedWorld)
        {
            logger.LogInformation("Gateway embedded World host disabled (LibertyCore.World owns World ports directly).");
            return Task.CompletedTask;
        }

        return Task.WhenAll(
            simulationEngine.ExecuteAsync(stoppingToken),
            tcpServerEngine.ExecuteAsync(stoppingToken));
    }
}
