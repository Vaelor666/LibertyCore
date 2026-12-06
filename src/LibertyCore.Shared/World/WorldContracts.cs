using LibertyCore.Shared.Packets;

namespace LibertyCore.Shared.World;

/// <summary>
/// Notifies the world simulation that a gateway session connected.
/// </summary>
public sealed record ClientConnectedCommand(Guid SessionId);

/// <summary>
/// Notifies the world simulation that a gateway session disconnected.
/// </summary>
public sealed record ClientDisconnectedCommand(Guid SessionId);

/// <summary>
/// Forwards a decoded packet envelope from the gateway to the world simulation loop.
/// </summary>
public sealed record InboundPacketCommand(Guid SessionId, PacketEnvelope Envelope);

/// <summary>
/// Requests safe-place resurrection for an active world session / character.
/// </summary>
public sealed record ReviveCharacterCommand(Guid SessionId, ulong CharacterId);

/// <summary>
/// Closed C# 15 union for internal Gateway-to-World channel commands.
/// </summary>
public union WorldCommand(ClientConnectedCommand, ClientDisconnectedCommand, InboundPacketCommand, ReviveCharacterCommand);

/// <summary>
/// Initial zone lifecycle state before the 20Hz simulation loop starts.
/// </summary>
public sealed record ZoneIdleState();

/// <summary>
/// Active zone simulation state tracking the current fixed-timestep tick number.
/// </summary>
public sealed record ZoneRunningState(long TickNumber);

/// <summary>
/// Terminal zone lifecycle state recorded when the simulation loop stops.
/// </summary>
public sealed record ZoneStoppingState(long FinalTickNumber);

/// <summary>
/// Closed C# 15 union for zone lifecycle state transitions.
/// </summary>
public union ZoneLifecycleState(ZoneIdleState, ZoneRunningState, ZoneStoppingState);
