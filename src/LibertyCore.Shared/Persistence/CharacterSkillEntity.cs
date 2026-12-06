namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Learned skill, rank, and active hotbar/variant assignment stored in character_skills.
/// </summary>
public sealed class CharacterSkillEntity
{
    public long Id { get; set; }

    public long CharacterId { get; set; }

    public int SkillId { get; set; }

    public int SkillLevel { get; set; }

    public int EquippedVariantId { get; set; } = 1;

    public int SlotIndex { get; set; } = -1;

    public int Flags { get; set; }

    public CharacterEntity? Character { get; set; }
}
