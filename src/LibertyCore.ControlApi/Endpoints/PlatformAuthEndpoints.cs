using System.Text.Json;
using LibertyCore.Shared.Persistence;
using LibertyCore.Shared.Sessions;

namespace LibertyCore.ControlApi.Endpoints;

/// <summary>
/// Minimal API handlers for verified Phase 3 platform API endpoints (api.g.nc.com).
/// </summary>
public static class PlatformAuthEndpoints
{
    public static WebApplication MapPlatformAuthEndpoints(this WebApplication app)
    {
        // Verified via captures/http_control_20261205.log:
        // PUT https://api.g.nc.com/deviceinfo/v1.0/subject/devices/tag/{deviceTag}
        app.MapPut("/deviceinfo/v1.0/subject/devices/tag/{deviceTag}", (
            string deviceTag,
            HttpRequest httpRequest,
            ILoggerFactory loggerFactory) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.PlatformAuth");
            logger.LogInformation(
                "Platform telemetry PUT /deviceinfo/v1.0/subject/devices/tag/{DeviceTag} ({ContentLength} bytes, reqId={ReqId}).",
                deviceTag,
                httpRequest.ContentLength ?? 0,
                httpRequest.Headers["NCSDK-ReqId"].ToString());

            // TODO: Unverified wire field - empty JSON object accepted cleanly without LogJson errors.
            return Results.Content("{}", "application/json");
        });

