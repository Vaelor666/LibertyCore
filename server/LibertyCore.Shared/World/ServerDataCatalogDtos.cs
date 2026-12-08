using System.Text.Json.Serialization;
using LibertyCore.Shared.Persistence;

namespace LibertyCore.Shared.World;

/// <summary>
/// Normalized skill catalog entry serialized in <c>data/server_data/skills.json</c>.
/// All timing fields are normalized to integer milliseconds on export and re-validated on load.
/// </summary>
public sealed record ServerSkillDto(
    [property: JsonPropertyName("skillId")] int SkillId,
    [property: JsonPropertyName("nameKey")] string NameKey,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("weaponType")] string WeaponType,
    [property: JsonPropertyName("skillGroupId")] int? SkillGroupId,
    [property: JsonPropertyName("defaultVariantId")] int DefaultVariantId,
    [property: JsonPropertyName("manaCost")] int ManaCost,
    [property: JsonPropertyName("cooldownMs")] int CooldownMs,
    [property: JsonPropertyName("globalCooldownMs")] int GlobalCooldownMs,
    [property: JsonPropertyName("castTimeMs")] int CastTimeMs,
    [property: JsonPropertyName("hitFrameMs")] int HitFrameMs,
    [property: JsonPropertyName("animationDurationMs")] int AnimationDurationMs,
    [property: JsonPropertyName("timerAMs")] int TimerAMs,
    [property: JsonPropertyName("hitTimeMs")] int HitTimeMs,
    [property: JsonPropertyName("skillDelaySec")] float SkillDelaySec,
    [property: JsonPropertyName("hitDelaySec")] float HitDelaySec,
    [property: JsonPropertyName("rangeCm")] int RangeCm);

/// <summary>
/// Normalized skill effect entry serialized in <c>data/server_data/skill_effects.json</c>.
/// </summary>
public sealed record ServerSkillEffectDto(
    [property: JsonPropertyName("skillId")] int SkillId,
    [property: JsonPropertyName("effectType")] string EffectType,
    [property: JsonPropertyName("targetType")] string TargetType,
    [property: JsonPropertyName("mpCost")] int MpCost,
    [property: JsonPropertyName("staminaCost")] int StaminaCost,
    [property: JsonPropertyName("minRangeCm")] int MinRangeCm,
    [property: JsonPropertyName("maxRangeCm")] int MaxRangeCm,
    [property: JsonPropertyName("cooldownMs")] int CooldownMs,
    [property: JsonPropertyName("globalCooldownMs")] int GlobalCooldownMs,
    [property: JsonPropertyName("castTimeMs")] int CastTimeMs,
    [property: JsonPropertyName("hitFrameMs")] int HitFrameMs,
    [property: JsonPropertyName("animationDurationMs")] int AnimationDurationMs,
    [property: JsonPropertyName("timerAMs")] int TimerAMs,
    [property: JsonPropertyName("hitTimeMs")] int HitTimeMs,
    [property: JsonPropertyName("skillDelaySec")] float SkillDelaySec,
    [property: JsonPropertyName("hitDelaySec")] float HitDelaySec,
    [property: JsonPropertyName("damageMultiplier")] float DamageMultiplier,
    [property: JsonPropertyName("dashDistanceCm")] int DashDistanceCm,
    [property: JsonPropertyName("stopOffsetCm")] int StopOffsetCm);

/// <summary>
/// Normalized skill set binding serialized in <c>data/server_data/skill_sets.json</c>.
/// </summary>
public sealed record ServerSkillSetDto(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("skillSetGuid")] int SkillSetGuid,
    [property: JsonPropertyName("skillSetId")] string SkillSetId,
    [property: JsonPropertyName("weaponCategory")] string WeaponCategory,
    [property: JsonPropertyName("defenseComplexGuid")] int DefenseComplexGuid,
    [property: JsonPropertyName("complexGuid")] int ComplexGuid,
    [property: JsonPropertyName("wireSkillHash")] long WireSkillHash,
    [property: JsonPropertyName("skillIdKey")] string SkillIdKey,
    [property: JsonPropertyName("isBasicAttack")] bool IsBasicAttack,
    [property: JsonPropertyName("comboStep")] int ComboStep,
    [property: JsonPropertyName("nextSkillId")] string NextSkillId,
    [property: JsonPropertyName("slotAffinity")] string SlotAffinity,
    [property: JsonPropertyName("unlockLevel")] int UnlockLevel);

