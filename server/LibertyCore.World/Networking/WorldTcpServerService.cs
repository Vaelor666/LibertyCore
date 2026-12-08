using Microsoft.Extensions.Hosting;

namespace LibertyCore.World.Networking;

/// <summary>
/// Hosted service adapter running the shared <see cref="WorldTcpServerEngine"/> in standalone World mode.
/// </summary>
public sealed class WorldTcpServerService(WorldTcpServerEngine engine) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => engine.ExecuteAsync(stoppingToken);
}
