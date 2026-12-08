using System.Collections.Frozen;

namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Parsed FModel <c>ClientXml/SkillSet</c> combo metadata extracted from <c>skill_templates.raw_properties_json</c>.
/// </summary>
public sealed record SkillSetComboMetadata(
    int ComplexGuid,
    uint WireSkillHash,
    int DefenseComplexGuid,
    string WeaponType,
    bool IsBasicAttack,
    IReadOnlyList<string> ComboSkillIds);

/// <summary>
/// Opening tutorial step metadata loaded from <c>TLTutorial.json</c> and linked to its
/// <c>TLTutorialConditionObject</c> Blueprint in <c>Content/TutorialCondition/*.json</c>.
/// </summary>
public sealed record TutorialStepDefinition(
    string RowName,
    string ConditionBlueprintAsset,
    string ConditionBlueprintName,
    int DelayMs,
    string WidgetKey,
    string TutorialActiveType,
    int ConditionEventCount);

/// <summary>
/// Single 3D patrol waypoint extracted from retail <c>0x12347A53</c> / <c>0x12347A78</c> / <c>0x12347A7B</c> captures.
/// </summary>
public readonly record struct NpcPatrolWaypoint(float X, float Y, float Z);

/// <summary>
/// Full retail NPC spawn &amp; patrol definition loaded from <c>tools/data/world_npcs.json</c>.
/// </summary>
public sealed record NpcSpawnDefinition(
    ulong EntityId,
    int NpcTemplateId,
    int ZoneId,
    float X,
    float Y,
    float Z,
    uint Yaw,
    int MaxHp,
    int Level,
    bool IsHostile,
    float WalkSpeed,
    float RunSpeed,
    IReadOnlyList<NpcPatrolWaypoint> PatrolWaypoints);

public sealed record ShopTemplateRecord(int ShopId, string NameKey, string SourceTable, string ShopType, string CurrencyItem, int Price);
public sealed record LootTemplateRecord(int LootId, string NameKey, string SourceTable, string ItemKey, int MinQuantity, int MaxQuantity, float DropRate);
public sealed record MorphTemplateRecord(int MorphId, string NameKey, string DisplayName, string MorphType, float MoveSpeed);
public sealed record ZoneTemplateRecord(int ZoneId, string NameKey, string DisplayName, string ZoneType, float PosX, float PosY, float PosZ, int Yaw, bool IsSafePoint);
public sealed record WorldObjectRecord(ulong ObjectId, string GuidHex, string Category, string SourceTable);

/// <summary>
/// Snapshot of all static reference tables loaded from embedded <c>tools/data/*.json</c> resources on World startup.
/// </summary>
public sealed record WorldTemplateCatalog(
    IReadOnlyDictionary<int, SkillTemplateEntity> Skills,
    IReadOnlyDictionary<int, ItemTemplateEntity> Items,
    IReadOnlyDictionary<int, NpcTemplateEntity> Npcs,
    IReadOnlyList<StaticNpcSpawnEntity> StaticNpcSpawns,
    IReadOnlyDictionary<int, QuestTemplateEntity> Quests,
    IReadOnlyList<ZoneSafePointEntity> SafePoints,
    int LocalizationStringCount,
    bool LoadedFromPostgres,
    IReadOnlyDictionary<uint, SkillSetComboMetadata>? SkillSetCombos = null,
    IReadOnlyDictionary<int, SkillEffectEntity>? SkillEffects = null,
    IReadOnlyList<SkillSetEntity>? SkillSets = null,
    IReadOnlyDictionary<string, TutorialStepDefinition>? TutorialSteps = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? TutorialConditionBlueprints = null,
    FrozenDictionary<ulong, NpcSpawnDefinition>? NpcSpawnsByEntity = null,
    FrozenDictionary<int, ShopTemplateRecord>? Shops = null,
    FrozenDictionary<int, LootTemplateRecord>? Loot = null,
    FrozenDictionary<int, MorphTemplateRecord>? Morphs = null,
    FrozenDictionary<int, ZoneTemplateRecord>? Zones = null,
    FrozenDictionary<ulong, WorldObjectRecord>? WorldObjects = null);

/// <summary>
/// Read-only static game-data lookup service backed by embedded <c>tools/data/*.json</c> catalogs with verified fallback defaults.
/// </summary>
public interface IGameDataRepository
{
    WorldTemplateCatalog? CachedCatalog { get; }

    FrozenDictionary<int, ShopTemplateRecord> Shops => CachedCatalog?.Shops ?? FrozenDictionary<int, ShopTemplateRecord>.Empty;

    FrozenDictionary<int, LootTemplateRecord> Loot => CachedCatalog?.Loot ?? FrozenDictionary<int, LootTemplateRecord>.Empty;

    FrozenDictionary<int, MorphTemplateRecord> Morphs => CachedCatalog?.Morphs ?? FrozenDictionary<int, MorphTemplateRecord>.Empty;

    FrozenDictionary<int, ZoneTemplateRecord> Zones => CachedCatalog?.Zones ?? FrozenDictionary<int, ZoneTemplateRecord>.Empty;

    FrozenDictionary<ulong, WorldObjectRecord> WorldObjects => CachedCatalog?.WorldObjects ?? FrozenDictionary<ulong, WorldObjectRecord>.Empty;

    Stream? OpenNavGridStream() => null;

    Task<WorldTemplateCatalog> LoadWorldCatalogAsync(CancellationToken cancellationToken);

    Task<ZoneSafePointEntity> GetDefaultSafePointAsync(int zoneId, CancellationToken cancellationToken);

    Task<ItemTemplateEntity?> GetItemTemplateAsync(int itemId, CancellationToken cancellationToken);

    Task<IReadOnlyList<StarterLoadoutSeed.EquipmentSeed>> GetStarterEquipmentAsync(CancellationToken cancellationToken);

    Task<SkillTemplateEntity?> GetSkillTemplateAsync(int skillId, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<int, SkillTemplateEntity>> GetSkillTemplatesByIdsAsync(
        IEnumerable<int> skillIds,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<StarterLoadoutSeed.SkillSeed>> GetStarterSkillsAsync(CancellationToken cancellationToken);

    Task<float> GetDefaultMoveSpeedAsync(CancellationToken cancellationToken);

    Task<QuestTemplateEntity?> GetQuestTemplateAsync(int questId, CancellationToken cancellationToken);

    Task<NpcTemplateEntity?> GetNpcTemplateAsync(int npcId, CancellationToken cancellationToken);

    Task<IReadOnlyList<StaticNpcSpawnEntity>> GetStaticNpcSpawnsByZoneAsync(int zoneId, CancellationToken cancellationToken);

    Task<string?> GetLocalizationAsync(string stringKey, CancellationToken cancellationToken);
}
