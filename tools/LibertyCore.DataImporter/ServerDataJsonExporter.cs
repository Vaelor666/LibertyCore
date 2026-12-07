using System.Text.Json;
using LibertyCore.Shared.Persistence;
using LibertyCore.Shared.World;

namespace LibertyCore.DataImporter;

/// <summary>
/// Exports normalized, human-readable JSON catalog files under <c>data/server_data/*.json</c>
/// for fast <see cref="System.Collections.Frozen.FrozenDictionary{TKey, TValue}"/> boot loading
/// in <see cref="JsonWorldCatalogLoader"/> (without PostgreSQL static template tables).
/// </summary>
public static class ServerDataJsonExporter
{
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false
    };

    public static async Task<ServerDataExportSummary> ExportAllAsync(
        string serverDataDir,
        IReadOnlyDictionary<int, SkillTemplateEntity> skills,
        IReadOnlyDictionary<long, SkillEffectEntity> skillEffects,
        IReadOnlyList<SkillSetEntity> skillSets,
        IReadOnlyDictionary<uint, SkillSetComboMetadata> skillSetCombos,
        IReadOnlyDictionary<int, NpcTemplateEntity> npcs,
        IReadOnlyDictionary<int, ItemTemplateEntity> items,
        IReadOnlyDictionary<int, QuestTemplateEntity> quests,
        IReadOnlyList<ZoneSafePointEntity> safePoints,
        IReadOnlyList<StaticNpcSpawnEntity> staticNpcSpawns,
        IReadOnlyDictionary<string, TutorialStepDefinition> tutorialSteps,
        IReadOnlyDictionary<string, IReadOnlyList<string>> tutorialConditionBlueprints,
        IReadOnlyDictionary<string, string> localization,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(serverDataDir);

        List<ServerSkillDto> skillDtos = skills.Values
            .OrderBy(x => x.SkillId)
            .Select(MapSkillDto)
            .ToList();

        List<ServerSkillEffectDto> effectDtos = skillEffects.Values
            .OrderBy(x => x.SkillId)
            .Select(MapSkillEffectDto)
            .ToList();

        List<ServerSkillSetDto> skillSetDtos = skillSets
            .OrderBy(x => x.ComplexGuid)
            .ThenBy(x => x.ComboStep)
            .Select((x, idx) => new ServerSkillSetDto(
                Id: x.Id > 0 ? x.Id : idx + 1,
                SkillSetGuid: x.SkillSetGuid,
                SkillSetId: x.SkillSetId ?? string.Empty,
                WeaponCategory: x.WeaponCategory ?? string.Empty,
                DefenseComplexGuid: x.DefenseComplexGuid,
                ComplexGuid: x.ComplexGuid,
                WireSkillHash: x.WireSkillHash > 0 ? x.WireSkillHash : x.ComplexGuid * 2L,
                SkillIdKey: x.SkillIdKey ?? string.Empty,
                IsBasicAttack: x.IsBasicAttack,
                ComboStep: x.ComboStep,
                NextSkillId: x.NextSkillId ?? string.Empty,
                SlotAffinity: x.SlotAffinity ?? string.Empty,
                UnlockLevel: Math.Max(1, x.UnlockLevel)))
            .ToList();

        List<ServerSkillSetComboDto> comboDtos = skillSetCombos.Values
            .OrderBy(x => x.ComplexGuid)
            .Select(x => new ServerSkillSetComboDto(
                ComplexGuid: x.ComplexGuid,
                WireSkillHash: x.WireSkillHash,
                DefenseComplexGuid: x.DefenseComplexGuid,
                WeaponType: x.WeaponType,
                IsBasicAttack: x.IsBasicAttack,
                ComboSkillIds: x.ComboSkillIds))
            .ToList();

        List<ServerNpcDto> npcDtos = npcs.Values
            .OrderBy(x => x.NpcId)
            .Select(x => new ServerNpcDto(
                NpcId: x.NpcId,
                NameKey: x.NameKey ?? string.Empty,
                DisplayName: x.DisplayName ?? string.Empty,
                Level: Math.Max(1, x.Level),
                MaxHp: Math.Max(1, x.MaxHp),
                MoveSpeed: x.MoveSpeed > 0f ? x.MoveSpeed : 400f,
                IsHostile: x.IsHostile))
            .ToList();

        List<ServerItemDto> itemDtos = items.Values
            .OrderBy(x => x.ItemId)
            .Select(x => new ServerItemDto(
                ItemId: x.ItemId,
                NameKey: x.NameKey ?? string.Empty,
                DisplayName: x.DisplayName ?? string.Empty,
                Category: x.Category ?? "Misc",
                EquipSlot: x.EquipSlot,
                ItemSlotIndex: x.ItemSlotIndex,
                WeaponType: x.WeaponType ?? string.Empty,
                Grade: x.Grade))
            .ToList();

        List<ServerQuestDto> questDtos = quests.Values
            .OrderBy(x => x.QuestId)
            .Select(x => new ServerQuestDto(
                QuestId: x.QuestId,
                NameKey: x.NameKey ?? string.Empty,
                DisplayName: x.DisplayName ?? string.Empty,
                Chapter: x.Chapter ?? string.Empty,
                ObjectivesJson: x.ObjectivesJson ?? "[]",
                RewardsJson: x.RewardsJson ?? "[]"))
            .ToList();

        var spawnsDto = new ServerSpawnsCatalogDto(
            SafePoints: safePoints.OrderBy(x => x.ZoneId).ThenBy(x => x.Id).ToList(),
            StaticNpcSpawns: staticNpcSpawns.OrderBy(x => x.ZoneId).ThenBy(x => x.Id).ToList());

        var tutorialDto = new ServerTutorialCatalogDto(
            TutorialSteps: tutorialSteps.Values.OrderBy(x => x.RowName, StringComparer.OrdinalIgnoreCase).ToList(),
            TutorialConditionBlueprints: tutorialConditionBlueprints);

        await WriteJsonAsync(Path.Combine(serverDataDir, "skills.json"), skillDtos, PrettyOptions, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(serverDataDir, "skill_effects.json"), effectDtos, PrettyOptions, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(serverDataDir, "skill_sets.json"), skillSetDtos, PrettyOptions, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(serverDataDir, "skillset_combos.json"), comboDtos, PrettyOptions, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(serverDataDir, "npcs.json"), npcDtos, PrettyOptions, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(serverDataDir, "items.json"), itemDtos, PrettyOptions, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(serverDataDir, "quests.json"), questDtos, PrettyOptions, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(serverDataDir, "spawns.json"), spawnsDto, PrettyOptions, cancellationToken).ConfigureAwait(false);
        await WriteJsonAsync(Path.Combine(serverDataDir, "tutorial_steps.json"), tutorialDto, PrettyOptions, cancellationToken).ConfigureAwait(false);

        // Kept on disk for LibertyCore.GmTool display names only (not loaded into LibertyCore.World RAM).
        SortedDictionary<string, string> sortedLoc = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string k, string v) in localization)
        {
            sortedLoc[k] = v;
        }
        await WriteJsonAsync(Path.Combine(serverDataDir, "localization.json"), sortedLoc, CompactOptions, cancellationToken).ConfigureAwait(false);

        return new ServerDataExportSummary(
            Skills: skillDtos.Count,
            SkillEffects: effectDtos.Count,
            SkillSets: skillSetDtos.Count,
            SkillSetCombos: comboDtos.Count,
            Npcs: npcDtos.Count,
            Items: itemDtos.Count,
            Quests: questDtos.Count,
            SafePoints: spawnsDto.SafePoints.Count,
            StaticNpcSpawns: spawnsDto.StaticNpcSpawns.Count,
            TutorialSteps: tutorialDto.TutorialSteps.Count,
            Localization: sortedLoc.Count);
    }

    private static ServerSkillDto MapSkillDto(SkillTemplateEntity entity)
    {
        (float skillDelaySec, float hitDelaySec, int rawGcdMs) = ExtractTimingMetadata(entity.RawPropertiesJson);
        int cooldownMs = entity.CooldownMs > 0
            ? SkillTimingNormalizer.NormalizeToMilliseconds(entity.CooldownMs, entity.CooldownMs, minMs: 100, maxMs: 600000)
            : 0;
        int gcdMs = rawGcdMs > 0 ? rawGcdMs : 400;

        (int castTimeMs, int hitFrameMs, int animDurationMs, int timerAMs, int hitTimeMs) =
            SkillTimingNormalizer.NormalizeSkillTimings(
                skillDelaySec,
                hitDelaySec,
                explicitCastTimeMs: 0,
                explicitHitFrameMs: 0,
                explicitAnimationDurationMs: 0,
                explicitTimerAMs: 0,
                explicitHitTimeMs: 0);

        return new ServerSkillDto(
            SkillId: entity.SkillId,
            NameKey: entity.NameKey ?? string.Empty,
            DisplayName: entity.DisplayName ?? string.Empty,
            WeaponType: entity.WeaponType ?? string.Empty,
            SkillGroupId: entity.SkillGroupId,
            DefaultVariantId: entity.DefaultVariantId,
            ManaCost: entity.ManaCost,
            CooldownMs: cooldownMs,
            GlobalCooldownMs: gcdMs,
            CastTimeMs: castTimeMs,
            HitFrameMs: hitFrameMs,
            AnimationDurationMs: animDurationMs,
            TimerAMs: timerAMs,
            HitTimeMs: hitTimeMs,
            SkillDelaySec: skillDelaySec,
            HitDelaySec: hitDelaySec,
            RangeCm: entity.RangeCm);
    }

    private static ServerSkillEffectDto MapSkillEffectDto(SkillEffectEntity entity)
    {
        (float skillDelaySec, float hitDelaySec, int rawGcdMs) = ExtractTimingMetadata(entity.RawPropertiesJson);
        int cooldownMs = entity.CooldownMs > 0
            ? SkillTimingNormalizer.NormalizeToMilliseconds(entity.CooldownMs, entity.CooldownMs, minMs: 100, maxMs: 600000)
            : 0;
        int gcdMs = entity.GlobalCooldownMs > 0
            ? entity.GlobalCooldownMs
            : (rawGcdMs > 0 ? rawGcdMs : 400);

        (int castTimeMs, int hitFrameMs, int animDurationMs, int timerAMs, int hitTimeMs) =
            SkillTimingNormalizer.NormalizeSkillTimings(
                skillDelaySec,
                hitDelaySec,
                explicitCastTimeMs: entity.CastTimeMs,
                explicitHitFrameMs: 0,
                explicitAnimationDurationMs: 0,
                explicitTimerAMs: 0,
                explicitHitTimeMs: 0);

        return new ServerSkillEffectDto(
            SkillId: entity.SkillId,
            EffectType: entity.EffectType ?? "damage",
            TargetType: entity.TargetType ?? "single_enemy",
            MpCost: entity.MpCost,
            StaminaCost: entity.StaminaCost,
            MinRangeCm: entity.MinRangeCm,
            MaxRangeCm: entity.MaxRangeCm,
            CooldownMs: cooldownMs,
            GlobalCooldownMs: gcdMs,
            CastTimeMs: castTimeMs,
            HitFrameMs: hitFrameMs,
            AnimationDurationMs: animDurationMs,
            TimerAMs: timerAMs,
            HitTimeMs: hitTimeMs,
            SkillDelaySec: skillDelaySec,
            HitDelaySec: hitDelaySec,
            DamageMultiplier: entity.DamageMultiplier > 0f ? entity.DamageMultiplier : 1.0f,
            DashDistanceCm: entity.DashDistanceCm,
            StopOffsetCm: entity.StopOffsetCm > 0 ? entity.StopOffsetCm : 180);
    }

    private static (float SkillDelaySec, float HitDelaySec, int GlobalCooldownMs) ExtractTimingMetadata(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson) || rawJson.Length < 4)
        {
            return (0f, 0f, 0);
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawJson);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (0f, 0f, 0);
            }

            float skillDelay = 0f;
            float hitDelay = 0f;
            int gcdMs = 0;

            if (root.TryGetProperty("skill_delay", out JsonElement sd) && sd.ValueKind == JsonValueKind.Number && sd.TryGetSingle(out float sVal))
            {
                skillDelay = sVal;
            }

            if (root.TryGetProperty("hit_delay", out JsonElement hd) && hd.ValueKind == JsonValueKind.Number && hd.TryGetSingle(out float hVal))
            {
                hitDelay = hVal;
            }

            if (root.TryGetProperty("global_cooldown_ms", out JsonElement gcd) && gcd.ValueKind == JsonValueKind.Number && gcd.TryGetInt32(out int gVal))
            {
                gcdMs = gVal;
            }

            return (skillDelay, hitDelay, gcdMs);
        }
        catch
        {
            return (0f, 0f, 0);
        }
    }

    private static async Task WriteJsonAsync<T>(
        string path,
        T payload,
        JsonSerializerOptions options,
        CancellationToken cancellationToken)
    {
        await using FileStream fs = File.Create(path);
        await JsonSerializer.SerializeAsync(fs, payload, options, cancellationToken).ConfigureAwait(false);
    }
}

public readonly record struct ServerDataExportSummary(
    int Skills,
    int SkillEffects,
    int SkillSets,
    int SkillSetCombos,
    int Npcs,
    int Items,
    int Quests,
    int SafePoints,
    int StaticNpcSpawns,
    int TutorialSteps,
    int Localization);
