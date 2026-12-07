namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Read-only game-data lookup service with verified fallback defaults.
/// Static client reference tables were removed from PostgreSQL (strictly mutable runtime tables remain);
/// this repository serves the verified in-memory fallback catalog without querying dropped SQL tables.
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

    private WorldTemplateCatalog? _cachedCatalog;

    public WorldTemplateCatalog? CachedCatalog => Volatile.Read(ref _cachedCatalog);

    public PostgresGameDataRepository(
        string? postgresConnectionString = null,
        Action<string>? warnLogger = null)
    {
        _ = postgresConnectionString;
        _ = warnLogger;
    }

    public Task<WorldTemplateCatalog> LoadWorldCatalogAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        if (CachedCatalog is { } existing)
        {
            return Task.FromResult(existing);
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
        return Task.FromResult(fallback);
    }

    public Task<ZoneSafePointEntity> GetDefaultSafePointAsync(int zoneId, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        if (CachedCatalog is { SafePoints.Count: > 0 } cached)
        {
            ZoneSafePointEntity? match = cached.SafePoints
                .Where(x => x.ZoneId == zoneId)
                .OrderByDescending(x => x.IsDefaultSpawn)
                .ThenBy(x => x.Id)
                .FirstOrDefault();
            if (match is not null)
            {
                return Task.FromResult(match);
            }
        }

        return Task.FromResult(zoneId == OpenWorldDefaultSafePoint.ZoneId
            ? OpenWorldDefaultSafePoint
            : TutorialDefaultSafePoint);
    }

    public Task<ItemTemplateEntity?> GetItemTemplateAsync(int itemId, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(CachedCatalog?.Items.GetValueOrDefault(itemId));
    }

    public Task<IReadOnlyList<StarterLoadoutSeed.EquipmentSeed>> GetStarterEquipmentAsync(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(StarterLoadoutSeed.StarterEquipment);
    }

    public Task<SkillTemplateEntity?> GetSkillTemplateAsync(int skillId, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(CachedCatalog?.Skills.GetValueOrDefault(skillId));
    }

    public Task<IReadOnlyDictionary<int, SkillTemplateEntity>> GetSkillTemplatesByIdsAsync(
        IEnumerable<int> skillIds,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var result = new Dictionary<int, SkillTemplateEntity>();
        if (CachedCatalog is { Skills.Count: > 0 } cached)
        {
            foreach (int id in skillIds)
            {
                if (cached.Skills.TryGetValue(id, out SkillTemplateEntity? skill))
                {
                    result[id] = skill;
                }
            }
        }

        return Task.FromResult<IReadOnlyDictionary<int, SkillTemplateEntity>>(result);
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

    public Task<QuestTemplateEntity?> GetQuestTemplateAsync(int questId, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(CachedCatalog?.Quests.GetValueOrDefault(questId));
    }

    public Task<NpcTemplateEntity?> GetNpcTemplateAsync(int npcId, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult(CachedCatalog?.Npcs.GetValueOrDefault(npcId));
    }

    public Task<IReadOnlyList<StaticNpcSpawnEntity>> GetStaticNpcSpawnsByZoneAsync(int zoneId, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        if (CachedCatalog is { StaticNpcSpawns.Count: > 0 } cached)
        {
            StaticNpcSpawnEntity[] matches = cached.StaticNpcSpawns
                .Where(x => x.ZoneId == zoneId)
                .OrderBy(x => x.Id)
                .ToArray();
            return Task.FromResult<IReadOnlyList<StaticNpcSpawnEntity>>(matches);
        }

        return Task.FromResult<IReadOnlyList<StaticNpcSpawnEntity>>([]);
    }

    public Task<string?> GetLocalizationAsync(string stringKey, CancellationToken cancellationToken)
    {
        _ = stringKey;
        _ = cancellationToken;
        return Task.FromResult<string?>(null);
    }
}
