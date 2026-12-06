using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using LibertyCore.PacketLogger.Configuration;
using LibertyCore.PacketLogger.Protocol;

namespace LibertyCore.PacketLogger.Capture;

/// <summary>
/// Captured network byte chunk queued for asynchronous formatting and disk logging.
/// </summary>
public sealed record ChunkCapturedEvent(TrafficDirection Direction, long ElapsedMs, byte[] Payload);

/// <summary>
/// Informational or diagnostic event recorded in the session capture file.
/// </summary>
public sealed record SessionNoteEvent(long ElapsedMs, string Message);

/// <summary>
/// Closed C# 15 union for capture writer channel events.
/// </summary>
public union CaptureEvent(ChunkCapturedEvent, SessionNoteEvent);

/// <summary>
/// Writes structured timestamped capture logs into captures/ asynchronously without blocking network I/O.
/// </summary>
public sealed class CaptureSessionWriter : IAsyncDisposable
{
    private readonly StreamWriter _writer;
    private readonly Channel<CaptureEvent> _channel;
    private readonly Task _drainTask;
    private readonly bool _isHttpRule;
    private readonly bool _redactCredentials;
    private readonly FrameSplitter? _c2sSplitter;
    private readonly FrameSplitter? _s2cSplitter;
    private readonly Stopwatch _sessionClock;
    private bool _disposed;

    private CaptureSessionWriter(
        string logFilePath,
        StreamWriter writer,
        ForwardingRule rule,
        ProxyConfig config,
        ProtocolHeaderSpec headerSpec,
        string clientEndPoint,
        Stopwatch sessionClock)
    {
        LogFilePath = logFilePath;
        _writer = writer;
        _sessionClock = sessionClock;
        _isHttpRule = rule.Protocol.StartsWith("http", StringComparison.OrdinalIgnoreCase);
        _redactCredentials = config.RedactCredentials;

        bool splitRequested = config.EnableFrameSplitter || rule.EnableFrameSplitter;
        if (splitRequested && headerSpec is VerifiedHeaderSpec verified)
        {
            _c2sSplitter = new FrameSplitter(verified, config.MaxFrameBytes);
            _s2cSplitter = new FrameSplitter(verified, config.MaxFrameBytes);
        }

        _channel = Channel.CreateUnbounded<CaptureEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        WriteSessionBanner(rule, config, headerSpec, splitRequested, clientEndPoint);
        _drainTask = Task.Run(ProcessEventsAsync);
    }

    public string LogFilePath { get; }

    public static CaptureSessionWriter Create(
        string capturesDirectory,
        ForwardingRule rule,
        ProxyConfig config,
        ProtocolHeaderSpec headerSpec,
        string clientEndPoint,
        Stopwatch sessionClock)
    {
        Directory.CreateDirectory(capturesDirectory);

        string protocolPrefix = SanitizeFileSegment(rule.Protocol, "tcp");
        DateTime now = DateTime.Now;
        string baseName = $"{protocolPrefix}_{rule.ListenPort}_{now:yyyyMMdd_HHmmss}";

        FileStream? stream = null;
        string selectedPath = string.Empty;

        for (int attempt = 0; attempt < 1000; attempt++)
        {
            string suffix = attempt == 0 ? string.Empty : $"_{attempt:D2}";
            string candidate = Path.Combine(capturesDirectory, $"{baseName}{suffix}.log");
            try
            {
                stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                selectedPath = candidate;
                break;
            }
            catch (IOException)
            {
                // Collision within the same second; retry with incrementing suffix.
            }
        }

        if (stream is null)
        {
            string fallback = Path.Combine(capturesDirectory, $"{baseName}_{Guid.NewGuid():N}.log");
            stream = new FileStream(fallback, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            selectedPath = fallback;
        }

        var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = false
        };

        return new CaptureSessionWriter(selectedPath, writer, rule, config, headerSpec, clientEndPoint, sessionClock);
    }

    public void EnqueueChunk(TrafficDirection direction, long elapsedMs, byte[] payloadSnapshot)
    {
        _channel.Writer.TryWrite(new ChunkCapturedEvent(direction, elapsedMs, payloadSnapshot));
    }

    public void EnqueueNote(long elapsedMs, string message)
    {
        _channel.Writer.TryWrite(new SessionNoteEvent(elapsedMs, message));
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
            Console.Error.WriteLine($"[Capture] Background log drain error: {ex.Message}");
        }

        FlushPartialSplitterBuffer(TrafficDirection.C2S, _c2sSplitter);
        FlushPartialSplitterBuffer(TrafficDirection.S2C, _s2cSplitter);

