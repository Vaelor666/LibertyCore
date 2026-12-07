using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using LibertyCore.Shared.Persistence;

namespace LibertyCore.Shared.World;

/// <summary>
/// High-performance <see cref="IGameDataRepository"/> that loads normalized static catalog files from
/// <c>data/server_data/*.json</c> into <see cref="FrozenDictionary{TKey, TValue}"/> lookups on boot
/// in &lt;150ms (keeping <c>localization.json</c> on disk out of <c>LibertyCore.World</c> RAM).
/// Normalizes any seconds-vs-milliseconds timing fields on load so no skill resolves to 0ms.
/// </summary>
public sealed class JsonWorldCatalogLoader : IGameDataRepository
{
    private const float DefaultPlayerMoveSpeed = 600.0f;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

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

    private readonly string _dataRoot;
    private readonly string _serverDataDir;
    private readonly Action<string>? _infoLogger;
    private readonly Action<string>? _warnLogger;
    private readonly object _loadLock = new();
    private WorldTemplateCatalog? _cachedCatalog;
    private FrozenDictionary<string, string>? _lazyLocalization;

    public WorldTemplateCatalog? CachedCatalog => Volatile.Read(ref _cachedCatalog);

    public string DataRoot => _dataRoot;

    public string ServerDataDir => _serverDataDir;

    public long LastLoadElapsedMs { get; private set; }

    public JsonWorldCatalogLoader(
        string? explicitDataRoot = null,
        Action<string>? infoLogger = null,
        Action<string>? warnLogger = null)
    {
        _dataRoot = ResolveDataRoot(explicitDataRoot);
        _serverDataDir = Path.Combine(_dataRoot, "server_data");
        _infoLogger = infoLogger;
        _warnLogger = warnLogger;
    }

    public Task<WorldTemplateCatalog> LoadWorldCatalogAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (CachedCatalog is { } existing)
        {
            return Task.FromResult(existing);
        }

