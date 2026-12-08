using System.Text;
using LibertyCore.ControlApi.Configuration;
using Microsoft.Extensions.Options;

namespace LibertyCore.ControlApi.Endpoints;

/// <summary>
/// Minimal API handlers for verified Phase 3 account profile, cloud settings storage,
/// and Firehose telemetry endpoints (api.g.nc.com and kilchoman.ncsoft.com).
/// </summary>
public static class AccountAndStorageEndpoints
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static WebApplication MapAccountAndStorageEndpoints(this WebApplication app)
    {
        // Verified via captures/http_control_20261205.log & TL.log (18.00.51:138):
        // GET https://api.g.nc.com/account/v1.0/me/user_credentials
        app.MapGet("/account/v1.0/me/user_credentials", (
            HttpRequest httpRequest,
            ILoggerFactory loggerFactory) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Account");
            logger.LogInformation(
                "Account credentials GET /account/v1.0/me/user_credentials reqId={ReqId}, deviceTag={DeviceTag}.",
                httpRequest.Headers["NCSDK-ReqId"].ToString(),
                httpRequest.Headers["Device-Tag"].ToString());

            // Verified via TL.log: Field user_credentials was not found / expected Array.
            // TODO: Unverified wire field - element schema when non-empty is pending live capture.
            return Results.Ok(new
            {
                user_credentials = Array.Empty<object>()
            });
        });

        // Verified via captures/http_control_20261205.log & TL.log (18.00.51:205):
        // GET https://api.g.nc.com/account/v1.0/me/Country
        app.MapGet("/account/v1.0/me/Country", (
            HttpRequest httpRequest,
            ILoggerFactory loggerFactory) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Account");
            logger.LogInformation(
                "Account country GET /account/v1.0/me/Country reqId={ReqId}, deviceTag={DeviceTag}.",
                httpRequest.Headers["NCSDK-ReqId"].ToString(),
                httpRequest.Headers["Device-Tag"].ToString());

            // Verified via TL.log: Field country_code was not found / expected String.
            return Results.Ok(new
            {
                country_code = "AU"
            });
        });

        // Verified via captures/http_control_20261205.log:
        // GET https://api.g.nc.com/storage/v1.0/buckets/{bucketName}
        app.MapGet("/storage/v1.0/buckets/{bucketName}", (
            string bucketName,
            IOptions<ControlApiOptions> options,
            ILoggerFactory loggerFactory) =>
        {
            if (!TrySanitizeSegment(bucketName, out string safeBucket))
            {
                return Results.BadRequest();
            }

            string capturesDir = ControlApiOptions.ResolveCapturesDirectory(options.Value.CapturesDirectory);
            string bucketDir = Path.Combine(capturesDir, "storage", safeBucket);
            Directory.CreateDirectory(bucketDir);

            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Storage");
            logger.LogInformation(
                "Cloud storage GET /storage/v1.0/buckets/{BucketName} (local dir ready).",
                safeBucket);

            // TODO: Unverified wire field - empty JSON object accepted cleanly with zero LogJson errors.
            return Results.Content("{}", "application/json");
        });

        // Verified via captures/http_control_20261205.log:
        // GET https://api.g.nc.com/storage/v1.0/buckets/{bucketName}/objects/{objectKey}
        app.MapGet("/storage/v1.0/buckets/{bucketName}/objects/{objectKey}", async (
            string bucketName,
            string objectKey,
            IOptions<ControlApiOptions> options,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            if (!TrySanitizeSegment(bucketName, out string safeBucket)
                || !TrySanitizeSegment(objectKey, out string safeKey))
            {
                return Results.BadRequest();
            }

            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Storage");
            string capturesDir = ControlApiOptions.ResolveCapturesDirectory(options.Value.CapturesDirectory);
            string objectPath = Path.Combine(capturesDir, "storage", safeBucket, $"{safeKey.ToLowerInvariant()}.json");

            if (File.Exists(objectPath))
            {
                string json = await File.ReadAllTextAsync(objectPath, Utf8NoBom, cancellationToken);
                logger.LogInformation(
                    "Cloud storage GET {Bucket}/{Key} served cached object ({ByteCount} chars).",
                    safeBucket,
                    safeKey,
                    json.Length);
                return Results.Content(json, "application/json");
            }

            logger.LogInformation(
                "Cloud storage GET {Bucket}/{Key} (no local object yet); returning empty {{}}.",
                safeBucket,
                safeKey);
            return Results.Content("{}", "application/json");
        });

        // Verified via captures/http_control_20261205.log:
        // PUT https://api.g.nc.com/storage/v1.0/buckets/{bucketName}/objects/{objectKey}
        app.MapPut("/storage/v1.0/buckets/{bucketName}/objects/{objectKey}", async (
            string bucketName,
            string objectKey,
            HttpRequest httpRequest,
            IOptions<ControlApiOptions> options,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            if (!TrySanitizeSegment(bucketName, out string safeBucket)
                || !TrySanitizeSegment(objectKey, out string safeKey))
            {
                return Results.BadRequest();
            }

            byte[] payloadBytes = await ReadRequestBytesAsync(httpRequest.Body, cancellationToken);
            string capturesDir = ControlApiOptions.ResolveCapturesDirectory(options.Value.CapturesDirectory);
            string bucketDir = Path.Combine(capturesDir, "storage", safeBucket);
            Directory.CreateDirectory(bucketDir);

            string objectPath = Path.Combine(bucketDir, $"{safeKey.ToLowerInvariant()}.json");
            await File.WriteAllBytesAsync(objectPath, payloadBytes, cancellationToken);

            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Storage");
            logger.LogInformation(
                "Cloud storage PUT {Bucket}/{Key} persisted {ByteCount} bytes to {ObjectPath}.",
                safeBucket,
                safeKey,
                payloadBytes.Length,
                objectPath);

            // TODO: Unverified wire field - empty JSON object accepted cleanly after PUT.
            return Results.Content("{}", "application/json");
        });

        // Verified via captures/http_control_20261205.log (line 38591):
        // GET https://api.g.nc.com/mpay/v1.0/payments/rebilling/count
        app.MapGet("/mpay/v1.0/payments/rebilling/count", (
            HttpRequest httpRequest,
            ILoggerFactory loggerFactory) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Account");
            logger.LogInformation(
                "Payment rebilling count GET /mpay/v1.0/payments/rebilling/count reqId={ReqId}.",
                httpRequest.Headers["NCSDK-ReqId"].ToString());

            // TODO: Unverified wire field - empty JSON object accepted cleanly with zero LogJson errors.
            return Results.Content("{}", "application/json");
        });

        // Verified via captures/http_control_20261205.log (line 38611):
        // GET https://api.g.nc.com/conti-view/v1.0/contents/tlglobal/tl-ignore-steam-dlc?lang=ko-KR
        app.MapGet("/conti-view/v1.0/contents/{gameCode}/{contentKey}", (
            string gameCode,
            string contentKey,
            string? lang,
            HttpRequest httpRequest,
            ILoggerFactory loggerFactory) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Account");
            logger.LogInformation(
                "Content view GET /conti-view/v1.0/contents/{GameCode}/{ContentKey} lang={Lang}, reqId={ReqId}.",
                gameCode,
                contentKey,
                lang ?? "<none>",
                httpRequest.Headers["NCSDK-ReqId"].ToString());

            // TODO: Unverified wire field - return empty JSON until live XML/DOM schema is captured.
            return Results.Content("{}", "application/json");
        });

        // Verified via captures/http_control_20261205.log (~19:38 character creation run):
        // POST https://api.g.nc.com/mobile_warehouse/v1.0/my/items
        app.MapPost("/mobile_warehouse/v1.0/my/items", async (
            HttpRequest httpRequest,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            byte[] body = await ReadRequestBytesAsync(httpRequest.Body, cancellationToken);
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Account");
            logger.LogInformation(
                "Mobile warehouse POST /mobile_warehouse/v1.0/my/items reqId={ReqId}, body={Body}.",
                httpRequest.Headers["NCSDK-ReqId"].ToString(),
                Utf8NoBom.GetString(body));

            // TODO: Unverified wire field - TL.exe expects params as a JSON object ({}) cleanly.
            return Results.Ok(new
            {
                @params = new { },
                items = Array.Empty<object>()
            });
        });

        // Verified via captures/http_control_20261205.log (line 1801):
        // POST https://kilchoman.ncsoft.com/ (X-Amz-Target: Firehose_20150804.PutRecord)
        app.MapPost("/", (
            HttpRequest httpRequest,
            ILoggerFactory loggerFactory) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Telemetry");
            logger.LogInformation(
                "Accepted Firehose POST https://{Host}/ Target={Target} ({ContentLength} bytes).",
                httpRequest.Host.Value,
                httpRequest.Headers["X-Amz-Target"].ToString(),
                httpRequest.ContentLength ?? 0);

            return Results.Ok(new
            {
                RecordId = Guid.NewGuid().ToString("N")
            });
        });

        return app;
    }

    private static bool TrySanitizeSegment(string raw, out string sanitized)
    {
        sanitized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)
            || raw.Contains('/')
            || raw.Contains('\\')
            || raw.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append('_');
            }
        }

        sanitized = sb.ToString();
        return !string.IsNullOrWhiteSpace(sanitized) && !sanitized.All(c => c == '.');
    }

    private static async Task<byte[]> ReadRequestBytesAsync(
        Stream bodyStream,
        CancellationToken cancellationToken)
    {
        if (!bodyStream.CanRead)
        {
            return [];
        }

        if (bodyStream.CanSeek)
        {
            bodyStream.Position = 0;
        }

        using var ms = new MemoryStream();
        await bodyStream.CopyToAsync(ms, cancellationToken);

        if (bodyStream.CanSeek)
        {
            bodyStream.Position = 0;
        }

        return ms.ToArray();
    }
}
