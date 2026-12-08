using System.Buffers.Binary;

namespace LibertyCore.Shared.Packets;

/// <summary>
/// Managed raw LZ4 block codec for World [S2C] 0x12343987 batched frames (no LZ4 frame header).
/// </summary>
public static class Lz4BlockCodec
{
    /// <summary>
    /// Encodes concatenated Gate-framed subpackets as a valid raw LZ4 literal block.
    /// </summary>
    public static byte[] EncodeBatchedFrames(ReadOnlySpan<RawPacketFrame> frames)
    {
        int rawLength = 0;
        foreach (RawPacketFrame frame in frames)
        {
            rawLength += GateFrameCodec.HeaderSize + frame.Payload.Length;
        }

        byte[] raw = new byte[rawLength];
        int cursor = 0;
        foreach (RawPacketFrame frame in frames)
        {
            cursor += GateFrameCodec.WriteFrame(raw.AsSpan(cursor), frame.Opcode, frame.Payload.Span);
        }

        return EncodeLiteralBlock(raw);
    }

    /// <summary>
    /// Encodes arbitrary bytes into a standard raw LZ4 literal-only block.
    /// </summary>
    public static byte[] EncodeLiteralBlock(ReadOnlySpan<byte> source)
    {
        int len = source.Length;
        if (len == 0)
        {
            return [];
        }

        int extraBytes = len >= 15 ? ((len - 15) / 255) + 1 : 0;
        byte[] output = new byte[1 + extraBytes + len];
        int pos = 0;

        if (len < 15)
        {
            output[pos++] = (byte)(len << 4);
        }
        else
        {
            output[pos++] = 0xF0;
            int remaining = len - 15;
            while (remaining >= 255)
            {
                output[pos++] = 0xFF;
                remaining -= 255;
            }

            output[pos++] = (byte)remaining;
        }

        source.CopyTo(output.AsSpan(pos));
        return output;
    }

    /// <summary>
    /// Decodes a raw LZ4 block captured from [S2C] 0x12343987.
    /// </summary>
    public static byte[] DecodeBlock(ReadOnlySpan<byte> source, int maxOutputBytes = 4 * 1024 * 1024)
    {
        var output = new List<byte>(source.Length * 2);
        int i = 0;
        int n = source.Length;

        while (i < n)
        {
            byte token = source[i++];
            int literalLength = token >> 4;
            if (literalLength == 15)
            {
                while (i < n)
                {
                    byte b = source[i++];
                    literalLength += b;
                    if (b != 255)
                    {
                        break;
                    }
                }
            }

            if (i + literalLength > n || output.Count + literalLength > maxOutputBytes)
            {
                throw new InvalidDataException($"LZ4 literal length {literalLength} exceeds bounds.");
            }

            for (int k = 0; k < literalLength; k++)
            {
                output.Add(source[i++]);
            }

            if (i >= n)
            {
                break;
            }

            if (i + 2 > n)
            {
                throw new InvalidDataException("Unexpected EOF reading LZ4 match offset.");
            }

            int offset = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(i));
            i += 2;
            if (offset == 0 || offset > output.Count)
            {
                throw new InvalidDataException($"Invalid LZ4 match offset {offset} (output={output.Count}).");
            }

            int matchLength = token & 0x0F;
            if (matchLength == 15)
            {
                while (i < n)
                {
                    byte b = source[i++];
                    matchLength += b;
                    if (b != 255)
                    {
                        break;
                    }
                }
            }

            matchLength += 4;
            if (output.Count + matchLength > maxOutputBytes)
            {
                throw new InvalidDataException("LZ4 decoded output exceeded maxOutputBytes.");
            }

            for (int m = 0; m < matchLength; m++)
            {
                output.Add(output[^offset]);
            }
        }

        return [.. output];
    }
}
