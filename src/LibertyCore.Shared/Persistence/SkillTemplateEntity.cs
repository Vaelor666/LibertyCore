namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Static skill/ability definition stored in skill_templates.
/// </summary>
public sealed class SkillTemplateEntity
{
    public int SkillId { get; set; }

    public string NameKey { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string WeaponType { get; set; } = string.Empty;

    public int? SkillGroupId { get; set; }

    public int DefaultVariantId { get; set; } = 1;

    public int CooldownMs { get; set; }

    public int ManaCost { get; set; }

    public int RangeCm { get; set; }

    public string RawPropertiesJson { get; set; } = "{}";
}
