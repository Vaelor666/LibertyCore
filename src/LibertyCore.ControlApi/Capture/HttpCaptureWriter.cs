using System.Text;
using System.Threading.Channels;
using LibertyCore.ControlApi.Configuration;
using Microsoft.Extensions.Options;

namespace LibertyCore.ControlApi.Capture;

/// <summary>
/// Represents an HTTP request with no payload bytes.
/// </summary>
public sealed record EmptyRequestBody();

/// <summary>
/// Represents an HTTP request whose payload bytes were buffered for capture logging.
/// </summary>
public sealed record BufferedRequestBody(byte[] Bytes, bool Truncated);

/// <summary>
/// Closed C# 15 union for captured HTTP request body states.
/// </summary>
public union CapturedRequestBody(EmptyRequestBody, BufferedRequestBody);

/// <summary>
/// Snapshot of an incoming HTTP/HTTPS request queued for disk logging.
/// </summary>
public sealed record HttpCaptureEntry(
    DateTimeOffset Timestamp,
    string Scheme,
    string Protocol,
    string Method,
    string Host,
    string PathAndQuery,
    string RemoteEndPoint,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    CapturedRequestBody Body,
    int StatusCode,
    long ElapsedMs);

/// <summary>
/// Writes decrypted HTTP/HTTPS request logs asynchronously to captures/http_control_YYYYMMDD.log.
/// </summary>
public sealed class HttpCaptureWriter : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _capturesDirectory;
    private readonly Channel<HttpCaptureEntry> _channel;
    private readonly Task _drainTask;
    private readonly ILogger<HttpCaptureWriter> _logger;
    private bool _disposed;

    public HttpCaptureWriter(
        IOptions<ControlApiOptions> options,
        ILogger<HttpCaptureWriter> logger)
    {
        _logger = logger;
        _capturesDirectory = ControlApiOptions.ResolveCapturesDirectory(options.Value.CapturesDirectory);
        _channel = Channel.CreateUnbounded<HttpCaptureEntry>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _drainTask = Task.Run(ProcessEntriesAsync);
    }

    public string CapturesDirectory => _capturesDirectory;

    public void Enqueue(HttpCaptureEntry entry)
    {
        _channel.Writer.TryWrite(entry);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _channel.Writer.TryComplete();

        try
        {
            await _drainTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "HttpCaptureWriter drain task ended during shutdown.");
        }
    }

    private async Task ProcessEntriesAsync()
    {
        await foreach (HttpCaptureEntry entry in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                string logPath = Path.Combine(
                    _capturesDirectory,
                    $"http_control_{entry.Timestamp.LocalDateTime:yyyyMMdd}.log");

                string formatted = FormatEntry(entry);
                await File.AppendAllTextAsync(logPath, formatted, Utf8NoBom).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to append HTTP capture entry to {CapturesDirectory}.", _capturesDirectory);
            }
        }
    }

    private static string FormatEntry(HttpCaptureEntry entry)
    {
        var sb = new StringBuilder(1024);

        sb.AppendLine(
            $"[{entry.Timestamp.LocalDateTime:yyyy-MM-dd HH:mm:ss.fff}] {entry.Method} {entry.Scheme}://{entry.Host}{entry.PathAndQuery} ({entry.Protocol}) from {entry.RemoteEndPoint} -> HTTP {entry.StatusCode} (+{entry.ElapsedMs}ms)");

        sb.AppendLine("Headers:");
        if (entry.Headers.Count == 0)
        {
            sb.AppendLine("  <none>");
        }
        else
        {
            foreach (KeyValuePair<string, string> header in entry.Headers)
            {
                sb.AppendLine($"  {header.Key}: {header.Value}");
            }
        }

        string bodySection = entry.Body switch
        {
            EmptyRequestBody => "Body: <empty>",
            BufferedRequestBody buffered => FormatBody(buffered),
            null => "Body: <empty>"
        };
        sb.AppendLine(bodySection);
        sb.AppendLine(new string('-', 88));

        return sb.ToString();
    }

    private static string FormatBody(BufferedRequestBody buffered)
    {
        var sb = new StringBuilder(buffered.Bytes.Length * 4 + 128);
        string truncatedTag = buffered.Truncated ? " [TRUNCATED]" : string.Empty;
        sb.AppendLine($"Body ({buffered.Bytes.Length} bytes{truncatedTag}):");

        sb.AppendLine("  UTF-8:");
        string text = Utf8NoBom.GetString(buffered.Bytes);
        foreach (string line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            sb.AppendLine($"    {line}");
        }

        sb.AppendLine("  Hex:");
        WriteHexDump(sb, buffered.Bytes);
        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static void WriteHexDump(StringBuilder sb, ReadOnlySpan<byte> data)
    {
        const int bytesPerLine = 16;
        bool wideOffset = data.Length > 0xFFFF;

        for (int offset = 0; offset < data.Length; offset += bytesPerLine)
        {
            int rowLen = Math.Min(bytesPerLine, data.Length - offset);
            sb.Append("    ");
            sb.Append(wideOffset ? offset.ToString("X8") : offset.ToString("X4"));
            sb.Append("  ");

            for (int i = 0; i < bytesPerLine; i++)
            {
                if (i == 8)
                {
                    sb.Append(' ');
                }

                if (i < rowLen)
                {
                    byte b = data[offset + i];
                    sb.Append(GetHexUpper(b >> 4));
                    sb.Append(GetHexUpper(b & 0x0F));
                    sb.Append(' ');
                }
                else
                {
                    sb.Append("   ");
                }
            }

            sb.Append(" |");
            for (int i = 0; i < rowLen; i++)
            {
                byte b = data[offset + i];
                sb.Append(b is >= 0x20 and <= 0x7E ? (char)b : '.');
            }
            sb.AppendLine("|");
        }
    }

    private static char GetHexUpper(int nibble) =>
        (char)(nibble < 10 ? '0' + nibble : 'A' + (nibble - 10));
}
