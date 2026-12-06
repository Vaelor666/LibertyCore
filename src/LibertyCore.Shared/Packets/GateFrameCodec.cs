using System.Buffers;
using System.Buffers.Binary;

namespace LibertyCore.Shared.Packets;

/// <summary>
/// Shared zero-allocation TCP packet framer for both Gate (port 10000) and World (port 11000).
/// Verified layout: [uint32 totalLength ^ 0xB06C4A01][uint32 wireOpcode][payload] (little-endian).
/// </summary>
public static class GateFrameCodec
{
    public const int HeaderSize = sizeof(uint) * 2;

    public static bool TryReadFrame(
        ref ReadOnlySequence<byte> buffer,
        int maxPayloadBytes,
        out RawPacketFrame frame,
        out string? error)
    {
        frame = default;
        error = null;

        if (buffer.Length < HeaderSize)
        {
            return false;
        }

        uint maskedTotalLength;
        uint opcode;

        if (buffer.FirstSpan.Length >= HeaderSize)
        {
            ReadHeader(buffer.FirstSpan, out maskedTotalLength, out opcode);
        }
        else
        {
            Span<byte> headerBuffer = stackalloc byte[HeaderSize];
            buffer.Slice(0, HeaderSize).CopyTo(headerBuffer);
            ReadHeader(headerBuffer, out maskedTotalLength, out opcode);
        }

        uint totalFrameLength = maskedTotalLength ^ GateOpcodes.FrameLengthXorMask;
        if (totalFrameLength < HeaderSize)
        {
            error = $"Decoded frame length {totalFrameLength} (raw 0x{maskedTotalLength:X8}) is smaller than header size {HeaderSize}.";
            return false;
        }

        uint payloadLength = totalFrameLength - HeaderSize;
        if (payloadLength > (uint)maxPayloadBytes)
        {
            error = $"Payload length {payloadLength} (raw 0x{maskedTotalLength:X8}) exceeds maximum allowed {maxPayloadBytes} bytes.";
            return false;
        }

        if (buffer.Length < totalFrameLength)
        {
            return false;
        }

        byte[] payload = payloadLength == 0 ? Array.Empty<byte>() : new byte[payloadLength];
        if (payloadLength > 0)
        {
            buffer.Slice(HeaderSize, payloadLength).CopyTo(payload);
        }

        buffer = buffer.Slice(totalFrameLength);
        frame = new RawPacketFrame(opcode, payload);
        return true;
    }

    public static int WriteFrame(Span<byte> destination, uint wireOpcode, ReadOnlySpan<byte> payload)
    {
        int totalFrameLength = HeaderSize + payload.Length;
        uint maskedTotalLength = (uint)totalFrameLength ^ GateOpcodes.FrameLengthXorMask;

        BinaryPrimitives.WriteUInt32LittleEndian(destination, maskedTotalLength);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(sizeof(uint)), wireOpcode);
        if (!payload.IsEmpty)
        {
            payload.CopyTo(destination.Slice(HeaderSize));
        }

        return totalFrameLength;
    }

    private static void ReadHeader(ReadOnlySpan<byte> headerSpan, out uint maskedTotalLength, out uint opcode)
    {
        maskedTotalLength = BinaryPrimitives.ReadUInt32LittleEndian(headerSpan);
        opcode = BinaryPrimitives.ReadUInt32LittleEndian(headerSpan.Slice(sizeof(uint)));
    }
}
