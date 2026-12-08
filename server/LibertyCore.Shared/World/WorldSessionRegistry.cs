using System.Collections.Concurrent;
using System.Threading.Channels;
using LibertyCore.Shared.Packets;
using LibertyCore.World.Networking;

namespace LibertyCore.Shared.World;

/// <summary>
/// Thread-safe registry of active World TCP sessions and their non-blocking outbound packet channels,
/// enabling the 20Hz <see cref="LibertyCore.World.Simulation.WorldSimulationEngine"/> to broadcast AI, combat, and regen updates.
/// </summary>
public sealed class WorldSessionRegistry
{
    public readonly record struct ActiveWorldSession(
        WorldSessionState Session,
        ChannelWriter<RawPacketFrame> OutboundWriter);

    private readonly ConcurrentDictionary<Guid, ActiveWorldSession> _sessions = new();

    public void Register(WorldSessionState session, ChannelWriter<RawPacketFrame> outboundWriter)
        => _sessions[session.SessionId] = new ActiveWorldSession(session, outboundWriter);

    public void Unregister(Guid sessionId)
        => _sessions.TryRemove(sessionId, out _);

    public ICollection<ActiveWorldSession> GetActiveSessions()
        => _sessions.Values;
}