/// <summary>
/// Normalized skill combo chain serialized in <c>data/server_data/skillset_combos.json</c>.
/// </summary>
public sealed record ServerSkillSetComboDto(
    [property: JsonPropertyName("complexGuid")] int ComplexGuid,
    [property: JsonPropertyName("wireSkillHash")] uint WireSkillHash,
    [property: JsonPropertyName("defenseComplexGuid")] int DefenseComplexGuid,
    [property: JsonPropertyName("weaponType")] string WeaponType,
    [property: JsonPropertyName("isBasicAttack")] bool IsBasicAttack,
    [property: JsonPropertyName("comboSkillIds")] IReadOnlyList<string> ComboSkillIds);

/// <summary>
/// Normalized NPC template serialized in <c>data/server_data/npcs.json</c>.
/// </summary>
public sealed record ServerNpcDto(
    [property: JsonPropertyName("npcId")] int NpcId,
    [property: JsonPropertyName("nameKey")] string NameKey,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("level")] int Level,
    [property: JsonPropertyName("maxHp")] int MaxHp,
    [property: JsonPropertyName("moveSpeed")] float MoveSpeed,
    [property: JsonPropertyName("isHostile")] bool IsHostile);

/// <summary>
/// Normalized item template serialized in <c>data/server_data/items.json</c>.
/// </summary>
public sealed record ServerItemDto(
    [property: JsonPropertyName("itemId")] int ItemId,
    [property: JsonPropertyName("nameKey")] string NameKey,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("equipSlot")] int? EquipSlot,
    [property: JsonPropertyName("itemSlotIndex")] int? ItemSlotIndex,
    [property: JsonPropertyName("weaponType")] string WeaponType,
    [property: JsonPropertyName("grade")] int Grade);

/// <summary>
/// Normalized quest template serialized in <c>data/server_data/quests.json</c>.
/// </summary>
public sealed record ServerQuestDto(
    [property: JsonPropertyName("questId")] int QuestId,
    [property: JsonPropertyName("nameKey")] string NameKey,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("chapter")] string Chapter,
    [property: JsonPropertyName("objectivesJson")] string ObjectivesJson,
    [property: JsonPropertyName("rewardsJson")] string RewardsJson);

/// <summary>
/// Static NPC spawns and zone safe points serialized in <c>data/server_data/spawns.json</c>.
/// </summary>
public sealed record ServerSpawnsCatalogDto(
    [property: JsonPropertyName("safePoints")] IReadOnlyList<ZoneSafePointEntity> SafePoints,
    [property: JsonPropertyName("staticNpcSpawns")] IReadOnlyList<StaticNpcSpawnEntity> StaticNpcSpawns);

/// <summary>
/// Unified world spawns catalog serialized in <c>tools/data/world_spawns.json</c>.
/// Combines zone safe points, static NPC spawns, and retail patrol-linked spawn definitions.
/// </summary>
public sealed record ServerWorldSpawnsDto(
    [property: JsonPropertyName("safePoints")] IReadOnlyList<ZoneSafePointEntity> SafePoints,
    [property: JsonPropertyName("staticNpcSpawns")] IReadOnlyList<StaticNpcSpawnEntity> StaticNpcSpawns,
    [property: JsonPropertyName("retailSpawns")] IReadOnlyList<NpcSpawnDefinition> RetailSpawns);

/// <summary>
/// World object / map &amp; zone GUID entry serialized in <c>tools/data/world_objects.json</c>.
/// </summary>
public sealed record ServerWorldObjectDto(
    [property: JsonPropertyName("guidHex")] string GuidHex,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("sourceTable")] string SourceTable);

