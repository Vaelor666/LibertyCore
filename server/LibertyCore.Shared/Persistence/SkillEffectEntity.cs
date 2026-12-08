namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Data-driven skill execution &amp; movement/effect row imported from FModel SkillSet XML / DataTable exports
/// into PostgreSQL <c>skill_effects</c>.
/// </summary>
public sealed class SkillEffectEntity
{
    public long Id { get; set; }

    public int SkillId { get; set; }

    public string EffectType { get; set; } = "damage";

    public string TargetType { get; set; } = "single_enemy";

    public float DamageMultiplier { get; set; } = 1.0f;

    public int DashDistanceCm { get; set; }

    public int StopOffsetCm { get; set; } = 180;

    public int MpCost { get; set; }

    public int StaminaCost { get; set; }

    public int CooldownMs { get; set; } = 1000;

    public int CastTimeMs { get; set; }

    public int GlobalCooldownMs { get; set; } = 400;

    public int MinRangeCm { get; set; }

    public int MaxRangeCm { get; set; } = 350;

    public string RawPropertiesJson { get; set; } = "{}";
}
