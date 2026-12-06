using System.Text;

namespace LibertyCore.PacketLogger.Capture;

/// <summary>
/// Masks sensitive HTTP headers (Authorization, Cookie, Set-Cookie, Proxy-Authorization)
/// in captured log snapshots before formatting hex dumps or ASCII previews.
/// </summary>
public static class HttpCredentialRedactor
{
    private static readonly byte[] RedactedValueBytes = "[REDACTED]"u8.ToArray();

    private static readonly string[] SensitiveHeaders =
    [
        "Authorization:",
        "Cookie:",
        "Set-Cookie:",
        "Proxy-Authorization:"
    ];

    private static readonly string[] HttpStartPrefixes =
    [
        "HTTP/",
        "GET ",
        "POST ",
        "PUT ",
        "DELETE ",
        "PATCH ",
        "HEAD ",
        "OPTIONS ",
        "CONNECT ",
        "TRACE "
    ];

    public static byte[] RedactIfApplicable(byte[] data, bool isHttpRule, bool redactEnabled)
    {
        if (!redactEnabled || data.Length == 0)
        {
            return data;
        }

        if (!isHttpRule && !LooksLikeHttpMessage(data))
        {
            return data;
        }

        if (isHttpRule && !LooksLikeHttpHeaderBlock(data))
        {
            return data;
        }

        using var output = new MemoryStream(data.Length);
        bool inHeaders = true;
        bool modified = false;
        int pos = 0;

        while (pos < data.Length)
        {
            int lineStart = pos;
            int lineEnd = Array.IndexOf(data, (byte)'\n', lineStart);
            int nextPos;
            int contentEnd;

            if (lineEnd >= 0)
            {
                nextPos = lineEnd + 1;
                contentEnd = (lineEnd > lineStart && data[lineEnd - 1] == (byte)'\r')
                    ? lineEnd - 1
                    : lineEnd;
            }
            else
            {
                nextPos = data.Length;
                contentEnd = data.Length;
            }

            ReadOnlySpan<byte> lineContent = data.AsSpan(lineStart, contentEnd - lineStart);
            ReadOnlySpan<byte> lineEnding = data.AsSpan(contentEnd, nextPos - contentEnd);

            if (lineContent.IsEmpty)
            {
                inHeaders = false;
                output.Write(data.AsSpan(lineStart, nextPos - lineStart));
                pos = nextPos;
                continue;
            }

            if (!inHeaders && StartsWithHttpPrefix(lineContent))
            {
                inHeaders = true;
            }

            if (inHeaders && TryMatchSensitiveHeader(lineContent, out int headerPrefixLength))
            {
                output.Write(lineContent.Slice(0, headerPrefixLength));
                if (headerPrefixLength < lineContent.Length && lineContent[headerPrefixLength] == (byte)' ')
                {
                    output.WriteByte((byte)' ');
                }

                output.Write(RedactedValueBytes);
                output.Write(lineEnding);
                modified = true;
            }
            else
            {
                output.Write(data.AsSpan(lineStart, nextPos - lineStart));
            }

            pos = nextPos;
        }

        return modified ? output.ToArray() : data;
    }

    private static bool LooksLikeHttpMessage(ReadOnlySpan<byte> data) =>
        StartsWithHttpPrefix(data);

    private static bool LooksLikeHttpHeaderBlock(ReadOnlySpan<byte> data)
    {
        if (StartsWithHttpPrefix(data))
        {
            return true;
        }

        // Handle HTTP headers spanning a subsequent chunk only when the start of the chunk is printable ASCII.
        int inspectLength = Math.Min(data.Length, 64);
        for (int i = 0; i < inspectLength; i++)
        {
            byte b = data[i];
            if (b is not (>= 0x20 and <= 0x7E or (byte)'\r' or (byte)'\n' or (byte)'\t'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsWithHttpPrefix(ReadOnlySpan<byte> line)
    {
        foreach (string prefix in HttpStartPrefixes)
        {
            if (line.Length >= prefix.Length && AsciiEqualsIgnoreCase(line.Slice(0, prefix.Length), prefix))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryMatchSensitiveHeader(ReadOnlySpan<byte> line, out int headerPrefixLength)
    {
        foreach (string header in SensitiveHeaders)
        {
            if (line.Length >= header.Length && AsciiEqualsIgnoreCase(line.Slice(0, header.Length), header))
            {
                headerPrefixLength = header.Length;
                return true;
            }
        }

        headerPrefixLength = 0;
        return false;
    }

    private static bool AsciiEqualsIgnoreCase(ReadOnlySpan<byte> bytes, string asciiLiteral)
    {
        if (bytes.Length != asciiLiteral.Length)
        {
            return false;
        }

        Span<byte> stackChars = stackalloc byte[32];
        Encoding.ASCII.GetBytes(asciiLiteral.AsSpan(), stackChars);
        for (int i = 0; i < bytes.Length; i++)
        {
            byte a = ToLowerAscii(bytes[i]);
            byte b = ToLowerAscii(stackChars[i]);
            if (a != b)
            {
                return false;
            }
        }

        return true;
    }

    private static byte ToLowerAscii(byte value) =>
        value is >= (byte)'A' and <= (byte)'Z' ? (byte)(value + 32) : value;
}
