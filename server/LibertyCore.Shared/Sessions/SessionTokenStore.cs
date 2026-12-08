using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using StackExchange.Redis;

namespace LibertyCore.Shared.Sessions;

/// <summary>
/// Represents an issued emulator session token shared between ControlApi and Gateway.
/// </summary>
public sealed record SessionTokenRecord(
    string Token,
    string AccountId,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string? AssignedServerId = null,
    Guid? AccountGuid = null,
    string? AccountName = null,
    string? LoginSessionId = null,
    string? AuthProvider = null,
    string? SessionSecret = null);

/// <summary>
/// Indicates a valid, unexpired session token was found.
/// </summary>
public sealed record SessionFound(SessionTokenRecord Session);

/// <summary>
/// Indicates no matching session token exists.
/// </summary>
public sealed record SessionNotFound();

/// <summary>
/// Indicates a matching session token expired and was evicted.
/// </summary>
public sealed record SessionExpired(string Token);

/// <summary>
/// Closed C# 15 union for session token validation outcomes.
/// </summary>
public union SessionLookupResult(SessionFound, SessionNotFound, SessionExpired);

/// <summary>
/// Abstraction for issuing, validating, and revoking local session tokens.
/// </summary>
public interface ISessionTokenStore
{
    ValueTask<SessionTokenRecord> IssueAsync(
        string accountId,
        TimeSpan ttl,
        string? assignedServerId = null,
        CancellationToken cancellationToken = default,
        Guid? accountGuid = null,
        string? accountName = null,
        string? loginSessionId = null,
        string? authProvider = null,
        string? sessionSecret = null);

    ValueTask<SessionLookupResult> ValidateAsync(
        string token,
        CancellationToken cancellationToken = default);

    ValueTask RevokeAsync(
        string token,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Thread-safe in-memory session token store used as local fallback when Redis is unavailable.
/// </summary>
public sealed class InMemorySessionTokenStore : ISessionTokenStore
{
    private readonly ConcurrentDictionary<string, SessionTokenRecord> _tokens = new(StringComparer.Ordinal);

    public ValueTask<SessionTokenRecord> IssueAsync(
        string accountId,
        TimeSpan ttl,
        string? assignedServerId = null,
        CancellationToken cancellationToken = default,
        Guid? accountGuid = null,
        string? accountName = null,
        string? loginSessionId = null,
        string? authProvider = null,
        string? sessionSecret = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string token = GenerateSecureToken();
        var record = new SessionTokenRecord(
            token,
            accountId,
            now,
            now.Add(ttl),
            assignedServerId,
            accountGuid,
            accountName,
            loginSessionId,
            authProvider,
            sessionSecret);
        _tokens[token] = record;
        return ValueTask.FromResult(record);
    }

    public ValueTask<SessionLookupResult> ValidateAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_tokens.TryGetValue(token, out SessionTokenRecord? record))
        {
            return ValueTask.FromResult<SessionLookupResult>(new SessionNotFound());
        }

        if (record.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            _tokens.TryRemove(token, out _);
            return ValueTask.FromResult<SessionLookupResult>(new SessionExpired(token));
        }

        return ValueTask.FromResult<SessionLookupResult>(new SessionFound(record));
    }

    public ValueTask RevokeAsync(string token, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _tokens.TryRemove(token, out _);
        return ValueTask.CompletedTask;
    }

    public static string GenerateSecureToken()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}

/// <summary>
/// Redis-backed session token store with transparent in-memory fallback when Redis is unconfigured or offline.
/// </summary>
public sealed class RedisSessionTokenStore : ISessionTokenStore, IAsyncDisposable
{
    private const string KeyPrefix = "libertycore:session:";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string? _connectionString;
    private readonly InMemorySessionTokenStore _fallback = new();
    private readonly Action<string>? _warningLogger;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private ConnectionMultiplexer? _redis;
    private bool _fallbackLogged;

    public RedisSessionTokenStore(string? connectionString, Action<string>? warningLogger = null)
    {
        _connectionString = string.IsNullOrWhiteSpace(connectionString) ? null : connectionString.Trim();
        _warningLogger = warningLogger;
    }

