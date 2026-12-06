namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Relational combo-chain &amp; weapon-set row imported from FModel <c>ClientXml/SkillSet</c> exports
/// into PostgreSQL <c>skill_sets</c>.
/// </summary>
public sealed class SkillSetEntity
{
    public long Id { get; set; }

    public int SkillSetGuid { get; set; }

    public string SkillSetId { get; set; } = string.Empty;

    public string WeaponCategory { get; set; } = string.Empty;

    public int DefenseComplexGuid { get; set; }

    public int ComplexGuid { get; set; }

    public long WireSkillHash { get; set; }

    public string SkillIdKey { get; set; } = string.Empty;

    public bool IsBasicAttack { get; set; }

    public int ComboStep { get; set; }

    public string NextSkillId { get; set; } = string.Empty;

    public string SlotAffinity { get; set; } = string.Empty;

    public int UnlockLevel { get; set; } = 1;
}
