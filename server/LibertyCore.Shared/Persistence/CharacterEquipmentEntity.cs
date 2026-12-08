namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Equipped gear/weapon slot row stored in character_equipment.
/// </summary>
public sealed class CharacterEquipmentEntity
{
    public long Id { get; set; }

    public long CharacterId { get; set; }

    public int EquipSlot { get; set; }

    public int ItemTemplateId { get; set; }

    public long ItemGuid { get; set; }

    public int EnhancementLevel { get; set; }

    public CharacterEntity? Character { get; set; }
}
