using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LibertyCore.ControlApi.Capture;
using LibertyCore.ControlApi.Configuration;
using LibertyCore.Shared.Sessions;
using Microsoft.Extensions.Options;

namespace LibertyCore.ControlApi.Endpoints;

/// <summary>
/// Minimal API handlers for verified Phase 2 bootstrap routes and local emulator session tokens.
/// </summary>
public static class BootstrapEndpoints
{
    // Verified via %LOCALAPPDATA%\TL\Saved\Logs\TL.log:
    //   [100109] Failed to get value field in ConfigSymmetricKey ("Field value was not found" / expected String).
    // TODO: Unverified wire field - "value" string field name/type is verified; exact key length/encoding
    // (e.g., Base64 AES-256 key vs RSA-wrapped key) is pending the next client run or app_key.json capture.
    private const string DefaultDevConfigSymmetricKey = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";

    public static WebApplication MapBootstrapEndpoints(this WebApplication app)
    {
        // Verified via captures/http_control_20261205.log:
        // GET https://lagavulin.ncsoft.com/win/{appGuid}/{def.ec.key | def.ec | pef.ec.key | pef.ec}
        app.MapGet("/win/{appGuid:guid}/{fileName}", async (
            Guid appGuid,
            string fileName,
            HttpRequest httpRequest,
            IOptions<ControlApiOptions> options,
            UpstreamBootstrapRecorder recorder,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(fileName)
                || fileName.Contains('/')
                || fileName.Contains('\\')
                || fileName.Contains("..", StringComparison.Ordinal))
            {
                return Results.BadRequest();
            }

            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Bootstrap");
            string capturesDir = ControlApiOptions.ResolveCapturesDirectory(options.Value.CapturesDirectory);
            string assetPath = Path.Combine(
                capturesDir,
                "assets",
                "lagavulin",
                appGuid.ToString("D"),
                fileName);

            if (File.Exists(assetPath))
            {
                byte[] assetBytes = await File.ReadAllBytesAsync(assetPath, cancellationToken);
                logger.LogInformation(
                    "Served captured lagavulin asset {AppGuid}/{FileName} ({ByteCount} bytes).",
                    appGuid,
                    fileName,
                    assetBytes.Length);
                return Results.Bytes(assetBytes, "application/octet-stream");
            }

            UpstreamFetchResult fetchResult = await recorder.TryFetchAndCacheAsync(
                httpRequest,
                assetPath,
                cancellationToken);

            switch (fetchResult)
            {
                case UpstreamFetchSucceeded succeeded:
                    return new RawBytesResult(succeeded.StatusCode, succeeded.ContentType, succeeded.Body);

                case UpstreamFetchSkipped skipped:
                    logger.LogInformation(
                        "Bootstrap asset GET /win/{AppGuid}/{FileName} offline fallback ({Reason}); returning empty 200 octet-stream.",
                        appGuid,
                        fileName,
                        skipped.Reason);
                    return Results.Bytes([], "application/octet-stream");

                case UpstreamFetchFailed failed:
                    logger.LogWarning(
                        "Bootstrap asset GET /win/{AppGuid}/{FileName} upstream failed ({Reason}); returning empty 200 octet-stream.",
                        appGuid,
                        fileName,
                        failed.Reason);
                    return Results.Bytes([], "application/octet-stream");

                default:
                    return Results.Bytes([], "application/octet-stream");
            }
        });

