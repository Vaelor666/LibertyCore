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
/// Snapshot of all static reference tables loaded from PostgreSQL <c>libertycore</c> on World startup.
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
    IReadOnlyList<SkillSetEntity>? SkillSets = null);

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