        // Verified via captures/http_control_20261205.log:
        // GET https://api.g.nc.com/geolocations/v1.0/me?country=true&city=true&coordinates=true
        app.MapGet("/geolocations/v1.0/me", (
            bool? country,
            bool? city,
            bool? coordinates,
            HttpRequest httpRequest,
            ILoggerFactory loggerFactory) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.PlatformAuth");
            logger.LogInformation(
                "Platform geolocation GET /geolocations/v1.0/me country={Country}, city={City}, coordinates={Coordinates}, deviceTag={DeviceTag}, reqId={ReqId}.",
                country,
                city,
                coordinates,
                httpRequest.Headers["Device-Tag"].ToString(),
                httpRequest.Headers["NCSDK-ReqId"].ToString());

            // TODO: Unverified wire field - empty JSON object accepted cleanly without LogJson errors.
            return Results.Content("{}", "application/json");
        });

        // Verified via captures/http_control_20261205.log & TL.log ([100109]):
        // POST https://api.g.nc.com/sessions/v1.0/login_sessions;token
        app.MapPost("/sessions/v1.0/login_sessions;token", async (
            HttpRequest httpRequest,
            ISessionTokenStore tokenStore,
            ICharacterRepository repository,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.PlatformAuth");
            (string? authProviderCode, string? authnToken, bool persistent) =
                await TryParseLoginRequestAsync(httpRequest.Body, cancellationToken);

            string deviceTag = httpRequest.Headers["Device-Tag"].ToString();
            LocalAccountIdentity identity = LocalAccountProvisioner.ProvisionDeterministic(
                authProviderCode,
                deviceTag,
                authnToken);

            string loginSessionId = Guid.NewGuid().ToString("D");
            TimeSpan ttl = persistent ? TimeSpan.FromHours(24) : TimeSpan.FromHours(4);

            SessionTokenRecord issued = await tokenStore.IssueAsync(
                identity.AccountId,
                ttl,
                assignedServerId: "local-world-01",
                cancellationToken: cancellationToken,
                accountGuid: identity.AccountGuid,
                accountName: identity.AccountName,
                loginSessionId: loginSessionId,
                authProvider: identity.AuthProvider);

            await repository.UpsertAccountAsync(
                identity.AccountId,
                identity.AccountGuid,
                identity.AccountName,
                steamId: null,
                identity.AuthProvider,
                issued.Token,
                issued.ExpiresAtUtc,
                cancellationToken);

            logger.LogInformation(
                "Platform login POST /sessions/v1.0/login_sessions;token provisioned AccountId={AccountId}, AccountGuid={AccountGuid}, AccountName={AccountName}, Provider={Provider}, LoginSessionId={LoginSessionId}, HasTicket={HasTicket}, Persistent={Persistent}.",
                identity.AccountId,
                identity.AccountGuid,
                identity.AccountName,
                identity.AuthProvider,
                loginSessionId,
                !string.IsNullOrEmpty(authnToken),
                persistent);

            // Verified via %LOCALAPPDATA%\TL\Saved\Logs\TL.log:
            //   NCAuthStep OnLoginCallback Fail ErrorCode[100109] Message[Failed to get session or login_session_id field]
            // TODO: Unverified wire field - additional optional response fields beyond "session" and "login_session_id"
            // will be added once verified by the next client run.
            return Results.Ok(new
            {
                session = issued.Token,
                login_session_id = loginSessionId
            });
        });

        // Verified via captures/http_control_20261205.log & TL.log (17.55.06:946-963):
        // POST https://api.g.nc.com/sessions/v1.0/sessions
        app.MapPost("/sessions/v1.0/sessions", async (
            HttpRequest httpRequest,
            ISessionTokenStore tokenStore,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.PlatformAuth");
            string? requestedLoginSessionId = await TryParseLoginSessionIdAsync(httpRequest.Body, cancellationToken);
            string? jwtAccessToken = TryExtractJwtAccessToken(httpRequest.Headers.Authorization.ToString());

            SessionTokenRecord? priorSession = null;
            bool priorTokenValid = false;
            if (!string.IsNullOrWhiteSpace(jwtAccessToken))
            {
                SessionLookupResult lookup = await tokenStore.ValidateAsync(jwtAccessToken, cancellationToken);
                priorSession = lookup switch
                {
                    SessionFound found => found.Session,
                    SessionNotFound => null,
                    SessionExpired => null,
                    null => null
                };
                priorTokenValid = priorSession is not null;
            }

            string deviceTag = httpRequest.Headers["Device-Tag"].ToString();
            LocalAccountIdentity fallbackIdentity = LocalAccountProvisioner.ProvisionDeterministic(
                priorSession?.AuthProvider ?? "steam",
                deviceTag,
                requestedLoginSessionId);

            string accountId = priorSession?.AccountId ?? fallbackIdentity.AccountId;
            Guid accountGuid = priorSession?.AccountGuid ?? fallbackIdentity.AccountGuid;
            string accountName = priorSession?.AccountName ?? fallbackIdentity.AccountName;
            string authProvider = priorSession?.AuthProvider ?? fallbackIdentity.AuthProvider;
            string? loginSessionId = requestedLoginSessionId ?? priorSession?.LoginSessionId;
            string sessionSecret = InMemorySessionTokenStore.GenerateSecureToken();

            SessionTokenRecord gameSession = await tokenStore.IssueAsync(
                accountId,
                TimeSpan.FromHours(24),
                assignedServerId: priorSession?.AssignedServerId ?? "local-world-01",
                cancellationToken: cancellationToken,
                accountGuid: accountGuid,
                accountName: accountName,
                loginSessionId: loginSessionId,
                authProvider: authProvider,
                sessionSecret: sessionSecret);

            logger.LogInformation(
                "Platform session exchange POST /sessions/v1.0/sessions AccountId={AccountId}, AccountGuid={AccountGuid}, AccountName={AccountName}, LoginSessionId={LoginSessionId}, PriorTokenValid={PriorTokenValid}.",
                accountId,
                accountGuid,
                accountName,
                loginSessionId ?? "<none>",
                priorTokenValid);

            string accountGuidString = accountGuid.ToString("D");

            // Verified via %LOCALAPPDATA%\TL\Saved\Logs\TL.log (17.55.06:946-949):
            //   All 6 fields parsed as top-level JSON String values by OnLogin Callback.
            // TODO: Unverified wire field - any additional optional fields beyond these 6
            // will be added once verified by the next client run.
            return Results.Ok(new
            {
                game_account_id = accountGuidString,
                login_name = accountName,
                user_name = accountName,
                user_id = accountGuidString,
                session = gameSession.Token,
                session_secret = sessionSecret
            });
        });

        // Verified route via captures/http_control_20261205.log (line 3842):
        // POST https://api.g.nc.com/sessions/v1.0/authn_token {"app_id":"9D3DBCE0-DFD0-4249-B786-E273AD7BF98C"}
        app.MapPost("/sessions/v1.0/authn_token", async (
            HttpRequest httpRequest,
            ISessionTokenStore tokenStore,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            ILogger logger = loggerFactory.CreateLogger("LibertyCore.ControlApi.PlatformAuth");
            string? appId = await TryParseJsonStringFieldAsync(httpRequest.Body, "app_id", cancellationToken);
            string? jwtAccessToken = TryExtractJwtAccessToken(httpRequest.Headers.Authorization.ToString());

            SessionTokenRecord? priorSession = null;
            bool priorTokenValid = false;
            if (!string.IsNullOrWhiteSpace(jwtAccessToken))
            {
                SessionLookupResult lookup = await tokenStore.ValidateAsync(jwtAccessToken, cancellationToken);
                priorSession = lookup switch
                {
                    SessionFound found => found.Session,
                    SessionNotFound => null,
                    SessionExpired => null,
                    null => null
                };
                priorTokenValid = priorSession is not null;
            }

            string deviceTag = httpRequest.Headers["Device-Tag"].ToString();
            LocalAccountIdentity fallbackIdentity = LocalAccountProvisioner.ProvisionDeterministic(
                priorSession?.AuthProvider ?? "steam",
                deviceTag,
                appId);

            string accountId = priorSession?.AccountId ?? fallbackIdentity.AccountId;
            Guid accountGuid = priorSession?.AccountGuid ?? fallbackIdentity.AccountGuid;
            string accountName = priorSession?.AccountName ?? fallbackIdentity.AccountName;
            string authProvider = priorSession?.AuthProvider ?? fallbackIdentity.AuthProvider;
            string? loginSessionId = priorSession?.LoginSessionId;

            SessionTokenRecord gateToken = await tokenStore.IssueAsync(
                accountId,
                TimeSpan.FromMinutes(15),
                assignedServerId: appId ?? "local-world-01",
                cancellationToken: cancellationToken,
                accountGuid: accountGuid,
                accountName: accountName,
                loginSessionId: loginSessionId,
                authProvider: authProvider);

            logger.LogInformation(
                "Platform authn_token POST /sessions/v1.0/authn_token AccountId={AccountId}, AccountGuid={AccountGuid}, AppId={AppId}, PriorTokenValid={PriorTokenValid}.",
                accountId,
                accountGuid,
                appId ?? "<none>",
                priorTokenValid);

            // Verified route via captures/http_control_20261205.log (line 3842):
            //   POST https://api.g.nc.com/sessions/v1.0/authn_token {"app_id":"9D3DBCE0-DFD0-4249-B786-E273AD7BF98C"}
            // TODO: Unverified wire field - "authn_token" key name inferred from route path and login_sessions;token;
            // confirm exact response fields once Gate TCP handshake is captured.
            return Results.Ok(new
            {
                authn_token = gateToken.Token
            });
        });

        return app;
    }

    private static async Task<(string? AuthProviderCode, string? AuthnToken, bool Persistent)> TryParseLoginRequestAsync(
        Stream bodyStream,
        CancellationToken cancellationToken)
    {
        if (!bodyStream.CanRead)
        {
            return (null, null, false);
        }

        try
        {
            if (bodyStream.CanSeek)
            {
                bodyStream.Position = 0;
            }

            using JsonDocument doc = await JsonDocument.ParseAsync(bodyStream, cancellationToken: cancellationToken);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null, false);
            }

            string? provider = root.TryGetProperty("auth_provider_code", out JsonElement providerEl) && providerEl.ValueKind == JsonValueKind.String
                ? providerEl.GetString()
                : null;

            string? authnToken = root.TryGetProperty("authn_token", out JsonElement tokenEl) && tokenEl.ValueKind == JsonValueKind.String
                ? tokenEl.GetString()
                : null;

            bool persistent = root.TryGetProperty("persistent", out JsonElement persistentEl)
                && (persistentEl.ValueKind == JsonValueKind.True || persistentEl.ValueKind == JsonValueKind.False)
                && persistentEl.GetBoolean();

            if (root.TryGetProperty("store_dedicated_auth", out JsonElement dedicatedEl)
                && dedicatedEl.ValueKind == JsonValueKind.Object)
            {
                if (string.IsNullOrWhiteSpace(provider)
                    && dedicatedEl.TryGetProperty("auth_provider_code", out JsonElement dedProvEl)
                    && dedProvEl.ValueKind == JsonValueKind.String)
                {
                    provider = dedProvEl.GetString();
                }

                if (string.IsNullOrWhiteSpace(authnToken)
                    && dedicatedEl.TryGetProperty("authn_token", out JsonElement dedTokEl)
                    && dedTokEl.ValueKind == JsonValueKind.String)
                {
                    authnToken = dedTokEl.GetString();
                }
            }

            return (provider, authnToken, persistent);
        }
        catch (JsonException)
        {
            return (null, null, false);
        }
    }

    private static Task<string?> TryParseLoginSessionIdAsync(
        Stream bodyStream,
        CancellationToken cancellationToken) =>
        TryParseJsonStringFieldAsync(bodyStream, "login_session_id", cancellationToken);

    private static async Task<string?> TryParseJsonStringFieldAsync(
        Stream bodyStream,
        string propertyName,
        CancellationToken cancellationToken)
    {
        if (!bodyStream.CanRead)
        {
            return null;
        }

        try
        {
            if (bodyStream.CanSeek)
            {
                bodyStream.Position = 0;
            }

            using JsonDocument doc = await JsonDocument.ParseAsync(bodyStream, cancellationToken: cancellationToken);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty(propertyName, out JsonElement fieldEl)
                && fieldEl.ValueKind == JsonValueKind.String)
            {
                return fieldEl.GetString();
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TryExtractJwtAccessToken(string authorizationHeader)
    {
        if (string.IsNullOrWhiteSpace(authorizationHeader))
        {
            return null;
        }

        string token = authorizationHeader.StartsWith("JWT ", StringComparison.OrdinalIgnoreCase)
            ? authorizationHeader[4..].Trim()
            : authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? authorizationHeader[7..].Trim()
                : authorizationHeader.Trim();

        string[] parts = token.Split('.');
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1]))
        {
            return null;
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
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("access_token", out JsonElement accessTokenEl)
                && accessTokenEl.ValueKind == JsonValueKind.String)
            {
                return accessTokenEl.GetString();
            }

            return null;
        }
        catch
        {
            return null;
        }
    }
}
