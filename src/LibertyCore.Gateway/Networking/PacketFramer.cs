using System.Buffers;
using LibertyCore.Shared.Packets;

namespace LibertyCore.Gateway.Networking;

/// <summary>
/// Gateway wrapper over <see cref="GateFrameCodec"/> for [uint32 totalLength ^ 0xB06C4A01][uint32 wireOpcode][payload].
/// </summary>
public static class PacketFramer
{
    public const int HeaderSize = GateFrameCodec.HeaderSize;

    public static bool TryReadFrame(
        ref ReadOnlySequence<byte> buffer,
        int maxPayloadBytes,
        out RawPacketFrame frame,
        out string? error) =>
        GateFrameCodec.TryReadFrame(ref buffer, maxPayloadBytes, out frame, out error);

    public static int WriteFrame(Span<byte> destination, uint wireOpcode, ReadOnlySpan<byte> payload) =>
        GateFrameCodec.WriteFrame(destination, wireOpcode, payload);
}