        _writer.WriteLine($"# Session closed at {DateTimeOffset.Now:O} (+{_sessionClock.ElapsedMilliseconds}ms)");
        await _writer.FlushAsync().ConfigureAwait(false);
        await _writer.DisposeAsync().ConfigureAwait(false);
    }

    private void WriteSessionBanner(
        ForwardingRule rule,
        ProxyConfig config,
        ProtocolHeaderSpec headerSpec,
        bool splitRequested,
        string clientEndPoint)
    {
        string splitterStatus = (splitRequested, headerSpec) switch
        {
            (false, _) => "Disabled",
            (true, VerifiedHeaderSpec verified) =>
                $"Enabled (HeaderSize={verified.HeaderSize}, Length@{verified.LengthOffset}:{verified.LengthSize}, Opcode@{verified.OpcodeOffset}:{verified.OpcodeSize}, Source={verified.Source})",
            (true, UnverifiedHeaderSpec unverified) =>
                $"Requested but inactive ({unverified.Reason})"
        };

        _writer.WriteLine($"# LibertyCore Capture Session");
        _writer.WriteLine($"# Rule:          {rule.Name} ({rule.Protocol})");
        _writer.WriteLine($"# Listen:        {rule.ListenAddress}:{rule.ListenPort}");
        _writer.WriteLine($"# Upstream:      {rule.UpstreamHost}:{rule.UpstreamPort}");
        _writer.WriteLine($"# Client:        {clientEndPoint}");
        _writer.WriteLine($"# Started:       {DateTimeOffset.Now:O}");
        _writer.WriteLine($"# Redaction:     {(config.RedactCredentials ? "Enabled (Authorization, Cookie, Set-Cookie, Proxy-Authorization)" : "Disabled (--no-redact)")}");
        _writer.WriteLine($"# FrameSplitter: {splitterStatus}");
        _writer.WriteLine(new string('-', 88));
        _writer.Flush();
    }

    private async Task ProcessEventsAsync()
    {
        await foreach (CaptureEvent evt in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            switch (evt)
            {
                case ChunkCapturedEvent chunk:
                    WriteChunk(chunk);
                    break;

                case SessionNoteEvent note:
                    _writer.WriteLine($"[NOTE] +{note.ElapsedMs}ms {note.Message}");
                    _writer.WriteLine();
                    break;
            }

            if (!_channel.Reader.TryPeek(out _))
            {
                await _writer.FlushAsync().ConfigureAwait(false);
            }
        }
    }

    private void WriteChunk(ChunkCapturedEvent chunk)
    {
        byte[] payload = HttpCredentialRedactor.RedactIfApplicable(
            chunk.Payload,
            _isHttpRule,
            _redactCredentials);

        FrameSplitter? splitter = chunk.Direction == TrafficDirection.C2S ? _c2sSplitter : _s2cSplitter;
        if (splitter is null)
        {
            _writer.WriteLine(HexDumpFormatter.FormatChunkHeader(chunk.Direction, chunk.ElapsedMs, payload.Length));
            HexDumpFormatter.WriteHexDump(_writer, payload);
            _writer.WriteLine();
            return;
        }

        var (frames, warning) = splitter.AppendAndExtract(payload);
        foreach (ExtractedFrame frame in frames)
        {
            _writer.WriteLine(HexDumpFormatter.FormatFrameHeader(
                chunk.Direction,
                chunk.ElapsedMs,
                frame.FrameNumber,
                frame.Opcode,
                frame.RawFrameBytes.Length));
            HexDumpFormatter.WriteHexDump(_writer, frame.RawFrameBytes);
            _writer.WriteLine();
        }

        if (warning is not null)
        {
            _writer.WriteLine($"[{chunk.Direction}] +{chunk.ElapsedMs}ms [FRAME-SPLITTER WARNING] {warning}");
            byte[] remaining = splitter.DrainPending();
            if (remaining.Length > 0)
            {
                _writer.WriteLine(HexDumpFormatter.FormatChunkHeader(chunk.Direction, chunk.ElapsedMs, remaining.Length));
                HexDumpFormatter.WriteHexDump(_writer, remaining);
                _writer.WriteLine();
            }
        }
    }

    private void FlushPartialSplitterBuffer(TrafficDirection direction, FrameSplitter? splitter)
    {
        if (splitter is null || !splitter.HasPendingBytes)
        {
            return;
        }

        byte[] remaining = splitter.DrainPending();
        _writer.WriteLine(
            $"[{direction}] +{_sessionClock.ElapsedMilliseconds}ms [PARTIAL FRAME AT EOF] ({remaining.Length} bytes)");
        HexDumpFormatter.WriteHexDump(_writer, remaining);
        _writer.WriteLine();
    }

    private static string SanitizeFileSegment(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var sb = new StringBuilder(value.Length);
        foreach (char ch in value.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_')
            {
                sb.Append(ch);
            }
        }

        return sb.Length > 0 ? sb.ToString() : fallback;
    }
}