        lock (_loadLock)
        {
            if (CachedCatalog is { } existingLocked)
            {
                return Task.FromResult(existingLocked);
            }

            WorldTemplateCatalog catalog = LoadFrozenCatalogFromServerData();
            Volatile.Write(ref _cachedCatalog, catalog);
            return Task.FromResult(catalog);
        }
    }

    public async Task<ZoneSafePointEntity> GetDefaultSafePointAsync(int zoneId, CancellationToken cancellationToken)
    {
        WorldTemplateCatalog catalog = CachedCatalog ?? await LoadWorldCatalogAsync(cancellationToken).ConfigureAwait(false);
        ZoneSafePointEntity? match = catalog.SafePoints
            .Where(x => x.ZoneId == zoneId)
            .OrderByDescending(x => x.IsDefaultSpawn)
            .ThenBy(x => x.Id)
            .FirstOrDefault();
        if (match is not null)
        {
            return match;
        }

        return zoneId == OpenWorldDefaultSafePoint.ZoneId
            ? OpenWorldDefaultSafePoint
            : TutorialDefaultSafePoint;
    }

    public async Task<ItemTemplateEntity?> GetItemTemplateAsync(int itemId, CancellationToken cancellationToken)
    {
        WorldTemplateCatalog catalog = CachedCatalog ?? await LoadWorldCatalogAsync(cancellationToken).ConfigureAwait(false);
        return catalog.Items.GetValueOrDefault(itemId);
    }

    public async Task<IReadOnlyList<StarterLoadoutSeed.EquipmentSeed>> GetStarterEquipmentAsync(CancellationToken cancellationToken)
    {
        WorldTemplateCatalog catalog = CachedCatalog ?? await LoadWorldCatalogAsync(cancellationToken).ConfigureAwait(false);
        if (catalog.Items.Count > 0)
        {
            var dedupBySlot = new Dictionary<int, ItemTemplateEntity>();
            foreach (ItemTemplateEntity item in catalog.Items.Values
                .Where(x => x.EquipSlot is not null)
                .OrderBy(x => x.EquipSlot)
                .ThenBy(x => x.ItemId))
            {
                dedupBySlot.TryAdd(item.EquipSlot!.Value, item);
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

        return StarterLoadoutSeed.StarterEquipment;
    }

    public async Task<SkillTemplateEntity?> GetSkillTemplateAsync(int skillId, CancellationToken cancellationToken)
    {
        WorldTemplateCatalog catalog = CachedCatalog ?? await LoadWorldCatalogAsync(cancellationToken).ConfigureAwait(false);
        if (catalog.Skills.TryGetValue(skillId, out SkillTemplateEntity? exact))
        {
            return exact;
        }

        if (skillId > 0 && (skillId & 1) == 0 && catalog.Skills.TryGetValue(skillId / 2, out SkillTemplateEntity? half))
        {
            return half;
        }

        return null;
    }

    public async Task<IReadOnlyDictionary<int, SkillTemplateEntity>> GetSkillTemplatesByIdsAsync(
        IEnumerable<int> skillIds,
        CancellationToken cancellationToken)
    {
        WorldTemplateCatalog catalog = CachedCatalog ?? await LoadWorldCatalogAsync(cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<int, SkillTemplateEntity>();
        foreach (int id in skillIds)
        {
            if (catalog.Skills.TryGetValue(id, out SkillTemplateEntity? skill))
            {
                result[id] = skill;
            }
            else if (id > 0 && (id & 1) == 0 && catalog.Skills.TryGetValue(id / 2, out SkillTemplateEntity? half))
            {
                result[id] = half;
            }
        }

        return result;
    }

    public Task<IReadOnlyList<StarterLoadoutSeed.SkillSeed>> GetStarterSkillsAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(StarterLoadoutSeed.StarterSkills);
    }

    public Task<float> GetDefaultMoveSpeedAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(DefaultPlayerMoveSpeed);
    }

    public async Task<QuestTemplateEntity?> GetQuestTemplateAsync(int questId, CancellationToken cancellationToken)
    {
        WorldTemplateCatalog catalog = CachedCatalog ?? await LoadWorldCatalogAsync(cancellationToken).ConfigureAwait(false);
        return catalog.Quests.GetValueOrDefault(questId);
    }

    public async Task<NpcTemplateEntity?> GetNpcTemplateAsync(int npcId, CancellationToken cancellationToken)
    {
        WorldTemplateCatalog catalog = CachedCatalog ?? await LoadWorldCatalogAsync(cancellationToken).ConfigureAwait(false);
        return catalog.Npcs.GetValueOrDefault(npcId);
    }

    public async Task<IReadOnlyList<StaticNpcSpawnEntity>> GetStaticNpcSpawnsByZoneAsync(int zoneId, CancellationToken cancellationToken)
    {
        WorldTemplateCatalog catalog = CachedCatalog ?? await LoadWorldCatalogAsync(cancellationToken).ConfigureAwait(false);
        return catalog.StaticNpcSpawns
            .Where(x => x.ZoneId == zoneId)
            .OrderBy(x => x.Id)
            .ToArray();
    }

    public Task<string?> GetLocalizationAsync(string stringKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(stringKey))
        {
            return Task.FromResult<string?>(null);
        }

        // localization.json is kept on disk for GmTool only; lazy-load only if explicitly queried.
        FrozenDictionary<string, string>? loc = Volatile.Read(ref _lazyLocalization);
        if (loc is null)
        {
            string locPath = Path.Combine(_serverDataDir, "localization.json");
            if (File.Exists(locPath))
            {
                try
                {
                    using FileStream fs = File.OpenRead(locPath);
                    Dictionary<string, string>? parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(fs, ReadOptions);
                    loc = (parsed ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
                        .ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
                }
                catch
                {
                    loc = FrozenDictionary<string, string>.Empty;
                }
            }
            else
            {
                loc = FrozenDictionary<string, string>.Empty;
            }

            Volatile.Write(ref _lazyLocalization, loc);
        }

        return Task.FromResult(loc.GetValueOrDefault(stringKey));
    }

    private WorldTemplateCatalog LoadFrozenCatalogFromServerData()
    {
        var sw = Stopwatch.StartNew();

        string skillsPath = Path.Combine(_serverDataDir, "skills.json");
        if (!File.Exists(skillsPath))
        {
            _warnLogger?.Invoke($"JsonWorldCatalogLoader: '{skillsPath}' not found; falling back to JsonGameDataRepository.");
            var fallback = new JsonGameDataRepository(_dataRoot, _infoLogger, _warnLogger);
            WorldTemplateCatalog fallbackCatalog = fallback.LoadWorldCatalogAsync(CancellationToken.None).GetAwaiter().GetResult();
            sw.Stop();
            LastLoadElapsedMs = sw.ElapsedMilliseconds;
            return fallbackCatalog;
        }

        // Parse independent normalized JSON catalog files in parallel for <150ms boot.
        Task<FrozenDictionary<int, SkillTemplateEntity>> skillsTask = Task.Run(() => LoadSkills(skillsPath));
        Task<FrozenDictionary<int, SkillEffectEntity>> effectsTask = Task.Run(() => LoadSkillEffects(Path.Combine(_serverDataDir, "skill_effects.json")));
        Task<IReadOnlyList<SkillSetEntity>> skillSetsTask = Task.Run(() => LoadSkillSets(Path.Combine(_serverDataDir, "skill_sets.json")));
        Task<FrozenDictionary<uint, SkillSetComboMetadata>> combosTask = Task.Run(() => LoadSkillSetCombos(Path.Combine(_serverDataDir, "skillset_combos.json")));
        Task<FrozenDictionary<int, NpcTemplateEntity>> npcsTask = Task.Run(() => LoadNpcs(Path.Combine(_serverDataDir, "npcs.json")));
        Task<FrozenDictionary<int, ItemTemplateEntity>> itemsTask = Task.Run(() => LoadItems(Path.Combine(_serverDataDir, "items.json")));
        Task<FrozenDictionary<int, QuestTemplateEntity>> questsTask = Task.Run(() => LoadQuests(Path.Combine(_serverDataDir, "quests.json")));
        Task<(List<ZoneSafePointEntity> SafePoints, List<StaticNpcSpawnEntity> StaticSpawns, FrozenDictionary<ulong, NpcSpawnDefinition> SpawnsByEntity)> spawnsTask =
            Task.Run(() => LoadSpawns(Path.Combine(_serverDataDir, "spawns.json"), Path.Combine(_serverDataDir, "spawns_20212.json")));
        Task<(FrozenDictionary<string, TutorialStepDefinition> Steps, FrozenDictionary<string, IReadOnlyList<string>> Blueprints)> tutorialTask =
            Task.Run(() => LoadTutorials(Path.Combine(_serverDataDir, "tutorial_steps.json")));

        Task.WaitAll(skillsTask, effectsTask, skillSetsTask, combosTask, npcsTask, itemsTask, questsTask, spawnsTask, tutorialTask);

        FrozenDictionary<int, SkillTemplateEntity> skills = skillsTask.Result;
        FrozenDictionary<int, SkillEffectEntity> effects = effectsTask.Result;
        IReadOnlyList<SkillSetEntity> skillSets = skillSetsTask.Result;
        FrozenDictionary<uint, SkillSetComboMetadata> combos = combosTask.Result;
        FrozenDictionary<int, NpcTemplateEntity> npcs = npcsTask.Result;
        FrozenDictionary<int, ItemTemplateEntity> items = itemsTask.Result;
        FrozenDictionary<int, QuestTemplateEntity> quests = questsTask.Result;
        (List<ZoneSafePointEntity> safePoints, List<StaticNpcSpawnEntity> staticSpawns, FrozenDictionary<ulong, NpcSpawnDefinition> spawnsByEntity) = spawnsTask.Result;
        (FrozenDictionary<string, TutorialStepDefinition> tutorialSteps, FrozenDictionary<string, IReadOnlyList<string>> tutorialBps) = tutorialTask.Result;

        if (safePoints.Count == 0)
        {
            safePoints.Add(TutorialDefaultSafePoint);
            safePoints.Add(OpenWorldDefaultSafePoint);
        }

        sw.Stop();
        LastLoadElapsedMs = sw.ElapsedMilliseconds;

        _infoLogger?.Invoke(
            $"JsonWorldCatalogLoader loaded FrozenDictionary catalog from '{_serverDataDir}' in {LastLoadElapsedMs}ms: " +
            $"Skills={skills.Count}, SkillEffects={effects.Count}, SkillSets={skillSets.Count}, SkillSetCombos={combos.Count}, " +
            $"Items={items.Count}, Npcs={npcs.Count}, Quests={quests.Count}, StaticSpawns={staticSpawns.Count}, " +
            $"Spawns20212={spawnsByEntity.Count}, SafePoints={safePoints.Count}, TutorialSteps={tutorialSteps.Count} (localization.json kept on disk).");

        return new WorldTemplateCatalog(
            Skills: skills,
            Items: items,
            Npcs: npcs,
            StaticNpcSpawns: staticSpawns,
            Quests: quests,
            SafePoints: safePoints,
            LocalizationStringCount: 0,
            LoadedFromPostgres: false,
            SkillSetCombos: combos,
            SkillEffects: effects,
            SkillSets: skillSets,
            TutorialSteps: tutorialSteps,
            TutorialConditionBlueprints: tutorialBps,
            NpcSpawnsByEntity: spawnsByEntity);
    }

    private FrozenDictionary<int, SkillTemplateEntity> LoadSkills(string path)
    {
        if (!File.Exists(path))
        {
            return FrozenDictionary<int, SkillTemplateEntity>.Empty;
        }

        using FileStream fs = File.OpenRead(path);
        List<ServerSkillDto>? rows = JsonSerializer.Deserialize<List<ServerSkillDto>>(fs, ReadOptions);
        if (rows is null || rows.Count == 0)
        {
            return FrozenDictionary<int, SkillTemplateEntity>.Empty;
        }

        var dict = new Dictionary<int, SkillTemplateEntity>(rows.Count);
        foreach (ServerSkillDto row in rows)
        {
            if (row.SkillId <= 0)
            {
                continue;
            }

            (int castMs, int hitFrameMs, int animMs, int timerAMs, int hitTimeMs) =
                SkillTimingNormalizer.NormalizeSkillTimings(
                    row.SkillDelaySec,
                    row.HitDelaySec,
                    row.CastTimeMs,
                    row.HitFrameMs,
                    row.AnimationDurationMs,
                    row.TimerAMs,
                    row.HitTimeMs);

            int cooldownMs = row.CooldownMs > 0
                ? SkillTimingNormalizer.NormalizeToMilliseconds(row.CooldownMs, row.CooldownMs)
                : 0;
            int gcdMs = row.GlobalCooldownMs > 0
                ? SkillTimingNormalizer.NormalizeToMilliseconds(row.GlobalCooldownMs, 400)
                : 400;

            string timingJson = BuildNormalizedTimingJson(row.SkillDelaySec, row.HitDelaySec, castMs, hitFrameMs, animMs, timerAMs, hitTimeMs, gcdMs);
            dict[row.SkillId] = new SkillTemplateEntity
            {
                SkillId = row.SkillId,
                NameKey = row.NameKey,
                DisplayName = row.DisplayName,
                WeaponType = row.WeaponType,
                SkillGroupId = row.SkillGroupId,
                DefaultVariantId = row.DefaultVariantId,
                ManaCost = row.ManaCost,
                CooldownMs = cooldownMs,
                RangeCm = row.RangeCm,
                RawPropertiesJson = timingJson
            };
        }

        return dict.ToFrozenDictionary();
    }

    private FrozenDictionary<int, SkillEffectEntity> LoadSkillEffects(string path)
    {
        if (!File.Exists(path))
        {
            return FrozenDictionary<int, SkillEffectEntity>.Empty;
        }

        using FileStream fs = File.OpenRead(path);
        List<ServerSkillEffectDto>? rows = JsonSerializer.Deserialize<List<ServerSkillEffectDto>>(fs, ReadOptions);
        if (rows is null || rows.Count == 0)
        {
            return FrozenDictionary<int, SkillEffectEntity>.Empty;
        }

        var dict = new Dictionary<int, SkillEffectEntity>(rows.Count);
        foreach (ServerSkillEffectDto row in rows)
        {
            if (row.SkillId <= 0)
            {
                continue;
            }

            (int castMs, int hitFrameMs, int animMs, int timerAMs, int hitTimeMs) =
                SkillTimingNormalizer.NormalizeSkillTimings(
                    row.SkillDelaySec,
                    row.HitDelaySec,
                    row.CastTimeMs,
                    row.HitFrameMs,
                    row.AnimationDurationMs,
                    row.TimerAMs,
                    row.HitTimeMs);

            int cooldownMs = row.CooldownMs > 0
                ? SkillTimingNormalizer.NormalizeToMilliseconds(row.CooldownMs, row.CooldownMs)
                : 0;
            int gcdMs = row.GlobalCooldownMs > 0
                ? SkillTimingNormalizer.NormalizeToMilliseconds(row.GlobalCooldownMs, 400)
                : 400;

            string timingJson = BuildNormalizedTimingJson(row.SkillDelaySec, row.HitDelaySec, castMs, hitFrameMs, animMs, timerAMs, hitTimeMs, gcdMs);
            dict[row.SkillId] = new SkillEffectEntity
            {
                SkillId = row.SkillId,
                EffectType = string.IsNullOrWhiteSpace(row.EffectType) ? "damage" : row.EffectType,
                TargetType = string.IsNullOrWhiteSpace(row.TargetType) ? "single_enemy" : row.TargetType,
                MpCost = row.MpCost,
                StaminaCost = row.StaminaCost,
                MinRangeCm = row.MinRangeCm,
                MaxRangeCm = row.MaxRangeCm,
                CooldownMs = cooldownMs,
                CastTimeMs = castMs,
                GlobalCooldownMs = gcdMs,
                DamageMultiplier = row.DamageMultiplier > 0f ? row.DamageMultiplier : 1.0f,
                DashDistanceCm = row.DashDistanceCm,
                StopOffsetCm = row.StopOffsetCm > 0 ? row.StopOffsetCm : 180,
                RawPropertiesJson = timingJson
            };
        }

        return dict.ToFrozenDictionary();
    }

    private static string BuildNormalizedTimingJson(
        float skillDelaySec,
        float hitDelaySec,
        int castTimeMs,
        int hitFrameMs,
        int animationDurationMs,
        int timerAMs,
        int hitTimeMs,
        int globalCooldownMs)
    {
        if (skillDelaySec <= 0f && hitDelaySec <= 0f && castTimeMs <= 0 && hitFrameMs <= 0 && timerAMs <= 0 && hitTimeMs <= 0)
        {
            return "{}";
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"skill_delay\":{skillDelaySec:0.####},\"hit_delay\":{hitDelaySec:0.####},\"cast_time_ms\":{castTimeMs},\"hit_frame_ms\":{hitFrameMs},\"animation_duration_ms\":{animationDurationMs},\"timer_a_ms\":{timerAMs},\"hit_time_ms\":{hitTimeMs},\"global_cooldown_ms\":{globalCooldownMs}}}");
    }

    private IReadOnlyList<SkillSetEntity> LoadSkillSets(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using FileStream fs = File.OpenRead(path);
        List<ServerSkillSetDto>? rows = JsonSerializer.Deserialize<List<ServerSkillSetDto>>(fs, ReadOptions);
        if (rows is null || rows.Count == 0)
        {
            return [];
        }

        var result = new SkillSetEntity[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            ServerSkillSetDto r = rows[i];
            result[i] = new SkillSetEntity
            {
                Id = r.Id,
                SkillSetGuid = r.SkillSetGuid,
                SkillSetId = r.SkillSetId,
                WeaponCategory = r.WeaponCategory,
                DefenseComplexGuid = r.DefenseComplexGuid,
                ComplexGuid = r.ComplexGuid,
                WireSkillHash = r.WireSkillHash,
                SkillIdKey = r.SkillIdKey,
                IsBasicAttack = r.IsBasicAttack,
                ComboStep = r.ComboStep,
                NextSkillId = r.NextSkillId,
                SlotAffinity = r.SlotAffinity,
                UnlockLevel = r.UnlockLevel
            };
        }

        return result;
    }

    private FrozenDictionary<uint, SkillSetComboMetadata> LoadSkillSetCombos(string path)
    {
        if (!File.Exists(path))
        {
            return FrozenDictionary<uint, SkillSetComboMetadata>.Empty;
        }

        using FileStream fs = File.OpenRead(path);
        List<ServerSkillSetComboDto>? rows = JsonSerializer.Deserialize<List<ServerSkillSetComboDto>>(fs, ReadOptions);
        if (rows is null || rows.Count == 0)
        {
            return FrozenDictionary<uint, SkillSetComboMetadata>.Empty;
        }

        var dict = new Dictionary<uint, SkillSetComboMetadata>(rows.Count);
        foreach (ServerSkillSetComboDto r in rows)
        {
            dict[r.WireSkillHash] = new SkillSetComboMetadata(
                r.ComplexGuid,
                r.WireSkillHash,
                r.DefenseComplexGuid,
                r.WeaponType,
                r.IsBasicAttack,
                r.ComboSkillIds);
        }

        return dict.ToFrozenDictionary();
    }

    private FrozenDictionary<int, NpcTemplateEntity> LoadNpcs(string path)
    {
        if (!File.Exists(path))
        {
            return FrozenDictionary<int, NpcTemplateEntity>.Empty;
        }

        using FileStream fs = File.OpenRead(path);
        List<ServerNpcDto>? rows = JsonSerializer.Deserialize<List<ServerNpcDto>>(fs, ReadOptions);
        if (rows is null || rows.Count == 0)
        {
            return FrozenDictionary<int, NpcTemplateEntity>.Empty;
        }

        var dict = new Dictionary<int, NpcTemplateEntity>(rows.Count);
        foreach (ServerNpcDto r in rows)
        {
            if (r.NpcId <= 0)
            {
                continue;
            }

            dict[r.NpcId] = new NpcTemplateEntity
            {
                NpcId = r.NpcId,
                NameKey = r.NameKey,
                DisplayName = r.DisplayName,
                Level = r.Level,
                MaxHp = r.MaxHp,
                MoveSpeed = r.MoveSpeed,
                IsHostile = r.IsHostile
            };
        }

        return dict.ToFrozenDictionary();
    }

    private FrozenDictionary<int, ItemTemplateEntity> LoadItems(string path)
    {
        if (!File.Exists(path))
        {
            return FrozenDictionary<int, ItemTemplateEntity>.Empty;
        }

        using FileStream fs = File.OpenRead(path);
        List<ServerItemDto>? rows = JsonSerializer.Deserialize<List<ServerItemDto>>(fs, ReadOptions);
        if (rows is null || rows.Count == 0)
        {
            return FrozenDictionary<int, ItemTemplateEntity>.Empty;
        }

        var dict = new Dictionary<int, ItemTemplateEntity>(rows.Count);
        foreach (ServerItemDto r in rows)
        {
            if (r.ItemId <= 0)
            {
                continue;
            }

            dict[r.ItemId] = new ItemTemplateEntity
            {
                ItemId = r.ItemId,
                NameKey = r.NameKey,
                DisplayName = r.DisplayName,
                Category = r.Category,
                EquipSlot = r.EquipSlot,
                ItemSlotIndex = r.ItemSlotIndex,
                WeaponType = r.WeaponType,
                Grade = r.Grade
            };
        }

        return dict.ToFrozenDictionary();
    }

    private FrozenDictionary<int, QuestTemplateEntity> LoadQuests(string path)
    {
        if (!File.Exists(path))
        {
            return FrozenDictionary<int, QuestTemplateEntity>.Empty;
        }

        using FileStream fs = File.OpenRead(path);
        List<ServerQuestDto>? rows = JsonSerializer.Deserialize<List<ServerQuestDto>>(fs, ReadOptions);
        if (rows is null || rows.Count == 0)
        {
            return FrozenDictionary<int, QuestTemplateEntity>.Empty;
        }

        var dict = new Dictionary<int, QuestTemplateEntity>(rows.Count);
        foreach (ServerQuestDto r in rows)
        {
            if (r.QuestId <= 0)
            {
                continue;
            }

            dict[r.QuestId] = new QuestTemplateEntity
            {
                QuestId = r.QuestId,
                NameKey = r.NameKey,
                DisplayName = r.DisplayName,
                Chapter = r.Chapter,
                ObjectivesJson = r.ObjectivesJson,
                RewardsJson = r.RewardsJson
            };
        }

        return dict.ToFrozenDictionary();
    }

    private (List<ZoneSafePointEntity>, List<StaticNpcSpawnEntity>, FrozenDictionary<ulong, NpcSpawnDefinition>) LoadSpawns(
        string spawnsPath,
        string spawns20212Path)
    {
        var safePoints = new List<ZoneSafePointEntity>();
        var staticSpawns = new List<StaticNpcSpawnEntity>();
        var byEntity = new Dictionary<ulong, NpcSpawnDefinition>();

        if (File.Exists(spawnsPath))
        {
            using FileStream fs = File.OpenRead(spawnsPath);
            ServerSpawnsCatalogDto? dto = JsonSerializer.Deserialize<ServerSpawnsCatalogDto>(fs, ReadOptions);
            if (dto is not null)
            {
                if (dto.SafePoints is not null) safePoints.AddRange(dto.SafePoints);
                if (dto.StaticNpcSpawns is not null) staticSpawns.AddRange(dto.StaticNpcSpawns);
            }
        }

        if (File.Exists(spawns20212Path))
        {
            using FileStream fs = File.OpenRead(spawns20212Path);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (doc.RootElement.TryGetProperty("spawns", out JsonElement spawnsArr) && spawnsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement el in spawnsArr.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    long entityIdSigned = el.TryGetProperty("entityId", out JsonElement eidEl) && eidEl.TryGetInt64(out long eid) ? eid : 0;
                    int templateId = el.TryGetProperty("npcTemplateId", out JsonElement tidEl) && tidEl.TryGetInt32(out int tid) ? tid : 0;
                    int zoneId = el.TryGetProperty("zoneId", out JsonElement zidEl) && zidEl.TryGetInt32(out int zid) ? zid : 0;
                    if (entityIdSigned <= 0 || templateId <= 0 || zoneId <= 0) continue;

                    float x = el.TryGetProperty("x", out JsonElement xEl) && xEl.TryGetSingle(out float xv) ? xv : 0f;
                    float y = el.TryGetProperty("y", out JsonElement yEl) && yEl.TryGetSingle(out float yv) ? yv : 0f;
                    float z = el.TryGetProperty("z", out JsonElement zEl) && zEl.TryGetSingle(out float zv) ? zv : 0f;
                    uint yaw = el.TryGetProperty("yaw", out JsonElement yawEl) && yawEl.TryGetInt32(out int yw) ? unchecked((uint)Math.Max(0, yw)) : 0u;
                    int maxHp = el.TryGetProperty("maxHp", out JsonElement hpEl) && hpEl.TryGetInt32(out int hp) ? Math.Max(1, hp) : 2600;
                    int level = el.TryGetProperty("level", out JsonElement lvlEl) && lvlEl.TryGetInt32(out int lv) ? Math.Max(1, lv) : 1;
                    bool isHostile = el.TryGetProperty("isHostile", out JsonElement hEl) && hEl.ValueKind == JsonValueKind.True;
                    float walkSpeed = el.TryGetProperty("walkSpeed", out JsonElement wsEl) && wsEl.TryGetSingle(out float ws) ? Math.Clamp(ws, 100f, 450f) : 220f;
                    float runSpeed = el.TryGetProperty("runSpeed", out JsonElement rsEl) && rsEl.TryGetSingle(out float rs) ? Math.Clamp(rs, 150f, 750f) : 400f;

                    List<NpcPatrolWaypoint> waypoints = [];
                    if (el.TryGetProperty("patrolWaypoints", out JsonElement wpArr) && wpArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement wp in wpArr.EnumerateArray())
                        {
                            if (wp.ValueKind == JsonValueKind.Object)
                            {
                                float wx = wp.TryGetProperty("x", out JsonElement wxEl) && wxEl.TryGetSingle(out float wxv) ? wxv : x;
                                float wy = wp.TryGetProperty("y", out JsonElement wyEl) && wyEl.TryGetSingle(out float wyv) ? wyv : y;
                                float wz = wp.TryGetProperty("z", out JsonElement wzEl) && wzEl.TryGetSingle(out float wzv) ? wzv : z;
                                waypoints.Add(new NpcPatrolWaypoint(wx, wy, wz));
                            }
                        }
                    }

                    ulong entityId = (ulong)entityIdSigned;
                    byEntity[entityId] = new NpcSpawnDefinition(entityId, templateId, zoneId, x, y, z, yaw, maxHp, level, isHostile, walkSpeed, runSpeed, waypoints);
                }
            }
        }

        return (safePoints, staticSpawns, byEntity.ToFrozenDictionary());
    }

    private (FrozenDictionary<string, TutorialStepDefinition>, FrozenDictionary<string, IReadOnlyList<string>>) LoadTutorials(string path)
    {
        if (!File.Exists(path))
        {
            return (FrozenDictionary<string, TutorialStepDefinition>.Empty, FrozenDictionary<string, IReadOnlyList<string>>.Empty);
        }

        using FileStream fs = File.OpenRead(path);
        ServerTutorialCatalogDto? dto = JsonSerializer.Deserialize<ServerTutorialCatalogDto>(fs, ReadOptions);
        if (dto is null)
        {
            return (FrozenDictionary<string, TutorialStepDefinition>.Empty, FrozenDictionary<string, IReadOnlyList<string>>.Empty);
        }

        var steps = new Dictionary<string, TutorialStepDefinition>(StringComparer.OrdinalIgnoreCase);
        if (dto.TutorialSteps is not null)
        {
            foreach (TutorialStepDefinition step in dto.TutorialSteps)
            {
                if (!string.IsNullOrWhiteSpace(step.RowName))
                {
                    steps[step.RowName] = step;
                }
            }
        }

        FrozenDictionary<string, IReadOnlyList<string>> bps = dto.TutorialConditionBlueprints is not null
            ? dto.TutorialConditionBlueprints.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)
            : FrozenDictionary<string, IReadOnlyList<string>>.Empty;

        return (steps.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), bps);
    }

    private static string ResolveDataRoot(string? explicitDataRoot)
    {
        if (!string.IsNullOrWhiteSpace(explicitDataRoot) && Directory.Exists(explicitDataRoot))
        {
            return Path.GetFullPath(explicitDataRoot);
        }

        string[] startDirs = [Directory.GetCurrentDirectory(), AppContext.BaseDirectory];
        foreach (string start in startDirs)
        {
            DirectoryInfo? dir = new(start);
            for (int depth = 0; depth < 8 && dir is not null; depth++)
            {
                string candidate = Path.Combine(dir.FullName, "data");
                if (Directory.Exists(candidate) &&
                    (Directory.Exists(Path.Combine(candidate, "server_data")) ||
                     Directory.Exists(Path.Combine(candidate, "client_dump"))))
                {
                    return Path.GetFullPath(candidate);
                }

                dir = dir.Parent;
            }
        }

        return Path.GetFullPath("data");
    }
}
