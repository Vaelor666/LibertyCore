using Microsoft.Extensions.Hosting;

namespace LibertyCore.World.Simulation;

/// <summary>
/// Hosted service adapter running the shared <see cref="WorldSimulationEngine"/> in standalone World mode.
/// </summary>
public sealed class WorldSimulationService(WorldSimulationEngine engine) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => engine.ExecuteAsync(stoppingToken);
}
