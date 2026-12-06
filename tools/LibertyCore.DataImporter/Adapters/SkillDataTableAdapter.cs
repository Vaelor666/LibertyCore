using LibertyCore.Shared.Persistence;

namespace LibertyCore.DataImporter.Adapters;

/// <summary>
/// Maps exported Unreal skill/ability DataTable JSON rows into skill_templates.
/// </summary>
public sealed class SkillDataTableAdapter : IDataTableAdapter<SkillTemplateEntity>
{
    public string DatasetName => "Skills";

    public bool MatchesFile(string filePath, string relativePath) =>
        relativePath.Contains("skill", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("ability", StringComparison.OrdinalIgnoreCase);

    public bool MatchesSignature(IReadOnlyList<UnrealDataTableRow> rows) =>
        UnrealDataTableReader.HasAnyProperty(rows, "SkillId", "AbilityId", "CooldownMs", "ReuseTimeMs", "ManaCost", "MpCost", "CoolTime", "CostMp");

    public SkillTemplateEntity? MapRow(UnrealDataTableRow row, LocalizationLookup? resolveText)
    {
        int skillId = UnrealDataTableReader.ResolveIntId(
            row.RowKey,
            row.Properties,
            "SkillId", "AbilityId", "TemplateId", "Id", "ID");
        if (skillId <= 0)
        {
            return null;
        }

        string rowKey = string.IsNullOrWhiteSpace(row.RowKey) ? $"Skill_{skillId}" : row.RowKey;
        (string nameKey, string displayName) = UnrealDataTableReader.ResolveNamePair(
            row.Properties,
            rowKey,
            rowKey,
            resolveText,
            "DisplayName", "SkillName", "UIName", "SkillUIName", "Name", "Title");

        string weaponType = UnrealDataTableReader.Truncate(
            UnrealDataTableReader.StripEnumPrefix(
                UnrealDataTableReader.GetString(row.Properties, string.Empty, "WeaponType", "RequiredWeapon", "EquipWeaponType", "WeaponCategory", "Category")),
            64);

        int cooldownMs = UnrealDataTableReader.GetInt(row.Properties, -1, "CooldownMs", "ReuseTimeMs", "CoolTimeMs");
        if (cooldownMs < 0)
        {
            float cooldownSec = UnrealDataTableReader.GetFloat(row.Properties, 0.0f, "Cooldown", "CoolTime", "CooldownTime", "ReuseTime");
            cooldownMs = cooldownSec > 0.0f && cooldownSec <= 300.0f
                ? (int)MathF.Round(cooldownSec * 1000.0f)
                : (int)MathF.Round(Math.Max(0.0f, cooldownSec));
        }

        int manaCost = Math.Max(0, UnrealDataTableReader.GetInt(row.Properties, 0, "ManaCost", "MpCost", "CostMp", "ConsumeMp", "UseMp", "Mana"));
        int rangeCm = Math.Max(0, UnrealDataTableReader.GetInt(row.Properties, 0, "RangeCm", "Range", "CastRange", "AttackRange", "SkillRange", "MaxRange", "Distance"));

        return new SkillTemplateEntity
        {
            SkillId = skillId,
            NameKey = nameKey,
            DisplayName = displayName,
            WeaponType = weaponType,
            SkillGroupId = UnrealDataTableReader.GetNullableInt(row.Properties, "SkillGroupId", "GroupId", "MasteryGroupId"),
            DefaultVariantId = Math.Max(1, UnrealDataTableReader.GetInt(row.Properties, 1, "DefaultVariantId", "VariantId")),
            CooldownMs = Math.Max(0, cooldownMs),
            ManaCost = manaCost,
            RangeCm = rangeCm,
            RawPropertiesJson = row.Properties.GetRawText()
        };
    }
}