        // Verified via captures/http_control_20261205.log:
        // GET https://mobileappconfig.g.nc.com/MobileAppConfigSdk/app/key?app_id=34E7ECE8-3A35-4A5B-A214-A7B8242E4923&app_config_type_key=WINDOWS_STEAM
        app.MapGet("/MobileAppConfigSdk/app/key", async (
            string? app_id,
            string? app_config_type_key,
            HttpRequest httpRequest,
            IOptions<ControlApiOptions> options,
            UpstreamBootstrapRecorder recorder,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.MobileAppConfig");
            string reqId = httpRequest.Headers["NCSDK-ReqId"].ToString();
            string deviceTag = httpRequest.Headers["Device-Tag"].ToString();
            (bool hasJwt, string? jwtIssuer, string? jwtType, string? jwtIat) =
                TryInspectJwtClaims(httpRequest.Headers.Authorization.ToString());

            logger.LogInformation(
                "MobileAppConfig request GET /MobileAppConfigSdk/app/key app_id={AppId}, type={ConfigType}, reqId={ReqId}, deviceTag={DeviceTag}, hasJwt={HasJwt}, jwtIss={JwtIss}, jwtTyp={JwtTyp}, jwtIat={JwtIat}.",
                app_id,
                app_config_type_key,
                reqId,
                deviceTag,
                hasJwt,
                jwtIssuer ?? "<none>",
                jwtType ?? "<none>",
                jwtIat ?? "<none>");

            string capturesDir = ControlApiOptions.ResolveCapturesDirectory(options.Value.CapturesDirectory);
            string assetPath = Path.Combine(capturesDir, "assets", "mobileappconfig", "app_key.json");

            if (File.Exists(assetPath))
            {
                string json = await File.ReadAllTextAsync(assetPath, cancellationToken);
                logger.LogInformation(
                    "Served captured MobileAppConfigSdk/app/key JSON for app_id={AppId}, type={ConfigType}.",
                    app_id,
                    app_config_type_key);
                return Results.Content(json, "application/json");
            }

            UpstreamFetchResult fetchResult = await recorder.TryFetchAndCacheAsync(
                httpRequest,
                assetPath,
                cancellationToken);

            switch (fetchResult)
            {
                case UpstreamFetchSucceeded succeeded:
                    return new RawBytesResult(succeeded.StatusCode, succeeded.ContentType, succeeded.Body);

                case UpstreamFetchSkipped skipped:
                    logger.LogInformation(
                        "MobileAppConfigSdk/app/key offline fallback ({Reason}); serving dev ConfigSymmetricKey placeholder.",
                        skipped.Reason);
                    return Results.Ok(new { value = DefaultDevConfigSymmetricKey });

                case UpstreamFetchFailed failed:
                    logger.LogWarning(
                        "MobileAppConfigSdk/app/key upstream failed ({Reason}); serving dev ConfigSymmetricKey placeholder.",
                        failed.Reason);
                    return Results.Ok(new { value = DefaultDevConfigSymmetricKey });

                default:
                    return Results.Ok(new { value = DefaultDevConfigSymmetricKey });
            }
        });

