using System.Text.Json;
using System.Xml.Linq;
using LibertyCore.DataImporter.Adapters;
using LibertyCore.Shared.Persistence;

namespace LibertyCore.DataImporter;

/// <summary>
/// Parses Throne and Liberty ClientXml/SkillSet XML definitions (exported by FModel as .xml or .json)
/// into <see cref="SkillTemplateEntity"/> rows including combo chains and weapon metadata.
/// </summary>
public static class SkillSetXmlReader
{
    public static bool IsXmlDocumentFile(string filePath)
    {
        try
        {
            using FileStream fs = File.OpenRead(filePath);
            Span<byte> header = stackalloc byte[64];
            int read = fs.Read(header);
            if (read == 0)
            {
                return false;
            }

            int start = 0;
            // Skip UTF-8 BOM if present
            if (read >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF)
            {
                start = 3;
            }

            while (start < read && (header[start] == (byte)' ' || header[start] == (byte)'\t' || header[start] == (byte)'\r' || header[start] == (byte)'\n'))
            {
                start++;
            }

            return start < read && header[start] == (byte)'<';
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<SkillTemplateEntity> ReadSkillsFromXml(
        string filePath,
        LocalizationLookup? resolveText)
    {
        List<SkillTemplateEntity> skills = [];
        ReadSkillsSetsAndEffectsFromXml(filePath, resolveText, skills, [], []);
        return skills;
    }

    public static void ReadSkillsSetsAndEffectsFromXml(
        string filePath,
        LocalizationLookup? resolveText,
        List<SkillTemplateEntity> skillsOut,
        List<SkillSetEntity> skillSetsOut,
        List<SkillEffectEntity> skillEffectsOut)
    {
        XDocument doc = XDocument.Load(filePath);
        XElement? root = doc.Root;
        if (root is null || !root.Name.LocalName.Equals("hero_skill_set", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string setId = (string?)root.Attribute("id") ?? Path.GetFileNameWithoutExtension(filePath);
        int setGuid = ParseInt((string?)root.Attribute("guid"));
        int defenseComplexGuid = ParseInt((string?)root.Attribute("defense_complex_guid"));
        string weaponType = InferWeaponType(setId);

        foreach (XElement complex in root.Descendants("skill_complex"))
        {
            int guid = ParseInt((string?)complex.Attribute("guid"));
            if (guid <= 0)
            {
                continue;
            }

            string complexId = (string?)complex.Attribute("id") ?? $"{setId}_{guid}";
            bool isBasicAttack = string.Equals((string?)complex.Attribute("is_basic_attack"), "true", StringComparison.OrdinalIgnoreCase);
            bool isPolymorphOnly = string.Equals((string?)complex.Attribute("is_for_polymorphed_only"), "true", StringComparison.OrdinalIgnoreCase);
            string skillType = (string?)complex.Attribute("skill_type") ?? string.Empty;
            string slotAffinity = (string?)complex.Attribute("skill_slot_affinity") ?? string.Empty;
            int unlockLevel = Math.Max(1, ParseInt((string?)complex.Attribute("unlock_level"), 1));
            string description = (string?)complex.Attribute("description") ?? string.Empty;
            long wireSkillHash = unchecked((uint)guid * 2u);

            List<object> comboChain = [];
            List<(string State, string SkillKey, string NextState)> comboSteps = [];
            string? firstSkillKey = null;
            XElement? defaultBlock = complex.Descendants("default").FirstOrDefault();
            if (defaultBlock is not null)
            {
                foreach (XElement stateEl in defaultBlock.Elements())
                {
                    if (!stateEl.Name.LocalName.StartsWith("combo_state_", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string? skillKey =
                        (string?)stateEl.Element("complex")?.Attribute("default_skill_id") ??
                        (string?)stateEl.Element("simple")?.Attribute("skill_id") ??
                        (string?)stateEl.Element("transition")?.Element("use_skill")?.Attribute("skill_id");
                    string? nextState = (string?)stateEl.Element("transition")?.Element("use_skill")?.Attribute("next_combo_state");
                    if (!string.IsNullOrWhiteSpace(skillKey))
                    {
                        firstSkillKey ??= skillKey;
                        comboSteps.Add((stateEl.Name.LocalName, skillKey, nextState ?? string.Empty));
                        comboChain.Add(new
                        {
                            state = stateEl.Name.LocalName,
                            skill_id = skillKey,
                            next_state = nextState ?? string.Empty
                        });
                    }
                }
            }

            if (comboSteps.Count == 0)
            {
                comboSteps.Add(("combo_state_default", complexId, string.Empty));
            }

            for (int stepIdx = 0; stepIdx < comboSteps.Count; stepIdx++)
            {
                string nextKey = stepIdx + 1 < comboSteps.Count ? comboSteps[stepIdx + 1].SkillKey : comboSteps[0].SkillKey;
                long rowId = ((long)guid << 8) | (uint)(stepIdx & 0xFF);
                skillSetsOut.Add(new SkillSetEntity
                {
                    Id = rowId,
                    SkillSetGuid = setGuid,
                    SkillSetId = UnrealDataTableReader.Truncate(setId, 128),
                    WeaponCategory = UnrealDataTableReader.Truncate(weaponType, 64),
                    DefenseComplexGuid = defenseComplexGuid,
                    ComplexGuid = guid,
                    WireSkillHash = wireSkillHash,
                    SkillIdKey = UnrealDataTableReader.Truncate(comboSteps[stepIdx].SkillKey, 128),
                    IsBasicAttack = isBasicAttack,
                    ComboStep = stepIdx,
                    NextSkillId = UnrealDataTableReader.Truncate(nextKey, 128),
                    SlotAffinity = UnrealDataTableReader.Truncate(slotAffinity, 64),
                    UnlockLevel = unlockLevel
                });
            }

            string lookupKey = firstSkillKey ?? complexId;
            string? localized =
                resolveText?.Invoke(lookupKey) ??
                resolveText?.Invoke($"{lookupKey}_UIName") ??
                resolveText?.Invoke($"{lookupKey}_Name") ??
                resolveText?.Invoke(complexId);

            string displayName = !string.IsNullOrWhiteSpace(localized)
                ? localized
                : (!string.IsNullOrWhiteSpace(firstSkillKey) ? firstSkillKey : complexId);

            int defaultRangeCm = InferDefaultRangeCm(weaponType, isBasicAttack);
            int defaultCooldownMs = isBasicAttack ? 600 : (skillType.Equals("kPassiveSkill", StringComparison.OrdinalIgnoreCase) ? 0 : 8000);
            int defaultManaCost = isBasicAttack || skillType.Equals("kPassiveSkill", StringComparison.OrdinalIgnoreCase) ? 0 : 20;

            string rawJson = JsonSerializer.Serialize(new
            {
                Source = "FModelSkillSetXml",
                SkillSetId = setId,
                SkillSetGuid = setGuid,
                DefenseComplexGuid = defenseComplexGuid,
                ComplexGuid = guid,
                WireSkillHash = (uint)wireSkillHash,
                ComplexId = complexId,
                IsBasicAttack = isBasicAttack,
                IsPolymorphOnly = isPolymorphOnly,
                SkillType = skillType,
                SlotAffinity = slotAffinity,
                UnlockLevel = unlockLevel,
                Description = description,
                ComboChain = comboChain
            });

            var entity = new SkillTemplateEntity
            {
                SkillId = guid,
                NameKey = UnrealDataTableReader.Truncate(complexId, 128),
                DisplayName = UnrealDataTableReader.Truncate(displayName, 256),
                WeaponType = UnrealDataTableReader.Truncate(weaponType, 64),
                SkillGroupId = setGuid > 0 ? setGuid : null,
                DefaultVariantId = 1,
                CooldownMs = defaultCooldownMs,
                ManaCost = defaultManaCost,
                RangeCm = defaultRangeCm,
                RawPropertiesJson = rawJson
            };

            skillsOut.Add(entity);
            skillEffectsOut.Add(BuildEffectForTemplate(entity, isBasicAttack, slotAffinity));
        }
    }

    public static SkillEffectEntity BuildEffectForTemplate(
        SkillTemplateEntity skill,
        bool isBasicAttack = false,
        string slotAffinity = "")
    {
        string key = $"{skill.NameKey} {skill.DisplayName} {slotAffinity}";
        string effectType = "damage";
        string targetType = "single_enemy";
        float damageMultiplier = isBasicAttack ? 1.0f : 1.5f;
        int dashDistanceCm = 0;
        int stopOffsetCm = 180;
        int staminaCost = 0;
        int maxRangeCm = skill.RangeCm > 0 ? skill.RangeCm : InferDefaultRangeCm(skill.WeaponType, isBasicAttack);

        if (slotAffinity.Equals("kDefenseAction", StringComparison.OrdinalIgnoreCase) ||
            key.Contains("CounterMove", StringComparison.OrdinalIgnoreCase) ||
            key.Contains("Defense", StringComparison.OrdinalIgnoreCase) ||
            key.Contains("Block", StringComparison.OrdinalIgnoreCase) ||
            skill.SkillId == 1936926228 || skill.SkillId == 1926432504 || skill.SkillId == 963216252)
        {
            effectType = "block";
            targetType = "self";
            damageMultiplier = 0.0f;
            staminaCost = 60;
            maxRangeCm = 0;
        }
        else if (key.Contains("DashAttack", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Precision Dash", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("BlinkStrike", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("ShadowStrike", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Charge", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Dash", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Leap", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Rush", StringComparison.OrdinalIgnoreCase) ||
                 skill.SkillId == 1911937964 || skill.SkillId == 1898294348 || skill.SkillId == 949147174)
        {
            effectType = "dash";
            targetType = "single_enemy";
            damageMultiplier = 1.4f;
            dashDistanceCm = Math.Max(1050, maxRangeCm);
            stopOffsetCm = 180;
            maxRangeCm = Math.Max(1450, dashDistanceCm);
        }
        else if (key.Contains("Stun", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Bind", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Sleep", StringComparison.OrdinalIgnoreCase))
        {
            effectType = "stun";
            damageMultiplier = 1.25f;
        }
        else if (key.Contains("Knockback", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Push", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Launch", StringComparison.OrdinalIgnoreCase))
        {
            effectType = "knockback";
            damageMultiplier = 1.3f;
        }
        else if (key.Contains("Heal", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Recovery", StringComparison.OrdinalIgnoreCase))
        {
            effectType = "heal";
            targetType = "self";
            damageMultiplier = 0.0f;
        }
        else if (key.Contains("Passive", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Buff", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Enchant", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Aura", StringComparison.OrdinalIgnoreCase))
        {
            effectType = "buff";
            targetType = "self";
            damageMultiplier = 0.0f;
        }
        else if (key.Contains("Area", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("AoE", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Whirlwind", StringComparison.OrdinalIgnoreCase) ||
                 key.Contains("Tornado", StringComparison.OrdinalIgnoreCase))
        {
            targetType = "area";
            damageMultiplier = 1.35f;
        }

        return new SkillEffectEntity
        {
            Id = skill.SkillId,
            SkillId = skill.SkillId,
            EffectType = effectType,
            TargetType = targetType,
            DamageMultiplier = damageMultiplier,
            DashDistanceCm = dashDistanceCm,
            StopOffsetCm = stopOffsetCm,
            MpCost = skill.ManaCost,
            StaminaCost = staminaCost,
            CooldownMs = skill.CooldownMs > 0 ? skill.CooldownMs : (isBasicAttack ? 400 : 1500),
            CastTimeMs = 0,
            GlobalCooldownMs = isBasicAttack ? 350 : 400,
            MinRangeCm = 0,
            MaxRangeCm = maxRangeCm,
            RawPropertiesJson = skill.RawPropertiesJson
        };
    }

    private static int ParseInt(string? raw, int fallback = 0) =>
        int.TryParse(raw, out int val) ? val : fallback;

    private static string InferWeaponType(string setId)
    {
        if (setId.Contains("Sword2h", StringComparison.OrdinalIgnoreCase) || setId.Contains("_SW2", StringComparison.OrdinalIgnoreCase))
            return "Greatsword";
        if (setId.Contains("Crossbow", StringComparison.OrdinalIgnoreCase) || setId.Contains("_CR", StringComparison.OrdinalIgnoreCase))
            return "Crossbow";
        if (setId.Contains("Bow", StringComparison.OrdinalIgnoreCase) || setId.Contains("_BO", StringComparison.OrdinalIgnoreCase))
            return "Longbow";
        if (setId.Contains("Dagger", StringComparison.OrdinalIgnoreCase) || setId.Contains("_DA", StringComparison.OrdinalIgnoreCase))
            return "Dagger";
        if (setId.Contains("Sword", StringComparison.OrdinalIgnoreCase) || setId.Contains("_SW", StringComparison.OrdinalIgnoreCase))
            return "Sword";
        if (setId.Contains("Staff", StringComparison.OrdinalIgnoreCase) || setId.Contains("_ST", StringComparison.OrdinalIgnoreCase))
            return "Staff";
        if (setId.Contains("Wand", StringComparison.OrdinalIgnoreCase) || setId.Contains("_WA", StringComparison.OrdinalIgnoreCase))
            return "Wand";
        if (setId.Contains("Spear", StringComparison.OrdinalIgnoreCase) || setId.Contains("_SP", StringComparison.OrdinalIgnoreCase))
            return "Spear";
        if (setId.Contains("Orb", StringComparison.OrdinalIgnoreCase) || setId.Contains("_ORB", StringComparison.OrdinalIgnoreCase))
            return "Orb";
        if (setId.Contains("Gauntlet", StringComparison.OrdinalIgnoreCase) || setId.Contains("_GT", StringComparison.OrdinalIgnoreCase))
            return "Gauntlet";
        if (setId.Contains("Polymorph", StringComparison.OrdinalIgnoreCase) || setId.StartsWith("CP_", StringComparison.OrdinalIgnoreCase) || setId.StartsWith("WDP_", StringComparison.OrdinalIgnoreCase))
            return "Polymorph";
        return string.Empty;
    }

    private static int InferDefaultRangeCm(string weaponType, bool isBasicAttack) => weaponType switch
    {
        "Longbow" or "Staff" => 1800,
        "Crossbow" or "Wand" or "Orb" => 1500,
        _ => isBasicAttack ? 300 : 400
    };
}
