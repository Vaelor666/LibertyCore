using System.Text;

namespace LibertyCore.PacketLogger.Capture;

/// <summary>
/// Packet traffic direction relative to the proxied client.
/// </summary>
public enum TrafficDirection
{
    C2S,
    S2C
}

/// <summary>
/// Formats capture headers, printable ASCII preview columns, and 16-byte-wide hex dumps.
/// </summary>
public static class HexDumpFormatter
{
    private const int BytesPerLine = 16;

    public static string FormatChunkHeader(TrafficDirection direction, long elapsedMs, int byteCount) =>
        $"[{direction}] +{elapsedMs}ms ({byteCount} bytes)";

    public static string FormatFrameHeader(
        TrafficDirection direction,
        long elapsedMs,
        long frameNumber,
        uint opcode,
        int byteCount) =>
        $"[{direction}] +{elapsedMs}ms [FRAME #{frameNumber}] Opcode=0x{opcode:X8} ({opcode}) ({byteCount} bytes)";

    public static void WriteHexDump(TextWriter writer, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            writer.WriteLine("  <empty>");
            return;
        }

        bool useWideOffset = data.Length > 0xFFFF;
        var lineBuilder = new StringBuilder(96);

        for (int offset = 0; offset < data.Length; offset += BytesPerLine)
        {
            lineBuilder.Clear();
            int rowLength = Math.Min(BytesPerLine, data.Length - offset);

            lineBuilder.Append("  ");
            lineBuilder.Append(useWideOffset ? offset.ToString("X8") : offset.ToString("X4"));
            lineBuilder.Append("  ");

            for (int i = 0; i < BytesPerLine; i++)
            {
                if (i == 8)
                {
                    lineBuilder.Append(' ');
                }

                if (i < rowLength)
                {
                    byte b = data[offset + i];
                    lineBuilder.Append(GetHexUpper(b >> 4));
                    lineBuilder.Append(GetHexUpper(b & 0x0F));
                    lineBuilder.Append(' ');
                }
                else
                {
                    lineBuilder.Append("   ");
                }
            }

            lineBuilder.Append(" |");
            for (int i = 0; i < rowLength; i++)
            {
                byte b = data[offset + i];
                lineBuilder.Append(b is >= 0x20 and <= 0x7E ? (char)b : '.');
            }
            lineBuilder.Append('|');

            writer.WriteLine(lineBuilder.ToString());
        }
    }

    private static char GetHexUpper(int nibble) =>
        (char)(nibble < 10 ? '0' + nibble : 'A' + (nibble - 10));
}
