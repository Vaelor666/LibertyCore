using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Direct JSON/XML game-data repository reading from the canonical <c>data/</c> directory
/// (<c>data/raw/*.json</c> + <c>data/client_dump/Exports/**</c>) so all core World/Gateway packets
/// and <see cref="LibertyCore.World.Networking.SkillExecutionEngine"/> timing run directly off
/// the cleaned <c>.usmap</c>-extracted JSON and <c>ClientXml/SkillSet</c> files without SQL template tables.
/// </summary>
public sealed class JsonGameDataRepository : IGameDataRepository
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

    private readonly string _dataRoot;
    private readonly Action<string>? _infoLogger;
    private readonly Action<string>? _warnLogger;
    private readonly object _loadLock = new();
    private WorldTemplateCatalog? _cachedCatalog;
    private Dictionary<string, string>? _localization;

    public WorldTemplateCatalog? CachedCatalog => Volatile.Read(ref _cachedCatalog);

    public string DataRoot => _dataRoot;

    public JsonGameDataRepository(
        string? explicitDataRoot = null,
        Action<string>? infoLogger = null,
        Action<string>? warnLogger = null)
    {
        _dataRoot = ResolveDataRoot(explicitDataRoot);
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

            WorldTemplateCatalog catalog = LoadCatalogFromDisk();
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
        StaticNpcSpawnEntity[] matches = catalog.StaticNpcSpawns
            .Where(x => x.ZoneId == zoneId)
            .OrderBy(x => x.Id)
            .ToArray();
        return matches;
    }

    public async Task<string?> GetLocalizationAsync(string stringKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(stringKey))
        {
            return null;
        }

        if (CachedCatalog is null)
        {
            await LoadWorldCatalogAsync(cancellationToken).ConfigureAwait(false);
        }

        return _localization?.GetValueOrDefault(stringKey);
    }

    private WorldTemplateCatalog LoadCatalogFromDisk()
    {
        string rawDir = Path.Combine(_dataRoot, "raw");
        string exportsDir = Path.Combine(_dataRoot, "client_dump", "Exports");

        var items = new Dictionary<int, ItemTemplateEntity>();
        var skills = new Dictionary<int, SkillTemplateEntity>();
        var skillEffects = new Dictionary<int, SkillEffectEntity>();
        var npcs = new Dictionary<int, NpcTemplateEntity>();
        var quests = new Dictionary<int, QuestTemplateEntity>();
        var safePoints = new List<ZoneSafePointEntity>();
        var staticSpawns = new List<StaticNpcSpawnEntity>();
        var skillSets = new List<SkillSetEntity>();
        var skillSetCombos = new Dictionary<uint, SkillSetComboMetadata>();
        var localization = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        LoadRawItems(Path.Combine(rawDir, "DT_Items.json"), items);
        LoadRawSafePoints(Path.Combine(rawDir, "DT_SafePoints.json"), safePoints);

        var npcSpawnsByEntity = new Dictionary<ulong, NpcSpawnDefinition>();
        string serverSpawnsPath = Path.Combine(_dataRoot, "server_data", "spawns_20212.json");
        LoadServerDataSpawns(serverSpawnsPath, npcSpawnsByEntity, staticSpawns);
        if (staticSpawns.Count == 0)
        {
            LoadRawNpcSpawns(Path.Combine(rawDir, "DT_NpcSpawns.json"), staticSpawns);
        }

        LoadRawQuests(Path.Combine(rawDir, "DT_Quests.json"), quests);
        LoadRawSkills(Path.Combine(rawDir, "DT_Skills.json"), skills);

        string tableDir = Path.Combine(exportsDir, "TL", "Content", "Game", "Client", "Table");
        Dictionary<string, (int CooldownMs, int MpCost, int GlobalCooldownMs)> optionalPcData =
            LoadSkillOptionalDataForPc(Path.Combine(tableDir, "TLSkillOptionalDataForPc.json"));
        LoadUsmapSkills(Path.Combine(tableDir, "TLSkill.json"), optionalPcData, skills, skillEffects);

        string skillSetDir = Path.Combine(exportsDir, "TL", "Content", "Game", "ClientXml", "SkillSet");
        LoadSkillSetXmls(skillSetDir, skillSets, skillSetCombos);

        string worldNpcGuidPath = Path.Combine(exportsDir, "TL", "Content", "Game", "Client", "GuidTable", "WorldNpcGuid.json");
        LoadNpcGuidTable(worldNpcGuidPath, npcs);

        string enLocPath = Path.Combine(exportsDir, "TL", "Content", "Localization", "Game", "en", "Game.json");
        LoadEnglishLocalization(enLocPath, localization);
        _localization = localization;

        string tutorialConditionDir = Path.Combine(exportsDir, "TL", "Content", "TutorialCondition");
        Dictionary<string, IReadOnlyList<string>> tutorialConditionBlueprints = LoadTutorialConditionBlueprints(tutorialConditionDir);
        Dictionary<string, TutorialStepDefinition> tutorialSteps = LoadTutorialSteps(
            Path.Combine(tableDir, "TLTutorial.json"),
            tutorialConditionBlueprints);

        if (safePoints.Count == 0)
        {
            safePoints.Add(TutorialDefaultSafePoint);
            safePoints.Add(OpenWorldDefaultSafePoint);
        }

        _infoLogger?.Invoke(
            $"JsonGameDataRepository loaded from '{_dataRoot}': Skills={skills.Count}, SkillEffects={skillEffects.Count}, SkillSets={skillSets.Count}, SkillSetCombos={skillSetCombos.Count}, Items={items.Count}, Npcs={npcs.Count}, StaticSpawns={staticSpawns.Count}, SafePoints={safePoints.Count}, Quests={quests.Count}, TutorialSteps={tutorialSteps.Count}, TutorialConditionBPs={tutorialConditionBlueprints.Count}, Localization={localization.Count}.");

        return new WorldTemplateCatalog(
            skills,
            items,
            npcs,
            staticSpawns,
            quests,
            safePoints,
            localization.Count,
            LoadedFromPostgres: true,
            SkillSetCombos: skillSetCombos,
            SkillEffects: skillEffects,
            SkillSets: skillSets,
            TutorialSteps: tutorialSteps,
            TutorialConditionBlueprints: tutorialConditionBlueprints,
            NpcSpawnsByEntity: npcSpawnsByEntity.ToFrozenDictionary());
    }

    private void LoadRawItems(string path, Dictionary<int, ItemTemplateEntity> dest)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (JsonElement itemEl in doc.RootElement.EnumerateArray())
            {
                if (!itemEl.TryGetProperty("Properties", out JsonElement props))
                {
                    continue;
                }

                int itemId = GetInt(props, 0, "ItemId", "TemplateId", "Id");
                if (itemId <= 0)
                {
                    continue;
                }

                dest[itemId] = new ItemTemplateEntity
                {
                    ItemId = itemId,
                    NameKey = GetString(itemEl, $"Item_{itemId}", "Name"),
                    DisplayName = GetString(props, $"Item_{itemId}", "DisplayName", "Name"),
                    Category = GetString(props, "Misc", "Category"),
                    EquipSlot = GetNullableInt(props, "EquipSlot"),
                    ItemSlotIndex = GetNullableInt(props, "ItemSlotIndex"),
                    WeaponType = ResolveStarterWeaponType(itemId, GetString(props, string.Empty, "WeaponType", "SubCategory")),
                    Grade = GetInt(props, 0, "Rarity", "Grade"),
                    RawPropertiesJson = props.GetRawText()
                };
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }
    }

    private void LoadRawSafePoints(string path, List<ZoneSafePointEntity> dest)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                JsonElement row = prop.Value;
                if (row.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int id = GetInt(row, 0, "SafePointId", "Id");
                int zoneId = GetInt(row, 0, "ZoneId");
                if (id <= 0 || zoneId <= 0)
                {
                    continue;
                }

                float x = 0f, y = 0f, z = 0f;
                if (row.TryGetProperty("Coordinates", out JsonElement coords) && coords.ValueKind == JsonValueKind.Object)
                {
                    x = GetFloat(coords, 0f, "X");
                    y = GetFloat(coords, 0f, "Y");
                    z = GetFloat(coords, 0f, "Z");
                }

                dest.Add(new ZoneSafePointEntity
                {
                    Id = id,
                    ZoneId = zoneId,
                    Name = GetString(row, prop.Name, "DisplayName", "Name"),
                    PosX = x,
                    PosY = y,
                    PosZ = z,
                    Yaw = GetInt(row, 0, "Yaw"),
                    IsDefaultSpawn = GetBool(row, false, "IsDefaultRespawn", "IsDefaultSpawn")
                });
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }
    }

    private void LoadServerDataSpawns(
        string path,
        Dictionary<ulong, NpcSpawnDefinition> spawnsByEntity,
        List<StaticNpcSpawnEntity> staticSpawns)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using FileStream fs = File.OpenRead(path);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (!doc.RootElement.TryGetProperty("spawns", out JsonElement spawnsArr) ||
                spawnsArr.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (JsonElement el in spawnsArr.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                long entityIdSigned = GetLong(el, 0, "entityId", "EntityId");
                int templateId = GetInt(el, 0, "npcTemplateId", "NpcTemplateId");
                int zoneId = GetInt(el, 0, "zoneId", "ZoneId");
                if (entityIdSigned <= 0 || templateId <= 0 || zoneId <= 0)
                {
                    continue;
                }

                ulong entityId = (ulong)entityIdSigned;
                float x = GetFloat(el, 0f, "x", "X");
                float y = GetFloat(el, 0f, "y", "Y");
                float z = GetFloat(el, 0f, "z", "Z");
                uint yaw = unchecked((uint)Math.Max(0, GetInt(el, 0, "yaw", "Yaw")));
                int maxHp = Math.Max(1, GetInt(el, 2600, "maxHp", "MaxHp"));
                int level = Math.Max(1, GetInt(el, 1, "level", "Level"));
                bool isHostile = GetBool(el, false, "isHostile", "IsHostile");
                float walkSpeed = Math.Clamp(GetFloat(el, 220f, "walkSpeed", "WalkSpeed"), 100f, 450f);
                float runSpeed = Math.Clamp(GetFloat(el, 400f, "runSpeed", "RunSpeed"), 150f, 750f);

                List<NpcPatrolWaypoint> waypoints = [];
                if (el.TryGetProperty("patrolWaypoints", out JsonElement wpArr) && wpArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement wp in wpArr.EnumerateArray())
                    {
                        if (wp.ValueKind == JsonValueKind.Object)
                        {
                            waypoints.Add(new NpcPatrolWaypoint(
                                GetFloat(wp, x, "x", "X"),
                                GetFloat(wp, y, "y", "Y"),
                                GetFloat(wp, z, "z", "Z")));
                        }
                    }
                }

                var def = new NpcSpawnDefinition(
                    entityId,
                    templateId,
                    zoneId,
                    x,
                    y,
                    z,
                    yaw,
                    maxHp,
                    level,
                    isHostile,
                    walkSpeed,
                    runSpeed,
                    waypoints);
                spawnsByEntity[entityId] = def;
                staticSpawns.Add(new StaticNpcSpawnEntity
                {
                    Id = entityIdSigned,
                    ZoneId = zoneId,
                    NpcId = templateId,
                    PosX = x,
                    PosY = y,
                    PosZ = z,
                    Yaw = (int)yaw
                });
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }
    }

    private void LoadRawNpcSpawns(string path, List<StaticNpcSpawnEntity> dest)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (JsonElement row in doc.RootElement.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                long id = GetLong(row, 0, "NpcSpawnId", "Id");
                int npcId = GetInt(row, 0, "NpcTemplateId", "NpcId");
                int zoneId = GetInt(row, 0, "ZoneId");
                if (id <= 0 || npcId <= 0 || zoneId <= 0)
                {
                    continue;
                }

                float x = 0f, y = 0f, z = 0f;
                if (row.TryGetProperty("Location", out JsonElement loc) && loc.ValueKind == JsonValueKind.Object)
                {
                    x = GetFloat(loc, 0f, "X");
                    y = GetFloat(loc, 0f, "Y");
                    z = GetFloat(loc, 0f, "Z");
                }

                dest.Add(new StaticNpcSpawnEntity
                {
                    Id = id,
                    ZoneId = zoneId,
                    NpcId = npcId,
                    PosX = x,
                    PosY = y,
                    PosZ = z,
                    Yaw = GetInt(row, 0, "Yaw")
                });
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }
    }

    private void LoadRawQuests(string path, Dictionary<int, QuestTemplateEntity> dest)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("Rows", out JsonElement rows) || rows.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (JsonProperty prop in rows.EnumerateObject())
            {
                int questId = GetInt(prop.Value, 0, "QuestId", "Id");
                if (questId <= 0)
                {
                    continue;
                }

                dest[questId] = new QuestTemplateEntity
                {
                    QuestId = questId,
                    NameKey = prop.Name,
                    DisplayName = GetString(prop.Value, prop.Name, "Title", "DisplayName"),
                    Chapter = GetString(prop.Value, "Tutorial", "QuestType", "Chapter"),
                    ObjectivesJson = prop.Value.TryGetProperty("Stages", out JsonElement st) ? st.GetRawText() : "[]",
                    RewardsJson = "[]"
                };
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }
    }

    private void LoadRawSkills(string path, Dictionary<int, SkillTemplateEntity> dest)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("Rows", out JsonElement rows) || rows.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (JsonProperty prop in rows.EnumerateObject())
            {
                int skillId = GetInt(prop.Value, 0, "SkillId", "Id");
                if (skillId <= 0)
                {
                    continue;
                }

                dest[skillId] = new SkillTemplateEntity
                {
                    SkillId = skillId,
                    NameKey = prop.Name,
                    DisplayName = GetString(prop.Value, prop.Name, "DisplayName", "Name"),
                    WeaponType = GetString(prop.Value, string.Empty, "WeaponType"),
                    DefaultVariantId = Math.Max(1, GetInt(prop.Value, 1, "DefaultVariantId")),
                    CooldownMs = Math.Max(0, GetInt(prop.Value, 0, "CooldownMs")),
                    ManaCost = Math.Max(0, GetInt(prop.Value, 0, "ManaCost")),
                    RangeCm = Math.Max(0, GetInt(prop.Value, 0, "RangeCm")),
                    RawPropertiesJson = prop.Value.GetRawText()
                };
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }
    }

    private Dictionary<string, (int CooldownMs, int MpCost, int GlobalCooldownMs)> LoadSkillOptionalDataForPc(string path)
    {
        var result = new Dictionary<string, (int CooldownMs, int MpCost, int GlobalCooldownMs)>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            using FileStream fs = File.OpenRead(path);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (!TryGetDataTableRows(doc.RootElement, out JsonElement rows))
            {
                return result;
            }

            foreach (JsonProperty prop in rows.EnumerateObject())
            {
                JsonElement v = prop.Value;
                int cdMs = ParseTrailingConstantInt(GetString(v, string.Empty, "cooldown_time"));
                int mpCost = ParseTrailingConstantInt(GetString(v, string.Empty, "cost_consumption"));
                int gcdMs = 400;
                if (v.TryGetProperty("global_cool_take", out JsonElement gcdArr) &&
                    gcdArr.ValueKind == JsonValueKind.Array &&
                    gcdArr.GetArrayLength() == 0)
                {
                    gcdMs = 400;
                }

                result[prop.Name] = (cdMs, mpCost, gcdMs);
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }

        return result;
    }

    private void LoadUsmapSkills(
        string path,
        Dictionary<string, (int CooldownMs, int MpCost, int GlobalCooldownMs)> optionalPcData,
        Dictionary<int, SkillTemplateEntity> skills,
        Dictionary<int, SkillEffectEntity> skillEffects)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using FileStream fs = File.OpenRead(path);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (!TryGetDataTableRows(doc.RootElement, out JsonElement rows))
            {
                return;
            }

            foreach (JsonProperty prop in rows.EnumerateObject())
            {
                JsonElement v = prop.Value;
                int uid = GetInt(v, 0, "UID", "SkillId");
                if (uid <= 0)
                {
                    continue;
                }

                float skillDelaySec = GetFloat(v, 0f, "skill_delay");
                float hitDelaySec = GetFloat(v, 0f, "hit_delay");
                int castTimeMs = skillDelaySec > 0f && skillDelaySec <= 30f
                    ? (int)MathF.Round(skillDelaySec * 1000f)
                    : 0;
                int hitFrameMs = hitDelaySec > 0f && hitDelaySec <= 30f
                    ? (int)MathF.Round(hitDelaySec * 1000f)
                    : 0;
                int areaRange = (int)MathF.Round(GetFloat(v, 0f, "area_range_base"));
                int validRange = ParseTrailingConstantInt(GetString(v, string.Empty, "valid_range"));
                int maxRangeCm = validRange > 0 ? validRange : (areaRange > 0 ? areaRange : 0);

                string moveType = GetString(v, string.Empty, "Move_Type");
                bool isDash = moveType.Contains("Dash", StringComparison.OrdinalIgnoreCase) ||
                              moveType.Contains("Charge", StringComparison.OrdinalIgnoreCase) ||
                              moveType.Contains("MoveTo", StringComparison.OrdinalIgnoreCase);

                optionalPcData.TryGetValue(prop.Name, out (int CooldownMs, int MpCost, int GlobalCooldownMs) opt);
                string weaponType = InferWeaponTypeFromKey(prop.Name);
                string rawJson = v.GetRawText();

                var skillEntity = new SkillTemplateEntity
                {
                    SkillId = uid,
                    NameKey = prop.Name,
                    DisplayName = prop.Name,
                    WeaponType = weaponType,
                    DefaultVariantId = 1,
                    CooldownMs = opt.CooldownMs,
                    ManaCost = opt.MpCost,
                    RangeCm = maxRangeCm,
                    RawPropertiesJson = rawJson
                };

                skills[uid] = skillEntity;

                var effectEntity = new SkillEffectEntity
                {
                    Id = uid,
                    SkillId = uid,
                    EffectType = isDash ? "dash" : "damage",
                    TargetType = "single_enemy",
                    DamageMultiplier = 1.0f,
                    DashDistanceCm = isDash ? Math.Max(1050, maxRangeCm) : 0,
                    StopOffsetCm = 180,
                    MpCost = opt.MpCost,
                    StaminaCost = 0,
                    CooldownMs = opt.CooldownMs,
                    CastTimeMs = castTimeMs,
                    GlobalCooldownMs = opt.GlobalCooldownMs > 0 ? opt.GlobalCooldownMs : 400,
                    MinRangeCm = 0,
                    MaxRangeCm = maxRangeCm,
                    RawPropertiesJson = $"{{\"skill_delay\":{skillDelaySec.ToString(CultureInfo.InvariantCulture)},\"hit_delay\":{hitDelaySec.ToString(CultureInfo.InvariantCulture)},\"hit_frame_ms\":{hitFrameMs}}}"
                };

                skillEffects[uid] = effectEntity;
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }
    }

    private void LoadSkillSetXmls(
        string skillSetDir,
        List<SkillSetEntity> skillSets,
        Dictionary<uint, SkillSetComboMetadata> combos)
    {
        if (!Directory.Exists(skillSetDir))
        {
            return;
        }

        long nextId = 1;
        foreach (string file in Directory.EnumerateFiles(skillSetDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                string content = File.ReadAllText(file);
                if (!content.TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                    !content.TrimStart().StartsWith("<hero_skill_set", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                XDocument xdoc = XDocument.Parse(content);
                XElement? root = xdoc.Root;
                if (root is null || !string.Equals(root.Name.LocalName, "hero_skill_set", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int skillSetGuid = (int?)root.Attribute("guid") ?? 0;
                string skillSetId = (string?)root.Attribute("id") ?? Path.GetFileNameWithoutExtension(file);
                int defenseComplexGuid = (int?)root.Attribute("defense_complex_guid") ?? 0;
                string weaponCategory = NormalizeWeaponCategory(skillSetId);

                XElement? complexList = root.Element("skill_complex_list");
                if (complexList is null)
                {
                    continue;
                }

                foreach (XElement complex in complexList.Elements("skill_complex"))
                {
                    int complexGuid = (int?)complex.Attribute("guid") ?? 0;
                    if (complexGuid <= 0)
                    {
                        continue;
                    }

                    uint wireHash = unchecked((uint)complexGuid * 2u);
                    bool isBasic = string.Equals((string?)complex.Attribute("is_basic_attack"), "true", StringComparison.OrdinalIgnoreCase);
                    string slotAffinity = (string?)complex.Attribute("skill_slot_affinity") ?? string.Empty;
                    int unlockLevel = (int?)complex.Attribute("unlock_level") ?? 1;

                    List<string> comboSkillIds = [];
                    XElement? defaultPreset = complex
                        .Element("context")?
                        .Element("presets")?
                        .Element("preset")?
                        .Element("default");

                    if (defaultPreset is not null)
                    {
                        int step = 0;
                        foreach (XElement stateEl in defaultPreset.Elements())
                        {
                            string? skillKey =
                                (string?)stateEl.Element("complex")?.Attribute("default_skill_id") ??
                                (string?)stateEl.Element("simple")?.Attribute("skill_id");
                            if (string.IsNullOrWhiteSpace(skillKey))
                            {
                                continue;
                            }

                            comboSkillIds.Add(skillKey);
                            skillSets.Add(new SkillSetEntity
                            {
                                Id = nextId++,
                                SkillSetGuid = skillSetGuid,
                                SkillSetId = skillSetId,
                                WeaponCategory = weaponCategory,
                                DefenseComplexGuid = defenseComplexGuid,
                                ComplexGuid = complexGuid,
                                WireSkillHash = wireHash,
                                SkillIdKey = skillKey,
                                IsBasicAttack = isBasic,
                                ComboStep = step++,
                                NextSkillId = string.Empty,
                                SlotAffinity = slotAffinity,
                                UnlockLevel = unlockLevel
                            });
                        }
                    }

                    combos[wireHash] = new SkillSetComboMetadata(
                        complexGuid,
                        wireHash,
                        defenseComplexGuid,
                        weaponCategory,
                        isBasic,
                        comboSkillIds);
                }
            }
            catch (Exception ex)
            {
                _warnLogger?.Invoke($"JsonGameDataRepository skipped SkillSet XML '{Path.GetFileName(file)}': {ex.Message}");
            }
        }
    }

    private void LoadNpcGuidTable(string path, Dictionary<int, NpcTemplateEntity> dest)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using FileStream fs = File.OpenRead(path);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (!TryGetDataTableRows(doc.RootElement, out JsonElement rows))
            {
                return;
            }

            foreach (JsonProperty prop in rows.EnumerateObject())
            {
                int npcId = GetInt(prop.Value, 0, "UID", "NpcId", "Id");
                if (npcId <= 0 && !int.TryParse(prop.Name, out npcId))
                {
                    continue;
                }

                dest[npcId] = new NpcTemplateEntity
                {
                    NpcId = npcId,
                    NameKey = prop.Name,
                    DisplayName = GetString(prop.Value, prop.Name, "DisplayName", "Name"),
                    Level = Math.Max(1, GetInt(prop.Value, 18, "Level")),
                    MaxHp = Math.Max(100, GetInt(prop.Value, 2600, "MaxHp", "Hp")),
                    MoveSpeed = Math.Max(100f, GetFloat(prop.Value, 400f, "MoveSpeed")),
                    IsHostile = GetBool(prop.Value, false, "IsHostile"),
                    RawPropertiesJson = prop.Value.GetRawText()
                };
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }
    }

    private void LoadEnglishLocalization(string path, Dictionary<string, string> dest)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using FileStream fs = File.OpenRead(path);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (JsonProperty nsProp in doc.RootElement.EnumerateObject())
            {
                if (nsProp.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (JsonProperty entry in nsProp.Value.EnumerateObject())
                {
                    if (entry.Value.ValueKind == JsonValueKind.String)
                    {
                        string? text = entry.Value.GetString();
                        if (!string.IsNullOrEmpty(text))
                        {
                            dest[entry.Name] = text;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{path}': {ex.Message}");
        }
    }

    private Dictionary<string, IReadOnlyList<string>> LoadTutorialConditionBlueprints(string tutorialConditionDir)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(tutorialConditionDir))
        {
            return result;
        }

        foreach (string file in Directory.EnumerateFiles(tutorialConditionDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            string bpName = Path.GetFileNameWithoutExtension(file);
            try
            {
                using FileStream fs = File.OpenRead(file);
                using JsonDocument doc = JsonDocument.Parse(fs);
                List<string> funcNames = [];
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement export in doc.RootElement.EnumerateArray())
                    {
                        if (export.ValueKind == JsonValueKind.Object &&
                            export.TryGetProperty("Type", out JsonElement typeEl) &&
                            string.Equals(typeEl.GetString(), "BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase) &&
                            export.TryGetProperty("FuncMap", out JsonElement funcMap) &&
                            funcMap.ValueKind == JsonValueKind.Object)
                        {
                            foreach (JsonProperty fn in funcMap.EnumerateObject())
                            {
                                funcNames.Add(fn.Name);
                            }
                        }
                    }
                }

                result[bpName] = funcNames;
            }
            catch (Exception ex)
            {
                _warnLogger?.Invoke($"JsonGameDataRepository failed reading TutorialCondition '{Path.GetFileName(file)}': {ex.Message}");
            }
        }

        return result;
    }

    private Dictionary<string, TutorialStepDefinition> LoadTutorialSteps(
        string tutorialTablePath,
        IReadOnlyDictionary<string, IReadOnlyList<string>> conditionBlueprints)
    {
        var result = new Dictionary<string, TutorialStepDefinition>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(tutorialTablePath))
        {
            return result;
        }

        try
        {
            using FileStream fs = File.OpenRead(tutorialTablePath);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (!TryGetDataTableRows(doc.RootElement, out JsonElement rows))
            {
                return result;
            }

            foreach (JsonProperty prop in rows.EnumerateObject())
            {
                JsonElement v = prop.Value;
                string assetPath = string.Empty;
                if (v.TryGetProperty("ConditionBPClass", out JsonElement bpClass) &&
                    bpClass.ValueKind == JsonValueKind.Object)
                {
                    assetPath = GetString(bpClass, string.Empty, "AssetPathName");
                }

                string bpName = string.Empty;
                if (!string.IsNullOrWhiteSpace(assetPath))
                {
                    int lastSlash = assetPath.LastIndexOf('/');
                    string tail = lastSlash >= 0 ? assetPath[(lastSlash + 1)..] : assetPath;
                    int dot = tail.IndexOf('.');
                    bpName = dot > 0 ? tail[..dot] : tail;
                }

                int eventCount = !string.IsNullOrWhiteSpace(bpName) &&
                                 conditionBlueprints.TryGetValue(bpName, out IReadOnlyList<string>? funcs)
                    ? funcs.Count
                    : 0;

                result[prop.Name] = new TutorialStepDefinition(
                    RowName: prop.Name,
                    ConditionBlueprintAsset: assetPath,
                    ConditionBlueprintName: bpName,
                    DelayMs: GetInt(v, 0, "DelayMs"),
                    WidgetKey: GetString(v, "WidgetTutorialLeft", "WidgetKey"),
                    TutorialActiveType: GetString(v, "ETutorialActiveType::kNormal", "TutorialActiveType"),
                    ConditionEventCount: eventCount);
            }
        }
        catch (Exception ex)
        {
            _warnLogger?.Invoke($"JsonGameDataRepository failed reading '{tutorialTablePath}': {ex.Message}");
        }

        return result;
    }

    private static bool TryGetDataTableRows(JsonElement root, out JsonElement rows)
    {
        if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
        {
            JsonElement first = root[0];
            if (first.ValueKind == JsonValueKind.Object &&
                first.TryGetProperty("Rows", out rows) &&
                rows.ValueKind == JsonValueKind.Object)
            {
                return true;
            }
        }
        else if (root.ValueKind == JsonValueKind.Object &&
                 root.TryGetProperty("Rows", out rows) &&
                 rows.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        rows = default;
        return false;
    }

    private static string ResolveStarterWeaponType(int itemId, string fallback) => itemId switch
    {
        20084002 => "Greatsword",
        20024002 => "Longbow",
        _ => fallback
    };

    private static string InferWeaponTypeFromKey(string key)
    {
        if (key.Contains("_SW2_", StringComparison.OrdinalIgnoreCase)) return "Greatsword";
        if (key.Contains("_BO_", StringComparison.OrdinalIgnoreCase)) return "Longbow";
        if (key.Contains("_CR_", StringComparison.OrdinalIgnoreCase)) return "Crossbow";
        if (key.Contains("_DA_", StringComparison.OrdinalIgnoreCase)) return "Dagger";
        if (key.Contains("_SW_", StringComparison.OrdinalIgnoreCase)) return "Sword";
        if (key.Contains("_ST_", StringComparison.OrdinalIgnoreCase)) return "Staff";
        if (key.Contains("_WA_", StringComparison.OrdinalIgnoreCase)) return "Wand";
        if (key.Contains("_SP_", StringComparison.OrdinalIgnoreCase)) return "Spear";
        if (key.Contains("_ORB_", StringComparison.OrdinalIgnoreCase)) return "Orb";
        if (key.Contains("_GT_", StringComparison.OrdinalIgnoreCase)) return "Gauntlet";
        return string.Empty;
    }

    private static string NormalizeWeaponCategory(string skillSetId)
    {
        if (skillSetId.Contains("Sword2h", StringComparison.OrdinalIgnoreCase)) return "Greatsword";
        if (skillSetId.Contains("Crossbow", StringComparison.OrdinalIgnoreCase)) return "Crossbow";
        if (skillSetId.Contains("Bow", StringComparison.OrdinalIgnoreCase)) return "Longbow";
        if (skillSetId.Contains("Dagger", StringComparison.OrdinalIgnoreCase)) return "Dagger";
        if (skillSetId.Contains("Sword", StringComparison.OrdinalIgnoreCase)) return "Sword";
        if (skillSetId.Contains("Staff", StringComparison.OrdinalIgnoreCase)) return "Staff";
        if (skillSetId.Contains("Wand", StringComparison.OrdinalIgnoreCase)) return "Wand";
        if (skillSetId.Contains("Spear", StringComparison.OrdinalIgnoreCase)) return "Spear";
        if (skillSetId.Contains("Orb", StringComparison.OrdinalIgnoreCase)) return "Orb";
        if (skillSetId.Contains("Gauntlet", StringComparison.OrdinalIgnoreCase)) return "Gauntlet";
        return skillSetId;
    }

    private static int ParseTrailingConstantInt(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        int lastUnderscore = value.LastIndexOf('_');
        string tail = lastUnderscore >= 0 ? value[(lastUnderscore + 1)..] : value;
        return int.TryParse(tail, out int parsed) && parsed > 0 ? parsed : 0;
    }

    private static string ResolveDataRoot(string? explicitDataRoot)
    {
        if (!string.IsNullOrWhiteSpace(explicitDataRoot) && Directory.Exists(explicitDataRoot))
        {
            return Path.GetFullPath(explicitDataRoot);
        }

        string?[] roots = [Directory.GetCurrentDirectory(), AppContext.BaseDirectory];
        foreach (string? start in roots)
        {
            string? dir = start;
            while (!string.IsNullOrEmpty(dir))
            {
                string candidate = Path.Combine(dir, "data");
                if (Directory.Exists(candidate) &&
                    (Directory.Exists(Path.Combine(candidate, "raw")) ||
                     Directory.Exists(Path.Combine(candidate, "client_dump"))))
                {
                    return candidate;
                }

                dir = Directory.GetParent(dir)?.FullName;
            }
        }

        return Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "data"));
    }

    private static int GetInt(JsonElement obj, int fallback, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement el))
            {
                if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int val))
                {
                    return val;
                }

                if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int parsed))
                {
                    return parsed;
                }
            }
        }

        return fallback;
    }

    private static int? GetNullableInt(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int val))
            {
                return val;
            }
        }

        return null;
    }

    private static long GetLong(JsonElement obj, long fallback, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long val))
            {
                return val;
            }
        }

        return fallback;
    }

    private static float GetFloat(JsonElement obj, float fallback, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetSingle(out float val))
            {
                return val;
            }
        }

        return fallback;
    }

    private static bool GetBool(JsonElement obj, bool fallback, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement el))
            {
                if (el.ValueKind == JsonValueKind.True) return true;
                if (el.ValueKind == JsonValueKind.False) return false;
            }
        }

        return fallback;
    }

    private static string GetString(JsonElement obj, string fallback, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String)
            {
                string? s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    return s;
                }
            }
        }

        return fallback;
    }
}
