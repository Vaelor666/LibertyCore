using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Read-only lookup service for static template tables (items, skills, quests, NPC templates,
/// safe points, static NPC spawns, and localization strings) with verified fallback defaults.
/// </summary>
public sealed class PostgresGameDataRepository : IGameDataRepository
{
    private const float DefaultPlayerMoveSpeed = 600.0f;

    private static readonly ZoneSafePointEntity TutorialDefaultSafePoint = new()
    {
        Id = 2020201,
        ZoneId = 20202,
        Name = "Tutorial Island Spawn",
        PosX = -856133.625f,
        PosY = 630478.1875f,
        PosZ = -51117.01171875f,
        Yaw = 37864,
        IsDefaultSpawn = true
    };

    private static readonly ZoneSafePointEntity OpenWorldDefaultSafePoint = new()
    {
        Id = 2021201,
        ZoneId = 20212,
        Name = "Open World Safe Place",
        PosX = -881360.25f,
        PosY = 617221.8125f,
        PosZ = -43119.6171875f,
        Yaw = 104068,
        IsDefaultSpawn = true
    };

    private readonly DbContextOptions<LibertyCoreDbContext>? _dbOptions;
    private readonly Action<string>? _warnLogger;
    private WorldTemplateCatalog? _cachedCatalog;

    public WorldTemplateCatalog? CachedCatalog => Volatile.Read(ref _cachedCatalog);

    public PostgresGameDataRepository(
        string? postgresConnectionString,
        Action<string>? warnLogger = null)
    {
        _warnLogger = warnLogger;
        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            var optionsBuilder = new DbContextOptionsBuilder<LibertyCoreDbContext>();
            optionsBuilder.UseNpgsql(postgresConnectionString);
            _dbOptions = optionsBuilder.Options;
        }
    }

    public async Task<WorldTemplateCatalog> LoadWorldCatalogAsync(CancellationToken cancellationToken)
    {
        if (_dbOptions is not null)
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions);

                Dictionary<int, SkillTemplateEntity> skills = await db.SkillTemplates
                    .AsNoTracking()
                    .ToDictionaryAsync(x => x.SkillId, cancellationToken)
                    .ConfigureAwait(false);

                Dictionary<int, ItemTemplateEntity> items = await db.ItemTemplates
                    .AsNoTracking()
                    .ToDictionaryAsync(x => x.ItemId, cancellationToken)
                    .ConfigureAwait(false);

                Dictionary<int, NpcTemplateEntity> npcs = await db.NpcTemplates
                    .AsNoTracking()
                    .ToDictionaryAsync(x => x.NpcId, cancellationToken)
                    .ConfigureAwait(false);

                StaticNpcSpawnEntity[] spawns = await db.StaticNpcSpawns
                    .AsNoTracking()
                    .OrderBy(x => x.ZoneId)
                    .ThenBy(x => x.Id)
                    .ToArrayAsync(cancellationToken)
                    .ConfigureAwait(false);

                Dictionary<int, QuestTemplateEntity> quests = await db.QuestTemplates
                    .AsNoTracking()
                    .ToDictionaryAsync(x => x.QuestId, cancellationToken)
                    .ConfigureAwait(false);

                ZoneSafePointEntity[] safePoints = await db.ZoneSafePoints
                    .AsNoTracking()
                    .OrderByDescending(x => x.IsDefaultSpawn)
                    .ThenBy(x => x.Id)
                    .ToArrayAsync(cancellationToken)
                    .ConfigureAwait(false);

                int localizationCount = await db.LocalizationStrings
                    .AsNoTracking()
                    .CountAsync(cancellationToken)
                    .ConfigureAwait(false);

                Dictionary<int, SkillEffectEntity> skillEffects = [];
                SkillSetEntity[] skillSets = [];
                try
                {
                    skillEffects = await db.SkillEffects
                        .AsNoTracking()
                        .ToDictionaryAsync(x => x.SkillId, cancellationToken)
                        .ConfigureAwait(false);
                    skillSets = await db.SkillSets
                        .AsNoTracking()
                        .OrderBy(x => x.ComplexGuid)
                        .ThenBy(x => x.ComboStep)
                        .ToArrayAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _warnLogger?.Invoke($"PostgresGameDataRepository skill_effects/skill_sets load skipped: {ex.Message}");
                }

                Dictionary<uint, SkillSetComboMetadata> skillSetCombos = ParseSkillSetCombos(skills.Values);

                var catalog = new WorldTemplateCatalog(
                    skills,
                    items,
                    npcs,
                    spawns,
                    quests,
                    safePoints,
                    localizationCount,
                    LoadedFromPostgres: true,
                    SkillSetCombos: skillSetCombos,
                    SkillEffects: skillEffects,
                    SkillSets: skillSets);

                Volatile.Write(ref _cachedCatalog, catalog);
                return catalog;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _warnLogger?.Invoke($"PostgresGameDataRepository startup catalog load failed: {ex.Message}");
            }
        }

        var fallback = new WorldTemplateCatalog(
            new Dictionary<int, SkillTemplateEntity>(),
            new Dictionary<int, ItemTemplateEntity>(),
            new Dictionary<int, NpcTemplateEntity>(),
            [],
            new Dictionary<int, QuestTemplateEntity>(),
            [TutorialDefaultSafePoint, OpenWorldDefaultSafePoint],
            0,
            LoadedFromPostgres: false);

        Volatile.Write(ref _cachedCatalog, fallback);
        return fallback;
    }

    public async Task<ZoneSafePointEntity> GetDefaultSafePointAsync(int zoneId, CancellationToken cancellationToken)
    {
        if (CachedCatalog is { LoadedFromPostgres: true } cached)
        {
            ZoneSafePointEntity? cachedMatch = cached.SafePoints
                .Where(x => x.ZoneId == zoneId)
                .OrderByDescending(x => x.IsDefaultSpawn)
                .ThenBy(x => x.Id)
                .FirstOrDefault();
            if (cachedMatch is not null)
            {
                return cachedMatch;
            }
        }
        if (_dbOptions is not null)
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions);
                ZoneSafePointEntity? match = await db.ZoneSafePoints
                    .AsNoTracking()
                    .Where(x => x.ZoneId == zoneId)
                    .OrderByDescending(x => x.IsDefaultSpawn)
                    .ThenBy(x => x.Id)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (match is not null)
                {
                    return match;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _warnLogger?.Invoke($"PostgresGameDataRepository safe-point lookup fallback for zone {zoneId}: {ex.Message}");
            }
        }

        return zoneId == OpenWorldDefaultSafePoint.ZoneId
            ? OpenWorldDefaultSafePoint
            : TutorialDefaultSafePoint;
    }

    public async Task<ItemTemplateEntity?> GetItemTemplateAsync(int itemId, CancellationToken cancellationToken)
    {
        if (CachedCatalog is { LoadedFromPostgres: true } cached)
        {
            return cached.Items.GetValueOrDefault(itemId);
        }

        if (_dbOptions is null)
        {
            return null;
        }

        try
        {
            await using var db = new LibertyCoreDbContext(_dbOptions);
            return await db.ItemTemplates
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.ItemId == itemId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _warnLogger?.Invoke($"PostgresGameDataRepository item lookup failed for {itemId}: {ex.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyList<StarterLoadoutSeed.EquipmentSeed>> GetStarterEquipmentAsync(CancellationToken cancellationToken)
    {
        if (CachedCatalog is { LoadedFromPostgres: true } cached && cached.Items.Count > 0)
        {
            var dedupBySlot = new Dictionary<int, ItemTemplateEntity>();
            foreach (ItemTemplateEntity item in cached.Items.Values
                .Where(x => x.EquipSlot != null)
                .OrderBy(x => x.EquipSlot)
                .ThenBy(x => x.ItemId))
            {
                if (item.EquipSlot is int slot)
                {
                    dedupBySlot.TryAdd(slot, item);
                }
            }

            if (dedupBySlot.Count >= StarterLoadoutSeed.StarterEquipment.Count)
            {
                return dedupBySlot.Values
                    .OrderBy(x => x.EquipSlot)
                    .Select((x, idx) => new StarterLoadoutSeed.EquipmentSeed(
                        EquipSlot: x.EquipSlot!.Value,
                        ItemSlotIndex: x.ItemSlotIndex ?? (idx * 2),
                        ItemTemplateId: x.ItemId))
                    .ToArray();
            }
        }

        if (_dbOptions is not null)
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions);
                ItemTemplateEntity[] starterTemplates = await db.ItemTemplates
                    .AsNoTracking()
                    .Where(x => x.EquipSlot != null)
                    .OrderBy(x => x.EquipSlot)
                    .ThenBy(x => x.ItemId)
                    .ToArrayAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (starterTemplates.Length > 0)
                {
                    var dedupBySlot = new Dictionary<int, ItemTemplateEntity>();
                    foreach (ItemTemplateEntity item in starterTemplates)
                    {
                        if (item.EquipSlot is int slot)
                        {
                            dedupBySlot.TryAdd(slot, item);
                        }
                    }

                    // Only override the verified StarterLoadoutSeed if all primary slots (or a full starter set) exist.
                    if (dedupBySlot.Count >= StarterLoadoutSeed.StarterEquipment.Count)
                    {
                        return dedupBySlot.Values
                            .OrderBy(x => x.EquipSlot)
                            .Select((x, idx) => new StarterLoadoutSeed.EquipmentSeed(
                                EquipSlot: x.EquipSlot!.Value,
                                ItemSlotIndex: x.ItemSlotIndex ?? (idx * 2),
                                ItemTemplateId: x.ItemId))
                            .ToArray();
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _warnLogger?.Invoke($"PostgresGameDataRepository starter equipment lookup fallback: {ex.Message}");
            }
        }

        return StarterLoadoutSeed.StarterEquipment;
    }

    public async Task<SkillTemplateEntity?> GetSkillTemplateAsync(int skillId, CancellationToken cancellationToken)
    {
        if (CachedCatalog is { LoadedFromPostgres: true } cached)
        {
            return cached.Skills.GetValueOrDefault(skillId);
        }

        if (_dbOptions is null)
        {
            return null;
        }

        try
        {
            await using var db = new LibertyCoreDbContext(_dbOptions);
            return await db.SkillTemplates
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.SkillId == skillId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _warnLogger?.Invoke($"PostgresGameDataRepository skill lookup failed for {skillId}: {ex.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyDictionary<int, SkillTemplateEntity>> GetSkillTemplatesByIdsAsync(
        IEnumerable<int> skillIds,
        CancellationToken cancellationToken)
    {
        List<int> ids = [.. skillIds.Where(id => id > 0).Distinct()];
        if (ids.Count == 0)
        {
            return new Dictionary<int, SkillTemplateEntity>();
        }

        if (CachedCatalog is { LoadedFromPostgres: true } cached && cached.Skills.Count > 0)
        {
            var matched = new Dictionary<int, SkillTemplateEntity>();
            foreach (int id in ids)
            {
                if (cached.Skills.TryGetValue(id, out SkillTemplateEntity? tpl))
                {
                    matched[id] = tpl;
                }
            }

            return matched;
        }

        if (_dbOptions is null)
        {
            return new Dictionary<int, SkillTemplateEntity>();
        }

        try
        {
            await using var db = new LibertyCoreDbContext(_dbOptions);
            SkillTemplateEntity[] rows = await db.SkillTemplates
                .AsNoTracking()
                .Where(x => ids.Contains(x.SkillId))
                .ToArrayAsync(cancellationToken)
                .ConfigureAwait(false);

            return rows.ToDictionary(x => x.SkillId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _warnLogger?.Invoke($"PostgresGameDataRepository skill batch lookup failed: {ex.Message}");
            return new Dictionary<int, SkillTemplateEntity>();
        }
    }

    public async Task<IReadOnlyList<StarterLoadoutSeed.SkillSeed>> GetStarterSkillsAsync(CancellationToken cancellationToken)
    {
        if (CachedCatalog is { LoadedFromPostgres: true } cached && cached.Skills.Count >= StarterLoadoutSeed.StarterSkills.Count)
        {
            var selected = new List<StarterLoadoutSeed.SkillSeed>(StarterLoadoutSeed.StarterSkills.Count);
            foreach (StarterLoadoutSeed.SkillSeed seed in StarterLoadoutSeed.StarterSkills)
            {
                if (cached.Skills.TryGetValue(seed.SkillId, out SkillTemplateEntity? tpl))
                {
                    selected.Add(seed with
                    {
                        EquippedVariantId = tpl.DefaultVariantId > 0 ? tpl.DefaultVariantId : seed.EquippedVariantId
                    });
                }
            }

            if (selected.Count > 0)
            {
                return selected;
            }
        }

        if (_dbOptions is not null)
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions);
                SkillTemplateEntity[] dbSkills = await db.SkillTemplates
                    .AsNoTracking()
                    .OrderBy(x => x.SkillId)
                    .ToArrayAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (dbSkills.Length >= StarterLoadoutSeed.StarterSkills.Count)
                {
                    // Merge imported skill metadata with verified starter variants/unlock levels.
                    var seedById = StarterLoadoutSeed.StarterSkills.ToDictionary(x => x.SkillId);
                    var selected = dbSkills
                        .Where(x => seedById.ContainsKey(x.SkillId))
                        .Select(x =>
                        {
                            StarterLoadoutSeed.SkillSeed seed = seedById[x.SkillId];
                            return seed with
                            {
                                EquippedVariantId = x.DefaultVariantId > 0 ? x.DefaultVariantId : seed.EquippedVariantId
                            };
                        })
                        .ToList();

                    if (selected.Count > 0)
                    {
                        return selected;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _warnLogger?.Invoke($"PostgresGameDataRepository starter skills lookup fallback: {ex.Message}");
            }
        }

        return StarterLoadoutSeed.StarterSkills;
    }

    public async Task<float> GetDefaultMoveSpeedAsync(CancellationToken cancellationToken)
    {
        if (CachedCatalog is { LoadedFromPostgres: true } cached)
        {
            float? cachedSpeed = cached.Npcs.Values
                .Where(x => x.NameKey == "Player_Default" || x.NpcId == 1)
                .Select(x => (float?)x.MoveSpeed)
                .FirstOrDefault();
            if (cachedSpeed is > 100.0f)
            {
                return cachedSpeed.Value;
            }
        }

        if (_dbOptions is not null)
        {
            try
            {
                await using var db = new LibertyCoreDbContext(_dbOptions);
                float? playerSpeed = await db.NpcTemplates
                    .AsNoTracking()
                    .Where(x => x.NameKey == "Player_Default" || x.NpcId == 1)
                    .Select(x => (float?)x.MoveSpeed)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (playerSpeed is > 100.0f)
                {
                    return playerSpeed.Value;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _warnLogger?.Invoke($"PostgresGameDataRepository move-speed lookup fallback: {ex.Message}");
            }
        }

        return DefaultPlayerMoveSpeed;
    }

    public async Task<QuestTemplateEntity?> GetQuestTemplateAsync(int questId, CancellationToken cancellationToken)
    {
        if (CachedCatalog is { LoadedFromPostgres: true } cached)
        {
            return cached.Quests.GetValueOrDefault(questId);
        }

        if (_dbOptions is null)
        {
            return null;
        }

        try
        {
            await using var db = new LibertyCoreDbContext(_dbOptions);
            return await db.QuestTemplates
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.QuestId == questId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _warnLogger?.Invoke($"PostgresGameDataRepository quest lookup failed for {questId}: {ex.Message}");
            return null;
        }
    }

    public async Task<NpcTemplateEntity?> GetNpcTemplateAsync(int npcId, CancellationToken cancellationToken)
    {
        if (CachedCatalog is { LoadedFromPostgres: true } cached)
        {
            return cached.Npcs.GetValueOrDefault(npcId);
        }

        if (_dbOptions is null)
        {
            return null;
        }

        try
        {
            await using var db = new LibertyCoreDbContext(_dbOptions);
            return await db.NpcTemplates
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.NpcId == npcId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _warnLogger?.Invoke($"PostgresGameDataRepository npc template lookup failed for {npcId}: {ex.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyList<StaticNpcSpawnEntity>> GetStaticNpcSpawnsByZoneAsync(int zoneId, CancellationToken cancellationToken)
    {
        if (CachedCatalog is { LoadedFromPostgres: true } cached)
        {
            return cached.StaticNpcSpawns
                .Where(x => x.ZoneId == zoneId)
                .OrderBy(x => x.Id)
                .ToArray();
        }

        if (_dbOptions is null)
        {
            return [];
        }

        try
        {
            await using var db = new LibertyCoreDbContext(_dbOptions);
            return await db.StaticNpcSpawns
                .AsNoTracking()
                .Where(x => x.ZoneId == zoneId)
                .OrderBy(x => x.Id)
                .ToArrayAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _warnLogger?.Invoke($"PostgresGameDataRepository static NPC spawn lookup failed for zone {zoneId}: {ex.Message}");
            return [];
        }
    }

    public async Task<string?> GetLocalizationAsync(string stringKey, CancellationToken cancellationToken)
    {
        if (_dbOptions is null || string.IsNullOrWhiteSpace(stringKey))
        {
            return null;
        }

        try
        {
            await using var db = new LibertyCoreDbContext(_dbOptions);
            return await db.LocalizationStrings
                .AsNoTracking()
                .Where(x => x.StringKey == stringKey)
                .Select(x => x.EnText)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _warnLogger?.Invoke($"PostgresGameDataRepository localization lookup failed for '{stringKey}': {ex.Message}");
            return null;
        }
    }

    private static Dictionary<uint, SkillSetComboMetadata> ParseSkillSetCombos(IEnumerable<SkillTemplateEntity> skills)
    {
        var combos = new Dictionary<uint, SkillSetComboMetadata>();
        foreach (SkillTemplateEntity skill in skills)
        {
            if (string.IsNullOrWhiteSpace(skill.RawPropertiesJson) ||
                !skill.RawPropertiesJson.Contains("FModelSkillSetXml", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(skill.RawPropertiesJson);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int complexGuid = root.TryGetProperty("ComplexGuid", out JsonElement cg) && cg.TryGetInt32(out int gVal)
                    ? gVal
                    : skill.SkillId;
                uint wireHash = root.TryGetProperty("WireSkillHash", out JsonElement wh) && wh.TryGetUInt32(out uint wVal)
                    ? wVal
                    : unchecked((uint)complexGuid * 2u);
                int defenseGuid = root.TryGetProperty("DefenseComplexGuid", out JsonElement dg) && dg.TryGetInt32(out int dVal)
                    ? dVal
                    : 0;
                bool isBasic = root.TryGetProperty("IsBasicAttack", out JsonElement ba) && ba.ValueKind == JsonValueKind.True;

                List<string> chain = [];
                if (root.TryGetProperty("ComboChain", out JsonElement cc) && cc.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement step in cc.EnumerateArray())
                    {
                        if (step.TryGetProperty("skill_id", out JsonElement sid) && sid.ValueKind == JsonValueKind.String)
                        {
                            string? val = sid.GetString();
                            if (!string.IsNullOrWhiteSpace(val))
                            {
                                chain.Add(val);
                            }
                        }
                    }
                }

                var meta = new SkillSetComboMetadata(
                    complexGuid,
                    wireHash,
                    defenseGuid,
                    skill.WeaponType ?? string.Empty,
                    isBasic,
                    chain);
                if (wireHash != 0)
                {
                    combos[wireHash] = meta;
                }

                if (complexGuid > 0)
                {
                    combos[unchecked((uint)complexGuid)] = meta;
                }
            }
            catch (JsonException)
            {
                // Ignore malformed JSON fragments on individual rows.
            }
        }

        return combos;
    }
}
