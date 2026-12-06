using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Google.Protobuf;
using LibertyCore.Gateway.Configuration;
using LibertyCore.Shared.Ipc;
using LibertyCore.Shared.Packets;
using LibertyCore.Shared.Protocol;
using LibertyCore.Shared.World;
using Microsoft.Extensions.Options;

namespace LibertyCore.Gateway.Networking;

/// <summary>
/// High-performance TCP socket gateway using <see cref="System.IO.Pipelines"/>.
/// </summary>
public sealed class TcpGatewayService(
    ILogger<TcpGatewayService> logger,
    IOptions<GatewayOptions> options,
    PacketRouter router,
    WorldCommandChannel worldCommandChannel) : BackgroundService
{
    private const int MaxRawHexDumpBytes = 4096;

    // Verified in captures/tcp_10000_20261205_182721.log as GateHeartbeat (0x1234F65D, total frame length 8 ^ 0xB06C4A01).
    private static readonly byte[] VerifiedGatePreamble = [0x09, 0x4A, 0x6C, 0xB0, 0x5D, 0xF6, 0x34, 0x12];

    private readonly GatewayOptions _options = options.Value;
    private readonly ConcurrentDictionary<Guid, Task> _activeClients = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IPAddress.TryParse(_options.BindAddress, out var bindIp))
        {
            logger.LogError("Invalid Gateway BindAddress '{BindAddress}'.", _options.BindAddress);
            return;
        }

        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(bindIp, _options.Port));
        listener.Listen();

        logger.LogInformation(
            "LibertyCore.Gateway listening on {Address}:{Port} (RawCaptureMode={RawCaptureMode})",
            bindIp,
            _options.Port,
            _options.RawCaptureMode);

        using var cancellationRegistration = stoppingToken.Register(() =>
        {
            try
            {
                listener.Close();
            }
            catch
            {
                // Ignore socket close errors during shutdown.
            }
        });

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                Socket clientSocket;
                try
                {
                    clientSocket = await listener.AcceptAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (SocketException ex) when (stoppingToken.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Gateway listener closed during shutdown.");
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Error accepting incoming TCP client connection.");
                    continue;
                }

                clientSocket.NoDelay = true;
                var sessionId = Guid.NewGuid();
                Task clientTask = RunClientTrackedAsync(clientSocket, sessionId, stoppingToken);
                _activeClients.TryAdd(sessionId, clientTask);
            }
        }
        finally
        {
            if (!_activeClients.IsEmpty)
            {
                try
                {
                    await Task.WhenAll(_activeClients.Values);
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Client connection task ended with exception during shutdown.");
                }
            }

            logger.LogInformation("LibertyCore.Gateway stopped.");
        }
    }

    private async Task RunClientTrackedAsync(Socket socket, Guid sessionId, CancellationToken stoppingToken)
    {
        try
        {
            await HandleClientAsync(socket, sessionId, stoppingToken);
        }
        finally
        {
            _activeClients.TryRemove(sessionId, out _);
        }
    }

    private async Task HandleClientAsync(Socket socket, Guid sessionId, CancellationToken stoppingToken)
    {
        logger.LogInformation("Client {SessionId} connected from {RemoteEndPoint}.", sessionId, socket.RemoteEndPoint);
        worldCommandChannel.Writer.TryWrite(new ClientConnectedCommand(sessionId));

        using var clientCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var pipe = new Pipe();
        var outboundChannel = Channel.CreateUnbounded<RawPacketFrame>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        try
        {
            Task writing = FillPipeAsync(socket, pipe.Writer, clientCts.Token);
            Task reading = _options.RawCaptureMode
                ? ReadRawCapturePipeAsync(pipe.Reader, sessionId, clientCts.Token)
                : ReadPipeAsync(pipe.Reader, sessionId, outboundChannel.Writer, clientCts);
            Task sending = SendOutboundLoopAsync(socket, outboundChannel.Reader, sessionId, clientCts.Token);
            Task serverPinging = _options.RawCaptureMode
                ? Task.CompletedTask
                : ServerPingLoopAsync(outboundChannel.Writer, sessionId, clientCts.Token);

            await Task.WhenAny(writing, reading);
            clientCts.Cancel();
            outboundChannel.Writer.TryComplete();
            await Task.WhenAll(writing, reading, sending, serverPinging);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Clean shutdown.
        }
        catch (SocketException ex)
        {
            logger.LogDebug(ex, "Socket error on client {SessionId}.", sessionId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unhandled exception while processing client {SessionId}.", sessionId);
        }
        finally
        {
            try
            {
                socket.Shutdown(SocketShutdown.Both);
            }
            catch
            {
                // Socket may already be closed or disconnected.
            }

            socket.Dispose();
            worldCommandChannel.Writer.TryWrite(new ClientDisconnectedCommand(sessionId));
            logger.LogInformation("Client {SessionId} disconnected.", sessionId);
        }
    }

    private async Task FillPipeAsync(Socket socket, PipeWriter writer, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                Memory<byte> memory = writer.GetMemory(_options.ReadBufferSize);
                int bytesRead = await socket.ReceiveAsync(memory, SocketFlags.None, cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                writer.Advance(bytesRead);
                FlushResult flushResult = await writer.FlushAsync(cancellationToken);
                if (flushResult.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when connection closes or host stops.
        }
        catch (SocketException ex)
        {
            logger.LogDebug(ex, "Receive loop terminated by socket error.");
        }
        finally
        {
            await writer.CompleteAsync();
        }
    }

    private async Task ReadRawCapturePipeAsync(
        PipeReader reader,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        int chunkIndex = 0;
        long totalBytes = 0;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken);
                ReadOnlySequence<byte> buffer = result.Buffer;

                if (buffer.Length > 0)
                {
                    chunkIndex++;
                    totalBytes += buffer.Length;

                    int previewLength = (int)Math.Min(buffer.Length, MaxRawHexDumpBytes);
                    byte[] preview = buffer.Slice(0, previewLength).ToArray();
                    string hexDump = BitConverter.ToString(preview).Replace('-', ' ');
                    string asciiPreview = FormatAsciiPreview(preview);

                    logger.LogInformation(
                        "Raw TCP [C2S] chunk #{ChunkIndex} on session {SessionId} (+{ElapsedMs}ms, Bytes={ChunkBytes}, TotalBytes={TotalBytes}, PreviewBytes={PreviewBytes}): {HexDump} | ASCII: {AsciiPreview}",
                        chunkIndex,
                        sessionId,
                        elapsed.ElapsedMilliseconds,
                        buffer.Length,
                        totalBytes,
                        previewLength,
                        hexDump,
                        asciiPreview);

                    if (chunkIndex == 1 &&
                        preview.Length >= VerifiedGatePreamble.Length &&
                        preview.AsSpan(0, VerifiedGatePreamble.Length).SequenceEqual(VerifiedGatePreamble))
                    {
                        // TODO: Unverified wire field — awaiting post-authn_token [C2S] bytes or verified [S2C] Gate greeting.
                        logger.LogInformation(
                            "Session {SessionId} sent verified 8-byte [C2S] Gate preamble (09 4A 6C B0 5D F6 34 12). Holding socket open in RawCaptureMode.",
                            sessionId);
                    }
                }

                reader.AdvanceTo(buffer.End);

                if (result.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown or client disconnect.
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }

    private static string FormatAsciiPreview(ReadOnlySpan<byte> bytes) =>
        string.Create(bytes.Length, bytes.ToArray(), static (chars, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                byte b = source[i];
                chars[i] = b is >= 0x20 and <= 0x7E ? (char)b : '.';
            }
        });

    private async Task ReadPipeAsync(
        PipeReader reader,
        Guid sessionId,
        ChannelWriter<RawPacketFrame> outboundWriter,
        CancellationTokenSource clientCts)
    {
        try
        {
            while (!clientCts.Token.IsCancellationRequested)
            {
                ReadResult result = await reader.ReadAsync(clientCts.Token);
                ReadOnlySequence<byte> buffer = result.Buffer;
                string? error = null;

                while (PacketFramer.TryReadFrame(
                    ref buffer,
                    _options.MaxPacketPayloadBytes,
                    out RawPacketFrame frame,
                    out error))
                {
                    PacketEnvelope envelope = router.Decode(frame);
                    bool keepAlive = await router.HandleFrameAsync(sessionId, envelope, outboundWriter, clientCts.Token);
                    if (!keepAlive)
                    {
                        clientCts.Cancel();
                        return;
                    }
                }

                if (error is not null)
                {
                    byte[] previewBytes = buffer.Slice(0, Math.Min(buffer.Length, 256)).ToArray();
                    logger.LogWarning(
                        "Unframed raw TCP bytes from session {SessionId} (Buffered={TotalBytes}, PreviewHex={PreviewHex}): {Error}",
                        sessionId,
                        buffer.Length,
                        previewBytes.Length == 0 ? "<empty>" : Convert.ToHexString(previewBytes),
                        error);

                    await router.HandleFrameAsync(
                        sessionId,
                        new MalformedPacket(error, previewBytes),
                        outboundWriter,
                        clientCts.Token);
                    clientCts.Cancel();
                    return;
                }

                reader.AdvanceTo(buffer.Start, buffer.End);

                if (result.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown or forced client disconnect.
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }

    private async Task SendOutboundLoopAsync(
        Socket socket,
        ChannelReader<RawPacketFrame> reader,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (RawPacketFrame frame in reader.ReadAllAsync(cancellationToken))
            {
                int totalLength = PacketFramer.HeaderSize + frame.Payload.Length;
                byte[] buffer = ArrayPool<byte>.Shared.Rent(totalLength);
                try
                {
                    PacketFramer.WriteFrame(buffer.AsSpan(0, totalLength), frame.Opcode, frame.Payload.Span);

                    int sent = 0;
                    while (sent < totalLength)
                    {
                        int chunk = await socket.SendAsync(
                            buffer.AsMemory(sent, totalLength - sent),
                            SocketFlags.None,
                            cancellationToken);
                        if (chunk == 0)
                        {
                            return;
                        }

                        sent += chunk;
                    }

                    if (frame.Opcode is GateOpcodes.ServerPingS2C or GateOpcodes.ServerPongS2C)
                    {
                        logger.LogDebug(
                            "Sent [S2C] keep-alive 0x{Opcode:X8} ({TotalBytes} bytes) to session {SessionId}.",
                            frame.Opcode,
                            totalLength,
                            sessionId);
                    }
                    else
                    {
                        logger.LogInformation(
                            "Sent [S2C] frame 0x{Opcode:X8} ({TotalBytes} bytes) to session {SessionId}.",
                            frame.Opcode,
                            totalLength,
                            sessionId);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown or disconnect.
        }
        catch (SocketException ex)
        {
            logger.LogDebug(ex, "Outbound send loop ended by socket error on session {SessionId}.", sessionId);
        }
    }

    private async Task ServerPingLoopAsync(
        ChannelWriter<RawPacketFrame> outboundWriter,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        // Verified 10-second [S2C] FILETIME keep-alive cadence (0x1234F679) in captures/tcp_10000.pcapng.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var ping = new GateServerPing
                {
                    FiletimeUtc = DateTime.UtcNow.ToFileTimeUtc()
                };
                outboundWriter.TryWrite(new RawPacketFrame(GateOpcodes.ServerPingS2C, ping.ToByteArray()));
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on disconnect or shutdown.
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Server ping timer ended on session {SessionId}.", sessionId);
        }
    }
}
