using System.Buffers.Binary;
using LibertyCore.Shared.Packets;
using LibertyCore.Shared.World;

namespace LibertyCore.World.Tests;

public enum PacketDirection
{
    C2S,
    S2C
}

public sealed record CapturedWorldFrame(
    int SequenceIndex,
    PacketDirection Direction,
    bool FromLz4Batch,
    uint Opcode,
    byte[] Payload,
    double TimestampMs = 0.0);

/// <summary>
/// Pure-managed PCAPNG parser + TCP stream reassembler for Throne and Liberty port 11000 captures
/// ([uint32 TotalLength ^ 0xB06C4A01][uint32 Opcode][Payload] + S2C 0x12343987 LZ4 blocks).
/// </summary>
public static class PcapNgWorldStreamReader
{
    private const uint ShbType = 0x0A0D0D0A;
    private const uint EbpType = 0x00000006;

    public static IReadOnlyList<CapturedWorldFrame> ReadPort11000Frames(string pcapNgPath, ushort targetPort = 11000)
    {
        byte[] file = File.ReadAllBytes(pcapNgPath);
        int pos = 0;

        var c2sStream = new TcpStreamAssembler();
        var s2cStream = new TcpStreamAssembler();
        var frames = new List<CapturedWorldFrame>(4096);
        int seqIndex = 0;

        while (pos + 12 <= file.Length)
        {
            uint blockType = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos));
            uint blockLen = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos + 4));
            if (blockLen < 12 || pos + blockLen > file.Length)
            {
                break;
            }

            if (blockType == EbpType && blockLen >= 32)
            {
                uint tsHigh = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos + 12));
                uint tsLow = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos + 16));
                ulong tsMicros = ((ulong)tsHigh << 32) | tsLow;
                double tsMs = tsMicros / 1000.0;
                int capLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos + 20));
                int pktStart = pos + 28;
                if (pktStart + capLen <= pos + blockLen - 4)
                {
                    ReadOnlySpan<byte> eth = file.AsSpan(pktStart, capLen);
                    if (TryExtractTcpPayload(eth, targetPort, out PacketDirection dir, out uint tcpSeq, out ReadOnlySpan<byte> tcpPayload))
                    {
                        TcpStreamAssembler assembler = dir == PacketDirection.C2S ? c2sStream : s2cStream;
                        assembler.Append(tcpSeq, tcpPayload);
                        DrainFrames(assembler, dir, frames, ref seqIndex, tsMs);
                    }
                }
            }
            else if (blockType == ShbType)
            {
                // Section Header Block — continue.
            }

            pos += (int)blockLen;
        }

        return frames;
    }

    public static IReadOnlyList<RawPacketFrame> UnpackOutboundFrames(IEnumerable<RawPacketFrame> outbound)
    {
        var result = new List<RawPacketFrame>();
        foreach (RawPacketFrame frame in outbound)
        {
            if (frame.Opcode == WorldOpcodes.Lz4BatchS2C)
            {
                byte[] unpacked = Lz4BlockCodec.DecodeBlock(frame.Payload.Span);
                int cursor = 0;
                while (cursor + GateFrameCodec.HeaderSize <= unpacked.Length)
                {
                    uint maskedLen = BinaryPrimitives.ReadUInt32LittleEndian(unpacked.AsSpan(cursor));
                    int totalLen = (int)(maskedLen ^ 0xB06C4A01u);
                    if (totalLen < GateFrameCodec.HeaderSize || cursor + totalLen > unpacked.Length)
                    {
                        break;
                    }

                    uint subOp = BinaryPrimitives.ReadUInt32LittleEndian(unpacked.AsSpan(cursor + 4));
                    byte[] subPayload = unpacked.AsSpan(cursor + GateFrameCodec.HeaderSize, totalLen - GateFrameCodec.HeaderSize).ToArray();
                    result.Add(new RawPacketFrame(subOp, subPayload));
                    cursor += totalLen;
                }
            }
            else
            {
                result.Add(frame);
            }
        }

        return result;
    }

    private static void DrainFrames(
        TcpStreamAssembler assembler,
        PacketDirection dir,
        List<CapturedWorldFrame> output,
        ref int seqIndex,
        double timestampMs)
    {
        while (assembler.TryDequeueFrame(out uint opcode, out byte[] payload))
        {
            if (dir == PacketDirection.S2C && opcode == WorldOpcodes.Lz4BatchS2C)
            {
                byte[] unpacked = Lz4BlockCodec.DecodeBlock(payload);
                int cursor = 0;
                while (cursor + GateFrameCodec.HeaderSize <= unpacked.Length)
                {
                    uint maskedLen = BinaryPrimitives.ReadUInt32LittleEndian(unpacked.AsSpan(cursor));
                    int totalLen = (int)(maskedLen ^ 0xB06C4A01u);
                    if (totalLen < GateFrameCodec.HeaderSize || cursor + totalLen > unpacked.Length)
                    {
                        break;
                    }

                    uint subOp = BinaryPrimitives.ReadUInt32LittleEndian(unpacked.AsSpan(cursor + 4));
                    byte[] subPayload = unpacked.AsSpan(cursor + GateFrameCodec.HeaderSize, totalLen - GateFrameCodec.HeaderSize).ToArray();
                    output.Add(new CapturedWorldFrame(seqIndex++, dir, true, subOp, subPayload, timestampMs));
                    cursor += totalLen;
                }
            }
            else
            {
                output.Add(new CapturedWorldFrame(seqIndex++, dir, false, opcode, payload, timestampMs));
            }
        }
    }

    private static bool TryExtractTcpPayload(
        ReadOnlySpan<byte> eth,
        ushort targetPort,
        out PacketDirection direction,
        out uint tcpSeq,
        out ReadOnlySpan<byte> payload)
    {
        direction = default;
        tcpSeq = 0;
        payload = default;

        if (eth.Length < 14 + 20)
        {
            return false;
        }

        ushort etherType = BinaryPrimitives.ReadUInt16BigEndian(eth.Slice(12, 2));
        int ipOffset = 14;
        if (etherType == 0x8100 && eth.Length >= 18 + 20)
        {
            etherType = BinaryPrimitives.ReadUInt16BigEndian(eth.Slice(16, 2));
            ipOffset = 18;
        }

        if (etherType != 0x0800)
        {
            return false;
        }

        byte verIhl = eth[ipOffset];
        if ((verIhl >> 4) != 4)
        {
            return false;
        }

        int ipHeaderLen = (verIhl & 0x0F) * 4;
        int ipTotalLen = BinaryPrimitives.ReadUInt16BigEndian(eth.Slice(ipOffset + 2, 2));
        byte proto = eth[ipOffset + 9];
        if (proto != 6 || ipOffset + ipHeaderLen + 20 > eth.Length)
        {
            return false;
        }

        int tcpOffset = ipOffset + ipHeaderLen;
        ushort srcPort = BinaryPrimitives.ReadUInt16BigEndian(eth.Slice(tcpOffset, 2));
        ushort dstPort = BinaryPrimitives.ReadUInt16BigEndian(eth.Slice(tcpOffset + 2, 2));
        if (srcPort != targetPort && dstPort != targetPort)
        {
            return false;
        }

        direction = dstPort == targetPort ? PacketDirection.C2S : PacketDirection.S2C;
        tcpSeq = BinaryPrimitives.ReadUInt32BigEndian(eth.Slice(tcpOffset + 4, 4));
        int tcpHeaderLen = ((eth[tcpOffset + 12] >> 4) & 0x0F) * 4;
        int payloadStart = tcpOffset + tcpHeaderLen;
        int ipEnd = Math.Min(eth.Length, ipOffset + ipTotalLen);
        if (payloadStart >= ipEnd)
        {
            return false;
        }

        payload = eth.Slice(payloadStart, ipEnd - payloadStart);
        return payload.Length > 0;
    }

    private sealed class TcpStreamAssembler
    {
        private readonly SortedDictionary<uint, byte[]> _pending = new();
        private readonly List<byte> _buffer = new(65536);
        private bool _initialized;
        private uint _nextSeq;

        public void Append(uint seq, ReadOnlySpan<byte> data)
        {
            if (data.Length == 0)
            {
                return;
            }

            if (!_initialized)
            {
                _initialized = true;
                _nextSeq = seq;
            }

            int delta = unchecked((int)(seq - _nextSeq));
            if (delta < 0)
            {
                int overlap = -delta;
                if (overlap >= data.Length)
                {
                    return; // Retransmit
                }

                data = data.Slice(overlap);
                seq = _nextSeq;
                delta = 0;
            }

            if (delta == 0)
            {
                foreach (byte b in data)
                {
                    _buffer.Add(b);
                }

                _nextSeq = unchecked(_nextSeq + (uint)data.Length);
                FlushPending();
            }
            else if (!_pending.ContainsKey(seq) || _pending[seq].Length < data.Length)
            {
                _pending[seq] = data.ToArray();
            }
        }

        public bool TryDequeueFrame(out uint opcode, out byte[] payload)
        {
            opcode = 0;
            payload = [];
            if (_buffer.Count < GateFrameCodec.HeaderSize)
            {
                return false;
            }

            byte[] header = [_buffer[0], _buffer[1], _buffer[2], _buffer[3], _buffer[4], _buffer[5], _buffer[6], _buffer[7]];
            uint maskedLen = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
            int totalLen = (int)(maskedLen ^ 0xB06C4A01u);
            if (totalLen < GateFrameCodec.HeaderSize || totalLen > 4 * 1024 * 1024)
            {
                return false;
            }

            if (_buffer.Count < totalLen)
            {
                return false;
            }

            opcode = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            payload = _buffer.GetRange(GateFrameCodec.HeaderSize, totalLen - GateFrameCodec.HeaderSize).ToArray();
            _buffer.RemoveRange(0, totalLen);
            return true;
        }

        private void FlushPending()
        {
            while (_pending.Count > 0)
            {
                uint firstSeq = _pending.Keys.First();
                int delta = unchecked((int)(firstSeq - _nextSeq));
                if (delta > 0)
                {
                    break;
                }

                byte[] seg = _pending[firstSeq];
                _pending.Remove(firstSeq);

                int skip = delta < 0 ? -delta : 0;
                if (skip >= seg.Length)
                {
                    continue;
                }

                for (int i = skip; i < seg.Length; i++)
                {
                    _buffer.Add(seg[i]);
                }

                _nextSeq = unchecked(_nextSeq + (uint)(seg.Length - skip));
            }
        }
    }
}
