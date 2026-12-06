using System.Buffers.Binary;
using System.Globalization;
using LibertyCore.PacketLogger.Configuration;

namespace LibertyCore.PacketLogger.Protocol;

/// <summary>
/// Verified packet header layout used by the toggleable frame-splitter.
/// </summary>
public sealed record VerifiedHeaderSpec(
    int HeaderSize,
    int LengthOffset,
    int LengthSize,
    bool LengthLittleEndian,
    int OpcodeOffset,
    int OpcodeSize,
    bool OpcodeLittleEndian,
    bool LengthIncludesHeader,
    string Source);

/// <summary>
/// Indicates no verified packet header framing layout is available yet.
/// </summary>
public sealed record UnverifiedHeaderSpec(string Reason);

/// <summary>
/// Closed C# 15 union for packet header layout resolution.
/// </summary>
public union ProtocolHeaderSpec(VerifiedHeaderSpec, UnverifiedHeaderSpec);

/// <summary>
/// Extracted single packet frame from a TCP byte stream.
/// </summary>
public readonly record struct ExtractedFrame(long FrameNumber, uint Opcode, byte[] RawFrameBytes);

/// <summary>
/// Resolves packet header length/opcode offsets from docs/PROTOCOL.md or explicit config overrides.
/// </summary>
public static class ProtocolSpecParser
{
    public static ProtocolHeaderSpec Resolve(string protocolDocPath, FrameHeaderOverride? configOverride)
    {
        if (configOverride is not null)
        {
            if (TryValidateSpec(
                configOverride.HeaderSize,
                configOverride.LengthOffset,
                configOverride.LengthSize,
                configOverride.OpcodeOffset,
                configOverride.OpcodeSize,
                out string? validationError))
            {
                return new VerifiedHeaderSpec(
                    configOverride.HeaderSize,
                    configOverride.LengthOffset,
                    configOverride.LengthSize,
                    configOverride.LengthLittleEndian,
                    configOverride.OpcodeOffset,
                    configOverride.OpcodeSize,
                    configOverride.OpcodeLittleEndian,
                    configOverride.LengthIncludesHeader,
                    "appsettings.json (FrameHeaderOverride)");
            }

            return new UnverifiedHeaderSpec($"Invalid FrameHeaderOverride: {validationError}");
        }

        if (!File.Exists(protocolDocPath))
        {
            return new UnverifiedHeaderSpec($"Protocol specification file not found at '{protocolDocPath}'.");
        }

        return ParseMarkdownSpec(File.ReadAllLines(protocolDocPath), protocolDocPath);
    }

    private static ProtocolHeaderSpec ParseMarkdownSpec(string[] lines, string sourcePath)
    {
        bool inFramingSection = false;
        bool seenTableHeader = false;
        ParsedField? lengthField = null;
        ParsedField? opcodeField = null;
        int maxHeaderEnd = 0;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (inFramingSection)
                {
                    break;
                }

                inFramingSection = line.Equals("## Packet Header Framing", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inFramingSection || !line.StartsWith('|'))
            {
                continue;
            }

            string[] cells = SplitMarkdownRow(line);
            if (cells.Length < 6)
            {
                continue;
            }

            if (!seenTableHeader)
            {
                seenTableHeader = true;
                continue;
            }

            // Skip separator row (| :--- | :--- | ...)
            if (cells[0].StartsWith(':'))
            {
                continue;
            }

            string offsetText = CleanCell(cells[0]);
            string sizeText = CleanCell(cells[1]);
            string fieldName = CleanCell(cells[2]);
            string endiannessText = CleanCell(cells[3]);
            string description = CleanCell(cells[4]);
            string status = CleanCell(cells[5]);

            if (IsUnverified(offsetText) || IsUnverified(sizeText) || IsUnverified(endiannessText) || IsUnverified(status))
            {
                continue;
            }

            if (!TryParseInt(offsetText, out int offset) || !TryParseInt(sizeText, out int size))
            {
                continue;
            }

            if (size is not (2 or 4))
            {
                continue;
            }

            if (!TryParseEndianness(endiannessText, out bool littleEndian))
            {
                continue;
            }

            maxHeaderEnd = Math.Max(maxHeaderEnd, offset + size);

            if (fieldName.Contains("Length", StringComparison.OrdinalIgnoreCase))
            {
                bool includesHeader = description.Contains("total", StringComparison.OrdinalIgnoreCase)
                    || description.Contains("includes header", StringComparison.OrdinalIgnoreCase);
                lengthField = new ParsedField(offset, size, littleEndian, includesHeader);
            }
            else if (fieldName.Contains("Opcode", StringComparison.OrdinalIgnoreCase))
            {
                opcodeField = new ParsedField(offset, size, littleEndian, false);
            }
        }

        if (lengthField is null || opcodeField is null)
        {
            return new UnverifiedHeaderSpec(
                "docs/PROTOCOL.md Packet Header Framing table contains TBD/unverified length or opcode offsets.");
        }

        if (!TryValidateSpec(
            maxHeaderEnd,
            lengthField.Offset,
            lengthField.Size,
            opcodeField.Offset,
            opcodeField.Size,
            out string? error))
        {
            return new UnverifiedHeaderSpec($"Invalid framing table in docs/PROTOCOL.md: {error}");
        }