        // Follow-up MobileAppConfigSdk routes unlocked after ConfigSymmetricKey.value decrypts.
        app.MapMethods("/MobileAppConfigSdk/{*subPath}", ["GET", "POST"], async (
            string? subPath,
            HttpRequest httpRequest,
            IOptions<ControlApiOptions> options,
            UpstreamBootstrapRecorder recorder,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(subPath) || subPath.Contains("..", StringComparison.Ordinal))
            {
                return Results.BadRequest();
            }

            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.MobileAppConfig");
            string capturesDir = ControlApiOptions.ResolveCapturesDirectory(options.Value.CapturesDirectory);
            string assetPath = BuildMobileAppConfigCachePath(capturesDir, subPath, httpRequest.QueryString.Value);

            if (File.Exists(assetPath))
            {
                byte[] cachedBytes = await File.ReadAllBytesAsync(assetPath, cancellationToken);
                logger.LogInformation(
                    "Served captured MobileAppConfigSdk asset {Method} /MobileAppConfigSdk/{SubPath} ({ByteCount} bytes).",
                    httpRequest.Method,
                    subPath,
                    cachedBytes.Length);
                return Results.Bytes(cachedBytes, "application/json");
            }

            UpstreamFetchResult fetchResult = await recorder.TryFetchAndCacheAsync(
                httpRequest,
                assetPath,
                cancellationToken);

            switch (fetchResult)
            {
                case UpstreamFetchSucceeded succeeded:
                    return new RawBytesResult(succeeded.StatusCode, succeeded.ContentType, succeeded.Body);

                case UpstreamFetchSkipped skipped:
                    logger.LogInformation(
                        "MobileAppConfigSdk/{SubPath} offline fallback ({Reason}); returning 200 OK {{}}.",
                        subPath,
                        skipped.Reason);
                    return Results.Content("{}", "application/json");

                case UpstreamFetchFailed failed:
                    logger.LogWarning(
                        "MobileAppConfigSdk/{SubPath} upstream failed ({Reason}); returning 200 OK {{}}.",
                        subPath,
                        failed.Reason);
                    return Results.Content("{}", "application/json");

                default:
                    return Results.Content("{}", "application/json");
            }
        });

        // Verified via captures/http_control_20261205.log:
        // POST https://tlcrash.gg.nc.com/api/3/envelope/ (sentry.native.unreal/0.14.1)
        app.MapPost("/api/{projectId:int}/envelope/", (
            int projectId,
            HttpRequest httpRequest,
            ILoggerFactory loggerFactory) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.Telemetry");
            logger.LogInformation(
                "Accepted Sentry envelope POST /api/{ProjectId}/envelope/ ({ContentLength} bytes, UA={UserAgent}).",
                projectId,
                httpRequest.ContentLength ?? 0,
                httpRequest.Headers.UserAgent.ToString());

            return Results.Ok(new { id = "00000000000000000000000000000000" });
        });

        // Internal local emulator session endpoints backed by ISessionTokenStore (Redis + in-memory fallback).
        app.MapPost("/_libertycore/sessions/issue", async (
            IssueSessionRequest request,
            ISessionTokenStore tokenStore,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.AccountId))
            {
                return Results.BadRequest(new { error = "AccountId is required." });
            }

            TimeSpan ttl = TimeSpan.FromMinutes(Math.Clamp(request.TtlMinutes ?? 60, 1, 1440));
            SessionTokenRecord issued = await tokenStore.IssueAsync(
                request.AccountId.Trim(),
                ttl,
                request.AssignedServerId,
                cancellationToken);

            return Results.Ok(new
            {
                token = issued.Token,
                accountId = issued.AccountId,
                issuedAtUtc = issued.IssuedAtUtc,
                expiresAtUtc = issued.ExpiresAtUtc,
                assignedServerId = issued.AssignedServerId
            });
        });

        app.MapGet("/_libertycore/sessions/{token}", async (
            string token,
            ISessionTokenStore tokenStore,
            CancellationToken cancellationToken) =>
        {
            SessionLookupResult lookup = await tokenStore.ValidateAsync(token, cancellationToken);
            return lookup switch
            {
                SessionFound found => Results.Ok(new
                {
                    valid = true,
                    session = found.Session
                }),
                SessionNotFound => Results.NotFound(new { valid = false, reason = "not_found" }),
                SessionExpired => Results.NotFound(new { valid = false, reason = "expired" }),
                null => Results.NotFound(new { valid = false, reason = "not_found" })
            };
        });

        return app;
    }

    private static (bool HasJwt, string? Issuer, string? TokenType, string? IssuedAt) TryInspectJwtClaims(
        string authorizationHeader)
    {
        if (string.IsNullOrWhiteSpace(authorizationHeader))
        {
            return (false, null, null, null);
        }

        string token = authorizationHeader.StartsWith("JWT ", StringComparison.OrdinalIgnoreCase)
            ? authorizationHeader[4..].Trim()
            : authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? authorizationHeader[7..].Trim()
                : authorizationHeader.Trim();

        string[] parts = token.Split('.');
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1]))
        {
            return (false, null, null, null);
        }

        try
        {
            string paddedPayload = parts[1].Replace('-', '+').Replace('_', '/');
            int remainder = paddedPayload.Length % 4;
            if (remainder > 0)
            {
                paddedPayload = paddedPayload.PadRight(paddedPayload.Length + (4 - remainder), '=');
            }

            byte[] jsonBytes = Convert.FromBase64String(paddedPayload);
            using JsonDocument doc = JsonDocument.Parse(jsonBytes);
            JsonElement root = doc.RootElement;

            string? iss = root.TryGetProperty("iss", out JsonElement issEl) ? issEl.ToString() : null;
            string? typ = root.TryGetProperty("typ", out JsonElement typEl) ? typEl.ToString() : null;
            string? iat = root.TryGetProperty("iat", out JsonElement iatEl) ? iatEl.ToString() : null;
            return (true, iss, typ, iat);
        }
        catch
        {
            return (true, null, null, null);
        }
    }

    private static string BuildMobileAppConfigCachePath(
        string capturesDir,
        string subPath,
        string? queryString)
    {
        var sb = new StringBuilder(subPath.Length);
        foreach (char ch in subPath.Trim('/'))
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
            {
                sb.Append(ch);
            }
            else if (ch is '/' or '\\')
            {
                if (sb.Length > 0 && sb[^1] != '_')
                {
                    sb.Append('_');
                }
            }
            else
            {
                sb.Append('_');
            }
        }

        string safeName = sb.Length > 0 ? sb.ToString() : "root";
        if (!string.IsNullOrEmpty(queryString))
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(queryString));
            string shortHash = Convert.ToHexStringLower(hash.AsSpan(0, 4));
            safeName = $"{safeName}_{shortHash}";
        }

        return Path.Combine(capturesDir, "assets", "mobileappconfig", $"{safeName}.json");
    }

    private sealed class RawBytesResult(int statusCode, string contentType, byte[] body) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = statusCode;
            httpContext.Response.ContentType = contentType;
            httpContext.Response.ContentLength = body.Length;
            return httpContext.Response.Body.WriteAsync(body, httpContext.RequestAborted).AsTask();
        }
    }

    public sealed record IssueSessionRequest(
        string AccountId,
        int? TtlMinutes = null,
        string? AssignedServerId = null);
}
