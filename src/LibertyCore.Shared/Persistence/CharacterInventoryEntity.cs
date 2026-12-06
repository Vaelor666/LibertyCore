namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Bag/inventory item row stored in character_inventory.
/// </summary>
public sealed class CharacterInventoryEntity
{
    public long Id { get; set; }

    public long CharacterId { get; set; }

    public int BagSlot { get; set; }

    public int ItemTemplateId { get; set; }

    public int Quantity { get; set; } = 1;

    public long ItemGuid { get; set; }

    public DateTimeOffset AcquiredAt { get; set; }

    public CharacterEntity? Character { get; set; }
}