        return new VerifiedHeaderSpec(
            maxHeaderEnd,
            lengthField.Offset,
            lengthField.Size,
            lengthField.LittleEndian,
            opcodeField.Offset,
            opcodeField.Size,
            opcodeField.LittleEndian,
            lengthField.IncludesHeader,
            sourcePath);
    }

    private static string[] SplitMarkdownRow(string line) =>
        line.Trim('|').Split('|');

    private static string CleanCell(string cell) =>
        cell.Trim().Trim('`').Trim();

    private static bool IsUnverified(string text) =>
        string.IsNullOrWhiteSpace(text)
        || text.Contains("TBD", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Unverified", StringComparison.OrdinalIgnoreCase)
        || text.Equals("Variable", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseInt(string text, out int value)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseEndianness(string text, out bool littleEndian)
    {
        if (text.Contains("Little", StringComparison.OrdinalIgnoreCase)
            || text.Equals("LE", StringComparison.OrdinalIgnoreCase))
        {
            littleEndian = true;
            return true;
        }

        if (text.Contains("Big", StringComparison.OrdinalIgnoreCase)
            || text.Equals("BE", StringComparison.OrdinalIgnoreCase))
        {
            littleEndian = false;
            return true;
        }

        littleEndian = true;
        return false;
    }

    private static bool TryValidateSpec(
        int headerSize,
        int lengthOffset,
        int lengthSize,
        int opcodeOffset,
        int opcodeSize,
        out string? error)
    {
        if (lengthSize is not (2 or 4))
        {
            error = $"LengthSize must be 2 or 4 (got {lengthSize}).";
            return false;
        }

        if (opcodeSize is not (2 or 4))
        {
            error = $"OpcodeSize must be 2 or 4 (got {opcodeSize}).";
            return false;
        }

        if (lengthOffset < 0 || opcodeOffset < 0)
        {
            error = "Offsets must be non-negative.";
            return false;
        }

        int minHeaderSize = Math.Max(lengthOffset + lengthSize, opcodeOffset + opcodeSize);
        if (headerSize < minHeaderSize)
        {
            error = $"HeaderSize ({headerSize}) must be at least {minHeaderSize}.";
            return false;
        }

        error = null;
        return true;
    }

    private sealed record ParsedField(int Offset, int Size, bool LittleEndian, bool IncludesHeader);
}

/// <summary>
/// Stateful per-direction frame splitter driven by a <see cref="VerifiedHeaderSpec"/>.
/// </summary>
public sealed class FrameSplitter(VerifiedHeaderSpec spec, int maxFrameBytes)
{
    private readonly List<byte> _buffer = [];
    private long _frameCounter;

    public bool HasPendingBytes => _buffer.Count > 0;

    public (List<ExtractedFrame> Frames, string? Warning) AppendAndExtract(ReadOnlySpan<byte> chunk)
    {
        if (!chunk.IsEmpty)
        {
            _buffer.AddRange(chunk);
        }

        var frames = new List<ExtractedFrame>();
        Span<byte> header = stackalloc byte[spec.HeaderSize];

        while (_buffer.Count >= spec.HeaderSize)
        {
            for (int i = 0; i < spec.HeaderSize; i++)
            {
                header[i] = _buffer[i];
            }

            uint declaredLength = ReadUnsigned(header.Slice(spec.LengthOffset, spec.LengthSize), spec.LengthLittleEndian);
            uint opcode = ReadUnsigned(header.Slice(spec.OpcodeOffset, spec.OpcodeSize), spec.OpcodeLittleEndian);

            int totalFrameLength;
            if (spec.LengthIncludesHeader)
            {
                if (declaredLength < (uint)spec.HeaderSize)
                {
                    return (frames, $"Invalid frame length {declaredLength} < header size {spec.HeaderSize}; flushing raw buffer.");
                }

                totalFrameLength = (int)Math.Min(declaredLength, int.MaxValue);
            }
            else
            {
                long computed = spec.HeaderSize + (long)declaredLength;
                totalFrameLength = computed > int.MaxValue ? int.MaxValue : (int)computed;
            }

            if (totalFrameLength > maxFrameBytes)
            {
                return (frames, $"Frame length {totalFrameLength} exceeds MaxFrameBytes ({maxFrameBytes}); flushing raw buffer.");
            }

            if (_buffer.Count < totalFrameLength)
            {
                break;
            }

            byte[] frameBytes = _buffer.GetRange(0, totalFrameLength).ToArray();
            _buffer.RemoveRange(0, totalFrameLength);
            _frameCounter++;
            frames.Add(new ExtractedFrame(_frameCounter, opcode, frameBytes));
        }

        return (frames, null);
    }

    public byte[] DrainPending()
    {
        if (_buffer.Count == 0)
        {
            return [];
        }

        byte[] remaining = _buffer.ToArray();
        _buffer.Clear();
        return remaining;
    }

    private static uint ReadUnsigned(ReadOnlySpan<byte> slice, bool littleEndian) => slice.Length switch
    {
        2 => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(slice) : BinaryPrimitives.ReadUInt16BigEndian(slice),
        4 => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(slice) : BinaryPrimitives.ReadUInt32BigEndian(slice),
        _ => 0
    };
}
