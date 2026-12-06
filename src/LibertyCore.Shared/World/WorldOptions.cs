namespace LibertyCore.World.Configuration;

/// <summary>
/// Configuration settings for the fixed-timestep world simulation and multi-port TCP listeners.
/// </summary>
public sealed class WorldOptions
{
    public const string SectionName = "World";

    public int TickRateHz { get; set; } = 20;

    public float AoiCellSize { get; set; } = 50f;

    public string BindAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Primary upstream TCP port for Tutorial / Unified Zone traffic proxied from PacketLogger (:11000 / :22000).
    /// </summary>
    public int TutorialListenPort { get; set; } = 11100;

    /// <summary>
    /// Secondary upstream TCP port for Open World / Lobby RTT traffic proxied from PacketLogger (:11003).
    /// </summary>
    public int OpenWorldListenPort { get; set; } = 11103;

    /// <summary>
    /// Optional direct client ports (e.g., 11000, 11003) when running without PacketLogger.
    /// Defaults to empty so PacketLogger captures 11000 -> 11100 and 11003 -> 11103 unshadowed.
    /// </summary>
    public int[] DirectClientPorts { get; set; } = [];

    public int MaxPacketPayloadBytes { get; set; } = 262144;

    public int ReadBufferSize { get; set; } = 4096;
}
