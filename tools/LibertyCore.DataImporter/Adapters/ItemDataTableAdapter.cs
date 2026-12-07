using LibertyCore.Shared.Persistence;

namespace LibertyCore.DataImporter.Adapters;

/// <summary>
/// Maps exported Unreal item/equipment/weapon/armour DataTable JSON rows into item_templates.
/// </summary>
public sealed class ItemDataTableAdapter : IDataTableAdapter<ItemTemplateEntity>
{
    public string DatasetName => "Items";

    public bool MatchesFile(string filePath, string relativePath) =>
        !relativePath.Contains("skill", StringComparison.OrdinalIgnoreCase) &&
        !relativePath.Contains("effect", StringComparison.OrdinalIgnoreCase) &&
        (relativePath.Contains("item", StringComparison.OrdinalIgnoreCase) ||
         relativePath.Contains("equip", StringComparison.OrdinalIgnoreCase) ||
         relativePath.Contains("weapon", StringComparison.OrdinalIgnoreCase) ||
         relativePath.Contains("armor", StringComparison.OrdinalIgnoreCase) ||
         relativePath.Contains("armour", StringComparison.OrdinalIgnoreCase));

    public bool MatchesSignature(IReadOnlyList<UnrealDataTableRow> rows) =>
        UnrealDataTableReader.HasAnyProperty(rows, "ItemId", "ItemTemplateId", "EquipSlot", "EquipSlotType", "Grade");

    public ItemTemplateEntity? MapRow(UnrealDataTableRow row, LocalizationLookup? resolveText)
    {
        int itemId = UnrealDataTableReader.ResolveIntId(
            row.RowKey,
            row.Properties,
            "ItemId", "ItemTemplateId", "TemplateId", "Id", "ID");
        if (itemId <= 0)
        {
            return null;
        }

        string rowKey = string.IsNullOrWhiteSpace(row.RowKey) ? $"Item_{itemId}" : row.RowKey;
        (string nameKey, string displayName) = UnrealDataTableReader.ResolveNamePair(
            row.Properties,
            rowKey,
            rowKey,
            resolveText,
            "DisplayName", "ItemName", "UIName", "ItemUIName", "Name", "Title");

        string category = UnrealDataTableReader.Truncate(
            UnrealDataTableReader.StripEnumPrefix(
                UnrealDataTableReader.GetString(row.Properties, "Misc", "Category", "ItemCategory", "ItemType", "EquipType", "Type", "MainCategory")),
            64);
        string weaponType = UnrealDataTableReader.Truncate(
            UnrealDataTableReader.StripEnumPrefix(
                UnrealDataTableReader.GetString(row.Properties, string.Empty, "WeaponType", "SubCategory", "SubType", "ArmorType")),
            64);

        return new ItemTemplateEntity
        {
            ItemId = itemId,
            NameKey = nameKey,
            DisplayName = displayName,
            Category = category,
            EquipSlot = UnrealDataTableReader.GetNullableInt(row.Properties, "EquipSlot", "EquipSlotType", "SlotType"),
            ItemSlotIndex = UnrealDataTableReader.GetNullableInt(row.Properties, "ItemSlotIndex", "SlotIndex"),
            WeaponType = weaponType,
            Grade = UnrealDataTableReader.GetInt(row.Properties, 0, "Grade", "ItemGrade", "Rarity", "Tier", "Quality"),
            RawPropertiesJson = row.Properties.GetRawText()
        };
    }
}
