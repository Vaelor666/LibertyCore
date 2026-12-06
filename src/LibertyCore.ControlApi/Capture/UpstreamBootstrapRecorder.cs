using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using LibertyCore.ControlApi.Configuration;
using Microsoft.Extensions.Options;

namespace LibertyCore.ControlApi.Capture;

/// <summary>
/// Represents a successful upstream bootstrap fetch whose response was cached locally.
/// </summary>
public sealed record UpstreamFetchSucceeded(
    int StatusCode,
    string ContentType,
    byte[] Body,
    string SavedAssetPath);

/// <summary>
/// Represents an upstream fetch skipped due to configuration or non-allowlisted host.
/// </summary>
public sealed record UpstreamFetchSkipped(string Reason);

/// <summary>
/// Represents a failed upstream bootstrap fetch (network, TLS, or timeout).
/// </summary>
public sealed record UpstreamFetchFailed(string Reason);

/// <summary>
/// Closed C# 15 union for record-once upstream bootstrap capture outcomes.
/// </summary>
public union UpstreamFetchResult(UpstreamFetchSucceeded, UpstreamFetchSkipped, UpstreamFetchFailed);

/// <summary>
/// Performs record-once HTTPS upstream fetches strictly for allowlisted public bootstrap hosts
/// (connecting directly by configured IP to bypass local hosts loopback) and persists responses
/// under captures/assets/ so subsequent runs remain 100% offline.
/// </summary>
public sealed class UpstreamBootstrapRecorder(
    IOptions<ControlApiOptions> options,
    ILogger<UpstreamBootstrapRecorder> logger) : IDisposable
{
    private static readonly HashSet<string> ExcludedRequestHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host",
        "Connection",
        "Keep-Alive",
        "Transfer-Encoding",
        "TE",
        "Upgrade",
        "Proxy-Connection",
        "Accept-Encoding",
        "Content-Length",
        "Content-Type"
    };

    private readonly ControlApiOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, HttpClient> _clientsByHost = new(StringComparer.OrdinalIgnoreCase);

    public async Task<UpstreamFetchResult> TryFetchAndCacheAsync(
        HttpRequest incomingRequest,
        string cacheFilePath,
        CancellationToken cancellationToken)
    {
        if (!_options.RecordMissingBootstrapAssets)
        {
            return new UpstreamFetchSkipped("RecordMissingBootstrapAssets is disabled.");
        }

        string host = incomingRequest.Host.Host;
        if (string.IsNullOrWhiteSpace(host)
            || !_options.UpstreamBootstrapHosts.TryGetValue(host, out string? upstreamIpText)
            || !IPAddress.TryParse(upstreamIpText, out IPAddress? upstreamIp))
        {
            return new UpstreamFetchSkipped($"Host '{host}' is not in UpstreamBootstrapHosts.");
        }

        HttpClient client = _clientsByHost.GetOrAdd(host, _ => CreateDirectClient(upstreamIp));

        string pathAndQuery = $"{incomingRequest.PathBase}{incomingRequest.Path}{incomingRequest.QueryString}";
        var targetUri = new Uri($"https://{host}{pathAndQuery}");

        using var outboundRequest = new HttpRequestMessage(new HttpMethod(incomingRequest.Method), targetUri);

        foreach (var header in incomingRequest.Headers)
        {
            if (ExcludedRequestHeaders.Contains(header.Key))
            {
                continue;
            }

            outboundRequest.Headers.TryAddWithoutValidation(header.Key, (IEnumerable<string>)header.Value);
        }

        if (HttpMethods.IsPost(incomingRequest.Method) || (incomingRequest.ContentLength ?? 0) > 0)
        {
            byte[] requestBodyBytes = await ReadBufferedRequestBodyAsync(incomingRequest, cancellationToken);
            if (requestBodyBytes.Length > 0 || HttpMethods.IsPost(incomingRequest.Method))
            {
                var content = new ByteArrayContent(requestBodyBytes);
                if (!string.IsNullOrWhiteSpace(incomingRequest.ContentType)
                    && MediaTypeHeaderValue.TryParse(incomingRequest.ContentType, out MediaTypeHeaderValue? mediaType))
                {
                    content.Headers.ContentType = mediaType;
                }

                outboundRequest.Content = content;
            }
        }

        int timeoutSeconds = Math.Clamp(_options.UpstreamTimeoutSeconds, 1, 60);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            using HttpResponseMessage response = await client.SendAsync(
                outboundRequest,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            byte[] responseBytes = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token);
            string contentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
            int statusCode = (int)response.StatusCode;

            if (statusCode is >= 200 and < 300)
            {
                string fullCachePath = Path.GetFullPath(cacheFilePath);
                string? parentDir = Path.GetDirectoryName(fullCachePath);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                await File.WriteAllBytesAsync(fullCachePath, responseBytes, cancellationToken);
                logger.LogInformation(
                    "[BootstrapRecorder] Recorded {Method} {Uri} via {UpstreamIp} -> HTTP {StatusCode} ({ByteCount} bytes) saved to {CachePath}.",
                    incomingRequest.Method,
                    targetUri,
                    upstreamIp,
                    statusCode,
                    responseBytes.Length,
                    fullCachePath);
            }
            else
            {
                logger.LogWarning(
                    "[BootstrapRecorder] Upstream {Method} {Uri} via {UpstreamIp} returned non-2xx HTTP {StatusCode} ({ByteCount} bytes); not cached.",
                    incomingRequest.Method,
                    targetUri,
                    upstreamIp,
                    statusCode,
                    responseBytes.Length);
            }

            return new UpstreamFetchSucceeded(statusCode, contentType, responseBytes, cacheFilePath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "[BootstrapRecorder] Failed fetching {Method} {Uri} via {UpstreamIp}: {Message}",
                incomingRequest.Method,
                targetUri,
                upstreamIp,
                ex.Message);
            return new UpstreamFetchFailed(ex.Message);
        }
    }

    public void Dispose()
    {
        foreach (HttpClient client in _clientsByHost.Values)
        {
            client.Dispose();
        }

        _clientsByHost.Clear();
    }

    private static HttpClient CreateDirectClient(IPAddress upstreamIp)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (context, ct) =>
            {
                var socket = new Socket(upstreamIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };

                try
                {
                    await socket.ConnectAsync(new IPEndPoint(upstreamIp, context.DnsEndPoint.Port), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        return new HttpClient(handler, disposeHandler: true);
    }

    private static async Task<byte[]> ReadBufferedRequestBodyAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.Body.CanRead)
        {
            return [];
        }

        if (request.Body.CanSeek)
        {
            request.Body.Position = 0;
        }

        using var ms = new MemoryStream();
        await request.Body.CopyToAsync(ms, cancellationToken);

        if (request.Body.CanSeek)
        {
            request.Body.Position = 0;
        }

        return ms.ToArray();
    }
}
