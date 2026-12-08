namespace LibertyCore.Gateway.Configuration;

/// <summary>
/// Configuration settings for the TCP/UDP edge gateway.
/// </summary>
public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    public string BindAddress { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 7000;

    public int MaxPacketPayloadBytes { get; set; } = 65536;

    public int ReadBufferSize { get; set; } = 4096;

    /// <summary>
    /// When true, logs incoming TCP chunks verbatim and holds connections open
    /// instead of decoding packets with <see cref="Networking.PacketFramer"/>.
    /// </summary>
    public bool RawCaptureMode { get; set; } = false;

    /// <summary>
    /// Host IPv4 address advertised in GateLobbyEndpoint entries of GateWorldListBody.
    /// Defaults to 127.0.0.1 so selected worlds route into the local PacketLogger/Gateway stack.
    /// </summary>
    public string LobbyEndpointHost { get; set; } = "127.0.0.1";

    /// <summary>
    /// TCP port advertised in GateLobbyEndpoint entries of GateWorldListBody.
    /// Defaults to 10000 (live Gate/Lobby servers advertise 11003).
    /// </summary>
    public int LobbyEndpointPort { get; set; } = 10000;

    /// <summary>
    /// Host IPv4 address advertised in GateWorldTransferInfo (0x1234F626 #1).
    /// Defaults to 127.0.0.1 so local zone connections route to LibertyCore.World / PacketLogger.
    /// </summary>
    public string WorldEndpointHost { get; set; } = "127.0.0.1";

    /// <summary>
    /// Numeric port hint advertised in GateWorldTransferInfo (0x1234F626 #2).
    /// Live capture observed 22000 while TL.log opened TCP port 11000.
    /// </summary>
    public int WorldEndpointPortHint { get; set; } = 22000;

    public string? RedisConnectionString { get; set; }

    /// <summary>
    /// When false (default when LibertyCore.World runs via start-all.ps1), Gateway listens only on Gate port 7000
    /// so standalone LibertyCore.World binds 11100 and 11103 directly without socket collisions.
    /// </summary>
    public bool EnableEmbeddedWorld { get; set; } = false;
}