/// <summary>
/// Map events, codex GUIDs, and opening tutorial steps linked to <c>TutorialCondition</c> Blueprints
/// serialized in <c>tools/data/map_events.json</c>.
/// </summary>
public sealed record ServerMapEventsDto(
    [property: JsonPropertyName("tutorialSteps")] IReadOnlyList<TutorialStepDefinition> TutorialSteps,
    [property: JsonPropertyName("tutorialConditionBlueprints")] IReadOnlyDictionary<string, IReadOnlyList<string>> TutorialConditionBlueprints,
    [property: JsonPropertyName("codexGuids")] IReadOnlyList<string> CodexGuids);

/// <summary>
/// Opening tutorial steps and linked <c>TutorialCondition</c> Blueprints serialized in
/// <c>data/server_data/tutorial_steps.json</c>.
/// </summary>
public sealed record ServerTutorialCatalogDto(
    [property: JsonPropertyName("tutorialSteps")] IReadOnlyList<TutorialStepDefinition> TutorialSteps,
    [property: JsonPropertyName("tutorialConditionBlueprints")] IReadOnlyDictionary<string, IReadOnlyList<string>> TutorialConditionBlueprints);

/// <summary>
/// Shared unit-normalization helpers ensuring skill timing fields are always consistent milliseconds
/// (never resolving to 0ms due to seconds-vs-milliseconds scaling).
/// </summary>
public static class SkillTimingNormalizer
{
    public const float RetailAttackSpeedBaseMs = 1350.0f;

    /// <summary>
    /// Converts a raw timing value that may be expressed in seconds (e.g. <c>0.385</c> or <c>1.035</c>)
    /// or already in milliseconds (e.g. <c>520</c> or <c>1398</c>) into integer milliseconds.
    /// </summary>
    public static int NormalizeToMilliseconds(double rawValue, int fallbackMs, int minMs = 100, int maxMs = 600000)
    {
        if (double.IsNaN(rawValue) || double.IsInfinity(rawValue) || rawValue <= 0.0)
        {
            return fallbackMs;
        }

        // Values <= 30.0 with fractional seconds or small integer seconds are treated as seconds -> ms.
        int ms = rawValue <= 30.0
            ? (int)Math.Round(rawValue * 1000.0)
            : (int)Math.Round(rawValue);

        return ms <= 0 ? fallbackMs : Math.Clamp(ms, minMs, maxMs);
    }

    public static (int CastTimeMs, int HitFrameMs, int AnimationDurationMs, int TimerAMs, int HitTimeMs) NormalizeSkillTimings(
        float skillDelaySec,
        float hitDelaySec,
        int explicitCastTimeMs,
        int explicitHitFrameMs,
        int explicitAnimationDurationMs,
        int explicitTimerAMs,
        int explicitHitTimeMs)
    {
        int timerAMs = explicitTimerAMs > 0
            ? explicitTimerAMs
            : (skillDelaySec > 0.05f && skillDelaySec <= 10.0f
                ? (int)MathF.Round(skillDelaySec * RetailAttackSpeedBaseMs)
                : 0);

        int hitTimeMs = explicitHitTimeMs > 0
            ? explicitHitTimeMs
            : (hitDelaySec > 0.01f && hitDelaySec <= 10.0f
                ? (int)MathF.Round(hitDelaySec * RetailAttackSpeedBaseMs)
                : 0);

        int animDurationMs = explicitAnimationDurationMs > 0
            ? explicitAnimationDurationMs
            : (timerAMs > 0
                ? timerAMs
                : (skillDelaySec > 0.05f ? NormalizeToMilliseconds(skillDelaySec, 1200, 120, 15000) : 0));

        int castTimeMs = explicitCastTimeMs > 0
            ? explicitCastTimeMs
            : (animDurationMs > 0 ? animDurationMs : 0);

        int hitFrameMs = explicitHitFrameMs > 0
            ? explicitHitFrameMs
            : (hitDelaySec > 0.01f && hitDelaySec <= 5.0f
                ? Math.Clamp((int)MathF.Round(hitDelaySec * 1000.0f), 120, 900)
                : (hitTimeMs > 0 ? Math.Clamp((int)MathF.Round(hitTimeMs / 1.35f), 120, 900) : 0));

        return (castTimeMs, hitFrameMs, animDurationMs, timerAMs, hitTimeMs);
    }
}
