using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Repository backed by PostgreSQL via EF Core when configured and reachable,
/// falling back cleanly to JSON persistence under captures/characters.json for offline emulation.
/// </summary>
public sealed class HybridCharacterRepository : ICharacterRepository
{
    private const int TutorialZoneId = 20202;
    private const float TutorialSpawnX = -856133.625f;
    private const float TutorialSpawnY = 630478.1875f;
    private const float TutorialSpawnZ = -51117.01171875f;
    private const int DefaultYaw = 37864;
    private const int DefaultMaxHp = 5562;
    private const int DefaultMaxMp = 3000;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly DbContextOptions<LibertyCoreDbContext>? _dbOptions;
    private readonly string _fallbackFilePath;
    private readonly Action<string>? _warnLogger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _fileLock = new(1, 1);
    private bool _postgresInitialized;
    private bool _postgresUnavailable;

    public HybridCharacterRepository(
        string? postgresConnectionString,
        string? fallbackFilePath = null,
        Action<string>? warnLogger = null)
    {
        _warnLogger = warnLogger;
        _fallbackFilePath = string.IsNullOrWhiteSpace(fallbackFilePath)
            ? ResolveDefaultFallbackPath()
            : fallbackFilePath;

        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            var optionsBuilder = new DbContextOptionsBuilder<LibertyCoreDbContext>();
            optionsBuilder.UseNpgsql(postgresConnectionString);
            _dbOptions = optionsBuilder.Options;
        }
        else
        {
            _postgresUnavailable = true;
        }
    }

    public async Task<AccountEntity> UpsertAccountAsync(
        string accountId,
        Guid accountGuid,
        string username,
        string? steamId,
        string authProvider,
        string? sessionToken,
        DateTimeOffset? sessionExpiresAt,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                AccountEntity? existing = await db.Accounts
                    .FirstOrDefaultAsync(a => a.AccountId == accountId, cancellationToken)
                    .ConfigureAwait(false);

                if (existing is null)
                {
                    var created = new AccountEntity
                    {
                        AccountId = accountId,
                        AccountGuid = accountGuid,
                        Username = username,
                        SteamId = steamId,
                        AuthProvider = authProvider,
                        SessionToken = sessionToken,
                        SessionExpiresAt = sessionExpiresAt,
                        CreatedAt = now,
                        LastLoginAt = now
                    };
                    db.Accounts.Add(created);
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    return created;
                }

                existing.Username = username;
                if (!string.IsNullOrWhiteSpace(steamId))
                {
                    existing.SteamId = steamId;
                }

                existing.AuthProvider = authProvider;
                if (sessionToken is not null)
                {
                    existing.SessionToken = sessionToken;
                    existing.SessionExpiresAt = sessionExpiresAt;
                }

                existing.LastLoginAt = now;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return existing;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        return new AccountEntity
        {
            AccountId = accountId,
            AccountGuid = accountGuid,
            Username = username,
            SteamId = steamId,
            AuthProvider = authProvider,
            SessionToken = sessionToken,
            SessionExpiresAt = sessionExpiresAt,
            CreatedAt = now,
            LastLoginAt = now
        };
    }

    public async Task<IReadOnlyList<WorldServerEntity>> ListWorldServersAsync(CancellationToken cancellationToken)
    {
        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                return await db.WorldServers
                    .AsNoTracking()
                    .OrderBy(w => w.WorldId)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        return
        [
            new WorldServerEntity
            {
                WorldId = LibertyCoreDbContext.DefaultWorldId,
                WorldCode = LibertyCoreDbContext.DefaultWorldCode,
                RegionCode = "AS",
                Name = "LibertyCore Local",
                GatewayHost = "127.0.0.1",
                GatewayPort = 10000,
                WorldPort = 11000,
                Status = "Good",
                Population = 0
            }
        ];
    }

    public async Task<IReadOnlyList<CharacterEntity>> ListCharactersAsync(string accountId, CancellationToken cancellationToken)
    {
        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                return await db.Characters
                    .AsNoTracking()
                    .Where(c => c.AccountId == accountId)
                    .OrderBy(c => c.SlotIndex)
                    .ThenBy(c => c.CharacterId)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            return all.Where(c => string.Equals(c.AccountId, accountId, StringComparison.Ordinal))
                .OrderBy(c => c.SlotIndex)
                .ToList();
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task<bool> IsNameAvailableAsync(int worldCode, string characterName, CancellationToken cancellationToken)
    {
        string trimmed = SanitizeName(characterName);
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                string lower = trimmed.ToLowerInvariant();
                return !await db.Characters
                    .AsNoTracking()
                    .AnyAsync(c => c.Name.ToLower() == lower, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            return !all.Any(c => string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task<CharacterEntity> CreateCharacterAsync(
        string accountId,
        int worldId,
        int worldCode,
        string characterName,
        int bodyType,
        byte[] appearanceBlob,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var entity = new CharacterEntity
        {
            CharacterId = GeneratePositiveInt64(minInclusive: 31_000_000, maxExclusive: 99_999_999),
            CharacterGuid = GeneratePositiveInt64(minInclusive: 600_000_000_000_000_000, maxExclusive: 799_999_999_999_999_999),
            AccountId = accountId,
            WorldId = worldId,
            WorldCode = worldCode,
            Name = SanitizeName(characterName),
            BodyType = bodyType <= 0 ? 2 : bodyType,
            AppearanceBlob = appearanceBlob.ToArray(),
            Level = 1,
            Experience = 0,
            CurrentHp = DefaultMaxHp,
            MaxHp = DefaultMaxHp,
            CurrentMp = DefaultMaxMp,
            MaxMp = DefaultMaxMp,
            ZoneId = TutorialZoneId,
            PosX = TutorialSpawnX,
            PosY = TutorialSpawnY,
            PosZ = TutorialSpawnZ,
            Yaw = DefaultYaw,
            GuildName = string.Empty,
            CreatedAt = now,
            LastPlayedAt = now
        };
        EnsureInMemoryStarterLoadout(entity);

        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                await EnsureAccountAndWorldExistAsync(db, accountId, worldId, worldCode, now, cancellationToken)
                    .ConfigureAwait(false);

                int nextSlot = await db.Characters
                    .Where(c => c.AccountId == accountId && c.WorldId == worldId)
                    .Select(c => (int?)c.SlotIndex)
                    .MaxAsync(cancellationToken)
                    .ConfigureAwait(false) is int maxSlot
                    ? maxSlot + 1
                    : 0;
                entity.SlotIndex = nextSlot;

                db.Characters.Add(entity);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return entity;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            entity.SlotIndex = all
                .Where(c => string.Equals(c.AccountId, accountId, StringComparison.Ordinal) && c.WorldId == worldId)
                .Select(c => c.SlotIndex)
                .DefaultIfEmpty(-1)
                .Max() + 1;
            all.Add(entity);
            await SaveFallbackAsync(all, cancellationToken).ConfigureAwait(false);
            return entity;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task<CharacterEntity?> GetByCharacterIdAsync(ulong characterId, CancellationToken cancellationToken)
    {
        long signedId = unchecked((long)characterId);
        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                return await db.Characters
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.CharacterId == signedId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            return all.FirstOrDefault(c => c.CharacterId == signedId);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task<CharacterEntity?> GetByTransferTicketAsync(string transferTicket, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(transferTicket))
        {
            return null;
        }

        string normalized = transferTicket.Trim();
        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                CharacterEntity? entity = await db.Characters
                    .Include(c => c.EquipmentItems)
                    .Include(c => c.InventoryItems)
                    .Include(c => c.Skills)
                    .FirstOrDefaultAsync(c => c.LastTransferTicket == normalized, cancellationToken)
                    .ConfigureAwait(false);
                if (entity is not null)
                {
                    await EnsurePostgresStarterLoadoutAsync(db, entity, cancellationToken).ConfigureAwait(false);
                }

                return entity;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            CharacterEntity? found = all.FirstOrDefault(c => string.Equals(c.LastTransferTicket, normalized, StringComparison.OrdinalIgnoreCase));
            if (found is not null)
            {
                EnsureInMemoryStarterLoadout(found);
            }

            return found;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task<CharacterEntity?> GetMostRecentAsync(string? accountId, CancellationToken cancellationToken)
    {
        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                IQueryable<CharacterEntity> query = db.Characters
                    .Include(c => c.EquipmentItems)
                    .Include(c => c.InventoryItems)
                    .Include(c => c.Skills);
                if (!string.IsNullOrWhiteSpace(accountId))
                {
                    query = query.Where(c => c.AccountId == accountId);
                }

                CharacterEntity? entity = await query
                    .OrderByDescending(c => c.LastPlayedAt)
                    .ThenByDescending(c => c.CharacterId)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (entity is not null)
                {
                    await EnsurePostgresStarterLoadoutAsync(db, entity, cancellationToken).ConfigureAwait(false);
                }

                return entity;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            IEnumerable<CharacterEntity> filtered = string.IsNullOrWhiteSpace(accountId)
                ? all
                : all.Where(c => string.Equals(c.AccountId, accountId, StringComparison.Ordinal));
            CharacterEntity? found = filtered.OrderByDescending(c => c.LastPlayedAt).FirstOrDefault();
            if (found is not null)
            {
                EnsureInMemoryStarterLoadout(found);
            }

            return found;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task SetTransferTicketAsync(ulong characterId, string transferTicket, CancellationToken cancellationToken)
    {
        long signedId = unchecked((long)characterId);
        string normalized = transferTicket.Trim();

        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                CharacterEntity? entity = await db.Characters
                    .FirstOrDefaultAsync(c => c.CharacterId == signedId, cancellationToken)
                    .ConfigureAwait(false);
                if (entity is null)
                {
                    return;
                }

                entity.LastTransferTicket = normalized;
                entity.LastPlayedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            CharacterEntity? entity = all.FirstOrDefault(c => c.CharacterId == signedId);
            if (entity is null)
            {
                return;
            }

            entity.LastTransferTicket = normalized;
            entity.LastPlayedAt = DateTimeOffset.UtcNow;
            await SaveFallbackAsync(all, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task<bool> UpdateCharacterNameAsync(ulong characterId, string newName, CancellationToken cancellationToken)
    {
        string trimmed = SanitizeName(newName);
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        long signedId = unchecked((long)characterId);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                CharacterEntity? entity = await db.Characters
                    .FirstOrDefaultAsync(c => c.CharacterId == signedId, cancellationToken)
                    .ConfigureAwait(false);
                if (entity is null)
                {
                    return false;
                }

                entity.Name = trimmed;
                entity.LastPlayedAt = now;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            CharacterEntity? entity = all.FirstOrDefault(c => c.CharacterId == signedId);
            if (entity is null)
            {
                return false;
            }

            entity.Name = trimmed;
            entity.LastPlayedAt = now;
            await SaveFallbackAsync(all, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task UpdateCharacterPositionAsync(
        ulong characterId,
        int zoneId,
        float x,
        float y,
        float z,
        CancellationToken cancellationToken)
    {
        long signedId = unchecked((long)characterId);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                CharacterEntity? entity = await db.Characters
                    .FirstOrDefaultAsync(c => c.CharacterId == signedId, cancellationToken)
                    .ConfigureAwait(false);
                if (entity is null)
                {
                    return;
                }

                entity.ZoneId = zoneId;
                entity.PosX = x;
                entity.PosY = y;
                entity.PosZ = z;
                entity.LastPlayedAt = now;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            CharacterEntity? entity = all.FirstOrDefault(c => c.CharacterId == signedId);
            if (entity is null)
            {
                return;
            }

            entity.ZoneId = zoneId;
            entity.PosX = x;
            entity.PosY = y;
            entity.PosZ = z;
            entity.LastPlayedAt = now;
            await SaveFallbackAsync(all, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task UpdateCharacterVitalsAsync(
        ulong characterId,
        int currentHp,
        int maxHp,
        int currentMp,
        int maxMp,
        CancellationToken cancellationToken)
    {
        long signedId = unchecked((long)characterId);
        int safeMaxHp = maxHp > 0 ? maxHp : DefaultMaxHp;
        int safeCurrentHp = currentHp > 0 ? Math.Min(currentHp, safeMaxHp) : safeMaxHp;
        int safeMaxMp = maxMp > 0 ? maxMp : DefaultMaxMp;
        int safeCurrentMp = currentMp >= 0 ? Math.Min(currentMp, safeMaxMp) : safeMaxMp;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (await TryEnsurePostgresAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions!);
                CharacterEntity? entity = await db.Characters
                    .FirstOrDefaultAsync(c => c.CharacterId == signedId, cancellationToken)
                    .ConfigureAwait(false);
                if (entity is null)
                {
                    return;
                }

                entity.CurrentHp = safeCurrentHp;
                entity.MaxHp = safeMaxHp;
                entity.CurrentMp = safeCurrentMp;
                entity.MaxMp = safeMaxMp;
                entity.LastPlayedAt = now;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MarkPostgresFallback(ex);
            }
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<CharacterEntity> all = await LoadFallbackAsync(cancellationToken).ConfigureAwait(false);
            CharacterEntity? entity = all.FirstOrDefault(c => c.CharacterId == signedId);
            if (entity is null)
            {
                return;
            }

            entity.CurrentHp = safeCurrentHp;
            entity.MaxHp = safeMaxHp;
            entity.CurrentMp = safeCurrentMp;
            entity.MaxMp = safeMaxMp;
            entity.LastPlayedAt = now;
            await SaveFallbackAsync(all, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    private static async Task EnsureAccountAndWorldExistAsync(
        LibertyCoreDbContext db,
        string accountId,
        int worldId,
        int worldCode,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        bool accountExists = await db.Accounts.AnyAsync(a => a.AccountId == accountId, cancellationToken).ConfigureAwait(false);
        if (!accountExists)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"libertycore:account:{accountId}"));
            var accountGuid = new Guid(hash.AsSpan(0, 16));
            db.Accounts.Add(new AccountEntity
            {
                AccountId = accountId,
                AccountGuid = accountGuid,
                Username = accountId,
                AuthProvider = "local",
                CreatedAt = now,
                LastLoginAt = now
            });
        }

        bool worldExists = await db.WorldServers.AnyAsync(w => w.WorldId == worldId, cancellationToken).ConfigureAwait(false);
        if (!worldExists)
        {
            db.WorldServers.Add(new WorldServerEntity
            {
                WorldId = worldId,
                WorldCode = worldCode,
                RegionCode = "AS",
                Name = $"LibertyCore World {worldId}",
                GatewayHost = "127.0.0.1",
                GatewayPort = 10000,
                WorldPort = 11000,
                Status = "Good",
                Population = 0
            });
        }

        if (!accountExists || !worldExists)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> TryEnsurePostgresAsync(CancellationToken cancellationToken)
    {
        if (_postgresUnavailable || _dbOptions is null)
        {
            return false;
        }

        if (_postgresInitialized)
        {
            return true;
        }

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_postgresUnavailable)
            {
                return false;
            }

            if (_postgresInitialized)
            {
                return true;
            }

            await using var db = new LibertyCoreDbContext(_dbOptions);
            await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            _postgresInitialized = true;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MarkPostgresFallback(ex);
            return false;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private void MarkPostgresFallback(Exception ex)
    {
        if (_postgresUnavailable)
        {
            return;
        }

        _postgresUnavailable = true;
        _warnLogger?.Invoke($"PostgreSQL unavailable ({ex.Message}); falling back to JSON store at {_fallbackFilePath}");
    }

    private async Task<List<CharacterEntity>> LoadFallbackAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_fallbackFilePath))
        {
            return [];
        }

        string json = await File.ReadAllTextAsync(_fallbackFilePath, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        List<CharacterEntity> list = JsonSerializer.Deserialize<List<CharacterEntity>>(json, JsonOptions) ?? [];
        foreach (CharacterEntity item in list)
        {
            if (item.MaxHp <= 0)
            {
                item.MaxHp = DefaultMaxHp;
            }

            if (item.CurrentHp <= 0)
            {
                item.CurrentHp = item.MaxHp;
            }

            if (item.MaxMp <= 0)
            {
                item.MaxMp = DefaultMaxMp;
            }

            if (item.CurrentMp <= 0)
            {
                item.CurrentMp = item.MaxMp;
            }
        }

        return list;
    }

    private async Task SaveFallbackAsync(List<CharacterEntity> characters, CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(_fallbackFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string json = JsonSerializer.Serialize(characters, JsonOptions);
        await File.WriteAllTextAsync(_fallbackFilePath, json, cancellationToken).ConfigureAwait(false);
    }

    private static bool EnsureInMemoryStarterLoadout(CharacterEntity character)
    {
        bool changed = false;
        long baseGuid = 2892951727577600000L + (Math.Abs(character.CharacterId) % 1_000_000L);

        if (character.EquipmentItems.Count == 0)
        {
            foreach (StarterLoadoutSeed.EquipmentSeed eq in StarterLoadoutSeed.StarterEquipment)
            {
                character.EquipmentItems.Add(new CharacterEquipmentEntity
                {
                    CharacterId = character.CharacterId,
                    EquipSlot = eq.EquipSlot,
                    ItemTemplateId = eq.ItemTemplateId,
                    ItemGuid = baseGuid + eq.EquipSlot,
                    EnhancementLevel = 0
                });
            }
            changed = true;
        }

        if (character.InventoryItems.Count == 0)
        {
            character.InventoryItems.Add(new CharacterInventoryEntity
            {
                CharacterId = character.CharacterId,
                BagSlot = StarterLoadoutSeed.StarterPotionBagSlot,
                ItemTemplateId = StarterLoadoutSeed.StarterPotionTemplateId,
                Quantity = StarterLoadoutSeed.StarterPotionQuantity,
                ItemGuid = baseGuid + 100L,
                AcquiredAt = DateTimeOffset.UtcNow
            });
            changed = true;
        }

        if (character.Skills.Count == 0)
        {
            foreach (StarterLoadoutSeed.SkillSeed sk in StarterLoadoutSeed.StarterSkills)
            {
                character.Skills.Add(new CharacterSkillEntity
                {
                    CharacterId = character.CharacterId,
                    SkillId = sk.SkillId,
                    SkillLevel = sk.SkillLevel,
                    EquippedVariantId = sk.EquippedVariantId,
                    SlotIndex = sk.SlotIndex,
                    Flags = sk.Flags
                });
            }
            changed = true;
        }

        return changed;
    }

    private static async Task EnsurePostgresStarterLoadoutAsync(
        LibertyCoreDbContext db,
        CharacterEntity character,
        CancellationToken cancellationToken)
    {
        if (EnsureInMemoryStarterLoadout(character))
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static string SanitizeName(string? rawName) =>
        string.IsNullOrWhiteSpace(rawName)
            ? string.Empty
            : rawName.Replace("\0", string.Empty, StringComparison.Ordinal).Trim();

    private static long GeneratePositiveInt64(long minInclusive, long maxExclusive)
    {
        ulong range = (ulong)(maxExclusive - minInclusive);
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        ulong sample = BitConverter.ToUInt64(bytes);
        return minInclusive + (long)(sample % range);
    }

    private static string ResolveDefaultFallbackPath()
    {
        string current = AppContext.BaseDirectory;
        for (int i = 0; i < 6; i++)
        {
            string candidate = Path.Combine(current, "captures");
            if (Directory.Exists(candidate))
            {
                return Path.Combine(candidate, "characters.json");
            }

            DirectoryInfo? parent = Directory.GetParent(current);
            if (parent is null)
            {
                break;
            }

            current = parent.FullName;
        }

        return Path.Combine(Directory.GetCurrentDirectory(), "captures", "characters.json");
    }
}
