namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Static NPC / creature template stored in npc_templates.
/// </summary>
public sealed class NpcTemplateEntity
{
    public int NpcId { get; set; }

    public string NameKey { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public int Level { get; set; } = 1;

    public int MaxHp { get; set; } = 1000;

    public float MoveSpeed { get; set; } = 400.0f;

    public bool IsHostile { get; set; }

    public string RawPropertiesJson { get; set; } = "{}";
}
