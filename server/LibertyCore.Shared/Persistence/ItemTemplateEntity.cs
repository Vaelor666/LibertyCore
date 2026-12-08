namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Static item/weapon/armour definition stored in item_templates.
/// </summary>
public sealed class ItemTemplateEntity
{
    public int ItemId { get; set; }

    public string NameKey { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string Category { get; set; } = "Unknown";

    public int? EquipSlot { get; set; }

    public int? ItemSlotIndex { get; set; }

    public string WeaponType { get; set; } = string.Empty;

    public int Grade { get; set; }

    public string RawPropertiesJson { get; set; } = "{}";
}
