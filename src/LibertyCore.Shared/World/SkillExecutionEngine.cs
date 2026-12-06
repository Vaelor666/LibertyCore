using System.Numerics;
using LibertyCore.Shared.Persistence;
using LibertyCore.Shared.Protocol;
using LibertyCore.World.Simulation;

namespace LibertyCore.World.Networking;

/// <summary>
/// Data-driven skill execution parameters resolved from PostgreSQL <c>skill_templates</c>,
/// <c>skill_effects</c>, and <c>skill_sets</c>.
/// </summary>
public readonly record struct ResolvedSkillExecution(
    int MpCost,
    int StaminaCost,
    int MinRangeCm,
    int MaxRangeCm,
    int CooldownMs,
    int WeaponSlot,
    string EffectType,
    string TargetType,
    float DamageMultiplier,
    int DashDistanceCm,
    int StopOffsetCm)
{
    public bool IsDash => string.Equals(EffectType, "dash", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Data-driven skill execution and dash/charge movement engine backed by PostgreSQL
/// <c>skill_templates</c>, <c>skill_effects</c>, and <c>skill_sets</c>.
/// </summary>
public static class SkillExecutionEngine
{
    public static ResolvedSkillExecution Resolve(
        WorldSessionState session,
        IGameDataRepository? gameDataRepository,
        uint skillHash,
        uint parentSkillId,
        int fallbackMpCost,
        int fallbackStaminaCost,
        int fallbackRangeCm,
        int fallbackCooldownMs,
        int fallbackWeaponSlot)
    {
        WorldTemplateCatalog? catalog = gameDataRepository?.CachedCatalog;
        IReadOnlyDictionary<int, SkillTemplateEntity>? skillSource =
            session.SkillTemplates.Count > 0 ? session.SkillTemplates : catalog?.Skills;

        SkillTemplateEntity? tpl = LookupByWireOrHalfId(skillSource, skillHash, parentSkillId);
        SkillEffectEntity? effect = LookupByWireOrHalfId(catalog?.SkillEffects, skillHash, parentSkillId);

        SkillSetComboMetadata? comboMeta = null;
        if (catalog?.SkillSetCombos is { Count: > 0 } combos)
        {
            if (!combos.TryGetValue(parentSkillId, out comboMeta))
            {
                combos.TryGetValue(skillHash, out comboMeta);
            }
        }

        int dbMp = effect is { MpCost: > 0 } ? effect.MpCost : (tpl?.ManaCost ?? 0);
        bool isBasic = comboMeta is { IsBasicAttack: true } || fallbackMpCost == 0;
        int rawMpCost = isBasic
            ? 0
            : (dbMp > 0 ? (dbMp > 500 ? dbMp / 10 : dbMp) : fallbackMpCost);
        int mpCost = rawMpCost > 0 && session.MaxMp > 0 && session.MaxMp < 3000
            ? Math.Clamp((int)Math.Round(rawMpCost * (session.MaxMp / 3000.0)), 6, 20)
            : rawMpCost;

        int staminaCost = effect is { StaminaCost: > 0 } ? effect.StaminaCost : fallbackStaminaCost;
        int minRangeCm = effect?.MinRangeCm ?? 0;
        int dbRange = effect is { MaxRangeCm: > 0 } ? effect.MaxRangeCm : (tpl?.RangeCm ?? 0);
        int maxRangeCm = dbRange > 0
            ? (dbRange <= 50 ? dbRange * 100 : dbRange)
            : fallbackRangeCm;
        int cooldownMs = effect is { CooldownMs: > 0 }
            ? effect.CooldownMs
            : (tpl is { CooldownMs: > 0 } ? tpl.CooldownMs : fallbackCooldownMs);

        int weaponSlot = fallbackWeaponSlot;
        string weaponType = !string.IsNullOrWhiteSpace(tpl?.WeaponType)
            ? tpl.WeaponType
            : (comboMeta?.WeaponType ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(weaponType))
        {
            if (weaponType.Contains("Dagger", StringComparison.OrdinalIgnoreCase) ||
                weaponType.Contains("Bow", StringComparison.OrdinalIgnoreCase) ||
                weaponType.Contains("Crossbow", StringComparison.OrdinalIgnoreCase) ||
                weaponType.Contains("Staff", StringComparison.OrdinalIgnoreCase) ||
                weaponType.Contains("Wand", StringComparison.OrdinalIgnoreCase))
            {
                weaponSlot = 1;
            }
            else if (weaponType.Contains("Sword", StringComparison.OrdinalIgnoreCase) ||
                     weaponType.Contains("Greatsword", StringComparison.OrdinalIgnoreCase))
            {
                weaponSlot = 0;
            }
        }

        string effectType = effect?.EffectType ?? "damage";
        string targetType = effect?.TargetType ?? "single_enemy";
        float damageMultiplier = effect is { DamageMultiplier: > 0f } ? effect.DamageMultiplier : 1.0f;
        int dashDistanceCm = effect?.DashDistanceCm ?? 0;
        int stopOffsetCm = effect is { StopOffsetCm: > 0 } ? effect.StopOffsetCm : 180;

        // Verified Precision Dash (1911937964 / parent 1898294348) always carries dash displacement.
        if (skillHash == 1911937964u || parentSkillId == 1898294348u)
        {
            effectType = "dash";
            if (dashDistanceCm <= 0)
            {
                dashDistanceCm = Math.Max(1050, maxRangeCm);
            }
        }

        return new ResolvedSkillExecution(
            mpCost,
            staminaCost,
            minRangeCm,
            maxRangeCm,
            cooldownMs,
            weaponSlot,
            effectType,
            targetType,
            damageMultiplier,
            dashDistanceCm,
            stopOffsetCm);
    }

    /// <summary>
    /// Computes the floor-clamped dash destination toward the target (or facing direction),
    /// updates the player's server-authoritative position &amp; dash grace window, and returns
    /// the verified <see cref="ZoneDashMotion"/> payload for <c>0x12344474 #10</c>.
    /// </summary>
    public static (float DestX, float DestY, float DestZ, ZoneDashMotion DashMotion) ApplyDashMovement(
        WorldSessionState session,
        ResolvedSkillExecution spec,
        float startX,
        float startY,
        float startZ,
        uint heading,
        NpcRuntimeState? targetNpc,
        Func<WorldSessionState, float, float, float, float> floorZResolver,
        DateTimeOffset now,
        FloorElevationGrid? floorGrid = null)
    {
        float maxDashCm = spec.DashDistanceCm > 0
            ? spec.DashDistanceCm
            : (spec.MaxRangeCm > 0 ? spec.MaxRangeCm : 1050.0f);
        float collisionStopCm = targetNpc is not null ? MathF.Max(150.0f, targetNpc.CollisionRadiusCm + 110.0f) : 150.0f;
        float stopOffsetCm = MathF.Max(collisionStopCm, spec.StopOffsetCm);

        float destX;
        float destY;
        float fallbackZ;

        if (targetNpc is not null)
        {
            float dx = targetNpc.X - startX;
            float dy = targetNpc.Y - startY;
            float dist2D = MathF.Sqrt((dx * dx) + (dy * dy));
            if (dist2D > stopOffsetCm && dist2D > 1.0f)
            {
                float travel = MathF.Min(dist2D - stopOffsetCm, maxDashCm);
                float ratio = travel / dist2D;
                destX = startX + (dx * ratio);
                destY = startY + (dy * ratio);
            }
            else
            {
                destX = startX;
                destY = startY;
            }

            fallbackZ = targetNpc.HomeZ;
        }
        else
        {
            double rad = (heading * Math.PI) / 65536.0;
            float travel = MathF.Min(maxDashCm, 1050.0f);
            destX = startX + (MathF.Cos((float)rad) * travel);
            destY = startY + (MathF.Sin((float)rad) * travel);
            fallbackZ = startZ;
        }

        float destZ;
        if (floorGrid is not null && floorGrid.TotalCellCount > 0)
        {
            // Project every step along the dash path onto walkable floor nodes (<= 150cm from a valid node)
            // so Precision Dash never clips through cave walls or launches off the map.
            if (floorGrid.TryClampDashPath(session.ZoneId, startX, startY, startZ, destX, destY, 150.0f, out float cx, out float cy, out float cz))
            {
                destX = cx;
                destY = cy;
                destZ = cz;
            }
            else
            {
                destX = startX;
                destY = startY;
                destZ = startZ;
            }
        }
        else
        {
            destZ = floorZResolver(session, destX, destY, fallbackZ);
        }

        lock (session.SyncRoot)
        {
            session.X = destX;
            session.Y = destY;
            session.Z = destZ;
            session.AnchorX = destX;
            session.AnchorY = destY;
            session.AnchorZ = destZ;
            session.Heading = heading;
            session.DashGraceUntilUtc = now.AddSeconds(2);
            session.EncryptedMoveCreditCm = 0.0f;
            session.EncryptedStepsWithoutCast = 0;
        }

        // Verified in 231357.pcapng frames [646]/[974]/[2073]: Precision Dash uses 270ms duration + destination transform.
        var motion = new ZoneDashMotion
        {
            DurationMs = 270,
            Destination = new WorldTransform
            {
                Position = new WorldVector3 { X = destX, Y = destY, Z = destZ },
                Heading = heading
            }
        };

        return (destX, destY, destZ, motion);
    }

    private static T? LookupByWireOrHalfId<T>(
        IReadOnlyDictionary<int, T>? map,
        uint skillHash,
        uint parentSkillId)
        where T : class
    {
        if (map is not { Count: > 0 })
        {
            return null;
        }

        if (map.TryGetValue(unchecked((int)skillHash), out T? found))
        {
            return found;
        }

        if (parentSkillId != 0 && map.TryGetValue(unchecked((int)parentSkillId), out found))
        {
            return found;
        }

        if (map.TryGetValue(unchecked((int)(skillHash >> 1)), out found))
        {
            return found;
        }

        if (parentSkillId != 0 && map.TryGetValue(unchecked((int)(parentSkillId >> 1)), out found))
        {
            return found;
        }

        return null;
    }
}
