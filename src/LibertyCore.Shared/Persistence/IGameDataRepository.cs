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
/// Full retail NPC spawn &amp; patrol definition loaded from <c>data/server_data/spawns_20212.json</c>.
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

/// <summary>
/// Snapshot of all static reference tables loaded from <c>data/</c> JSON/XML on World startup.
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
    FrozenDictionary<ulong, NpcSpawnDefinition>? NpcSpawnsByEntity = null);

/// <summary>
/// Read-only static game-data lookup service backed by PostgreSQL template tables with verified fallback defaults.
/// </summary>
public interface IGameDataRepository
{
    WorldTemplateCatalog? CachedCatalog { get; }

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