    public async ValueTask<SessionTokenRecord> IssueAsync(
        string accountId,
        TimeSpan ttl,
        string? assignedServerId = null,
        CancellationToken cancellationToken = default,
        Guid? accountGuid = null,
        string? accountName = null,
        string? loginSessionId = null,
        string? authProvider = null,
        string? sessionSecret = null)
    {
        IDatabase? db = await TryGetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        if (db is null)
        {
            return await _fallback.IssueAsync(
                accountId,
                ttl,
                assignedServerId,
                cancellationToken,
                accountGuid,
                accountName,
                loginSessionId,
                authProvider,
                sessionSecret).ConfigureAwait(false);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string token = InMemorySessionTokenStore.GenerateSecureToken();
        var record = new SessionTokenRecord(
            token,
            accountId,
            now,
            now.Add(ttl),
            assignedServerId,
            accountGuid,
            accountName,
            loginSessionId,
            authProvider,
            sessionSecret);
        string payload = JsonSerializer.Serialize(record, JsonOptions);

        try
        {
            await db.StringSetAsync($"{KeyPrefix}{token}", payload, ttl).ConfigureAwait(false);
            return record;
        }
        catch (Exception ex)
        {
            LogFallback($"Redis write failed ({ex.Message}); falling back to in-memory session store.");
            return await _fallback.IssueAsync(
                accountId,
                ttl,
                assignedServerId,
                cancellationToken,
                accountGuid,
                accountName,
                loginSessionId,
                authProvider,
                sessionSecret).ConfigureAwait(false);
        }
    }

    public async ValueTask<SessionLookupResult> ValidateAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        IDatabase? db = await TryGetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        if (db is null)
        {
            return await _fallback.ValidateAsync(token, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            RedisValue value = await db.StringGetAsync($"{KeyPrefix}{token}").ConfigureAwait(false);
            if (!value.HasValue)
            {
                return await _fallback.ValidateAsync(token, cancellationToken).ConfigureAwait(false);
            }

            SessionTokenRecord? record = JsonSerializer.Deserialize<SessionTokenRecord>(value.ToString(), JsonOptions);
            if (record is null)
            {
                return new SessionNotFound();
            }

            if (record.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                await db.KeyDeleteAsync($"{KeyPrefix}{token}").ConfigureAwait(false);
                return new SessionExpired(token);
            }

            return new SessionFound(record);
        }
        catch (Exception ex)
        {
            LogFallback($"Redis read failed ({ex.Message}); falling back to in-memory session store.");
            return await _fallback.ValidateAsync(token, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask RevokeAsync(string token, CancellationToken cancellationToken = default)
    {
        await _fallback.RevokeAsync(token, cancellationToken).ConfigureAwait(false);

        IDatabase? db = await TryGetDatabaseAsync(cancellationToken).ConfigureAwait(false);
        if (db is null)
        {
            return;
        }

        try
        {
            await db.KeyDeleteAsync($"{KeyPrefix}{token}").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFallback($"Redis delete failed ({ex.Message}).");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_redis is not null)
        {
            await _redis.DisposeAsync().ConfigureAwait(false);
            _redis = null;
        }

        _connectLock.Dispose();
    }

    private async ValueTask<IDatabase?> TryGetDatabaseAsync(CancellationToken cancellationToken)
    {
        if (_connectionString is null)
        {
            return null;
        }

        if (_redis is { IsConnected: true })
        {
            return _redis.GetDatabase();
        }

        await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_redis is { IsConnected: true })
            {
                return _redis.GetDatabase();
            }

            var options = ConfigurationOptions.Parse(_connectionString);
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = 1000;

            _redis ??= await ConnectionMultiplexer.ConnectAsync(options).ConfigureAwait(false);
            if (_redis.IsConnected)
            {
                return _redis.GetDatabase();
            }

            LogFallback("Redis is not connected; using in-memory session store fallback.");
            return null;
        }
        catch (Exception ex)
        {
            LogFallback($"Redis connection unavailable ({ex.Message}); using in-memory session store fallback.");
            return null;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private void LogFallback(string message)
    {
        if (_fallbackLogged)
        {
            return;
        }

        _fallbackLogged = true;
        _warningLogger?.Invoke(message);
    }
}
