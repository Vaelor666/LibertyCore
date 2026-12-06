namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Static quest/codex definition stored in quest_templates.
/// </summary>
public sealed class QuestTemplateEntity
{
    public int QuestId { get; set; }

    public string NameKey { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string Chapter { get; set; } = string.Empty;

    public string ObjectivesJson { get; set; } = "[]";

    public string RewardsJson { get; set; } = "[]";
}
