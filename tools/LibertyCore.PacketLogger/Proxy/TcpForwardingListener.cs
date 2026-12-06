using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using LibertyCore.PacketLogger.Capture;
using LibertyCore.PacketLogger.Configuration;
using LibertyCore.PacketLogger.Protocol;

namespace LibertyCore.PacketLogger.Proxy;

/// <summary>
/// Bidirectional TCP forwarding listener using <see cref="TcpListener"/> and <see cref="System.IO.Pipelines"/>.
/// </summary>
public sealed class TcpForwardingListener(
    ForwardingRule rule,
    ProxyConfig config,
    string capturesDirectory,
    ProtocolHeaderSpec headerSpec)
{
    private readonly ConcurrentDictionary<Guid, Task> _activeSessions = new();
    private TcpListener? _listener;

    public void Stop()
    {
        TcpListener? listener = Interlocked.Exchange(ref _listener, null);
        if (listener is null)
        {
            return;
        }

        try
        {
            listener.Stop();
        }
        catch
        {
            // Ignore listener stop errors during shutdown.
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(rule.ListenAddress, out IPAddress? listenIp))
        {
            Console.Error.WriteLine($"[{rule.Name}] Invalid ListenAddress '{rule.ListenAddress}'. Skipping rule.");
            return;
        }

        var listener = new TcpListener(listenIp, rule.ListenPort);
        listener.ExclusiveAddressUse = false;
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener = listener;
        listener.Start();

        using CancellationTokenRegistration stopRegistration = cancellationToken.Register(Stop);

        Console.WriteLine(
            $"[{rule.Name}] Listening on {listenIp}:{rule.ListenPort} -> {rule.UpstreamHost}:{rule.UpstreamPort} ({rule.Protocol})");

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (SocketException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[{rule.Name}] Accept error: {ex.Message}");
                    continue;
                }

                Guid sessionId = Guid.NewGuid();
                Task sessionTask = RunSessionTrackedAsync(client, sessionId, cancellationToken);
                _activeSessions.TryAdd(sessionId, sessionTask);
            }
        }
        finally
        {
            Stop();

            if (!_activeSessions.IsEmpty)
            {
                try
                {
                    await Task.WhenAll(_activeSessions.Values).ConfigureAwait(false);
                }
                catch
                {
                    // Individual session errors are already logged.
                }
            }
        }
    }

    private async Task RunSessionTrackedAsync(TcpClient client, Guid sessionId, CancellationToken cancellationToken)
    {
        try
        {
            await HandleConnectionAsync(client, sessionId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _activeSessions.TryRemove(sessionId, out _);
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, Guid sessionId, CancellationToken cancellationToken)
    {
        using TcpClient clientDisposable = client;
        client.NoDelay = true;

        string clientEndPoint = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        var sessionClock = Stopwatch.StartNew();
        await using CaptureSessionWriter captureWriter = CaptureSessionWriter.Create(
            capturesDirectory,
            rule,
            config,
            headerSpec,
            clientEndPoint,
            sessionClock);

        using var upstream = new TcpClient();
        upstream.NoDelay = true;

        try
        {
            await upstream.ConnectAsync(rule.UpstreamHost, rule.UpstreamPort, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            string message =
                $"[{rule.Name}] Session {sessionId:N} ({clientEndPoint}) failed to connect upstream {rule.UpstreamHost}:{rule.UpstreamPort}: {ex.Message}";
            Console.Error.WriteLine(message);
            captureWriter.EnqueueNote(sessionClock.ElapsedMilliseconds, message);
            return;
        }

        Console.WriteLine(
            $"[{rule.Name}] Session {sessionId:N} connected ({clientEndPoint}) -> {Path.GetFileName(captureWriter.LogFilePath)}");

        NetworkStream clientStream = client.GetStream();
        NetworkStream upstreamStream = upstream.GetStream();

        PipeReader clientReader = PipeReader.Create(clientStream, new StreamPipeReaderOptions(leaveOpen: true));
        PipeWriter clientWriter = PipeWriter.Create(clientStream, new StreamPipeWriterOptions(leaveOpen: true));
        PipeReader upstreamReader = PipeReader.Create(upstreamStream, new StreamPipeReaderOptions(leaveOpen: true));
        PipeWriter upstreamWriter = PipeWriter.Create(upstreamStream, new StreamPipeWriterOptions(leaveOpen: true));

        Task c2sTask = ForwardDirectionAsync(
            clientReader,
            upstreamWriter,
            upstream.Client,
            TrafficDirection.C2S,
            captureWriter,
            sessionClock,
            cancellationToken);

        Task s2cTask = ForwardDirectionAsync(
            upstreamReader,
            clientWriter,
            client.Client,
            TrafficDirection.S2C,
            captureWriter,
            sessionClock,
            cancellationToken);

        await Task.WhenAll(c2sTask, s2cTask).ConfigureAwait(false);
        Console.WriteLine($"[{rule.Name}] Session {sessionId:N} closed (+{sessionClock.ElapsedMilliseconds}ms).");
    }

    private async Task ForwardDirectionAsync(
        PipeReader reader,
        PipeWriter writer,
        Socket destinationSocket,
        TrafficDirection direction,
        CaptureSessionWriter captureWriter,
        Stopwatch sessionClock,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = result.Buffer;

                if (!buffer.IsEmpty)
                {
                    if (buffer.IsSingleSegment)
                    {
                        writer.Write(buffer.FirstSpan);
                    }
                    else
                    {
                        foreach (ReadOnlyMemory<byte> segment in buffer)
                        {
                            writer.Write(segment.Span);
                        }
                    }

                    await writer.FlushAsync(cancellationToken).ConfigureAwait(false);

                    byte[] snapshot = buffer.ToArray();
                    captureWriter.EnqueueChunk(direction, sessionClock.ElapsedMilliseconds, snapshot);
                }

                reader.AdvanceTo(buffer.End);

                if (result.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Clean shutdown.
        }
        catch (IOException ex)
        {
            captureWriter.EnqueueNote(sessionClock.ElapsedMilliseconds, $"{direction} stream ended: {ex.Message}");
        }
        catch (SocketException ex)
        {
            captureWriter.EnqueueNote(sessionClock.ElapsedMilliseconds, $"{direction} socket closed: {ex.Message}");
        }
        catch (Exception ex)
        {
            captureWriter.EnqueueNote(sessionClock.ElapsedMilliseconds, $"{direction} error: {ex.Message}");
        }
        finally
        {
            try
            {
                destinationSocket.Shutdown(SocketShutdown.Send);
            }
            catch
            {
                // Destination socket may already be closed.
            }

            await reader.CompleteAsync().ConfigureAwait(false);
            await writer.CompleteAsync().ConfigureAwait(false);
        }
    }
}
