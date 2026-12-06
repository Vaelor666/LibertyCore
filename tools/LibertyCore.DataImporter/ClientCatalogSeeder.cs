using System.Text.Json;
using LibertyCore.Shared.Persistence;

namespace LibertyCore.DataImporter;

/// <summary>
/// Derives template catalog rows (items, skills, quests, NPCs) from extracted English Locres/StringTable keys
/// and datatables_raw_index.json NameMap row keys when a build-matched .usmap is not yet present.
/// Always preserves explicitly imported rows from DataTables (such as data/raw/ verified starter rows).
/// </summary>
public static class ClientCatalogSeeder
{
    public static void PopulateFromLocalizationAndRawIndex(
        IReadOnlyDictionary<string, LocalizationStringEntity> localizationEntities,
        string? rawIndexJsonPath,
        Dictionary<int, ItemTemplateEntity> items,
        Dictionary<int, SkillTemplateEntity> skills,
        Dictionary<int, QuestTemplateEntity> quests,
        Dictionary<int, NpcTemplateEntity> npcs)
    {
        var itemKeysSeen = new HashSet<string>(items.Values.Select(x => x.NameKey), StringComparer.OrdinalIgnoreCase);
        var skillKeysSeen = new HashSet<string>(skills.Values.Select(x => x.NameKey), StringComparer.OrdinalIgnoreCase);
        var questKeysSeen = new HashSet<string>(quests.Values.Select(x => x.NameKey), StringComparer.OrdinalIgnoreCase);
        var npcKeysSeen = new HashSet<string>(npcs.Values.Select(x => x.NameKey), StringComparer.OrdinalIgnoreCase);
        npcKeysSeen.Add("Player_Default");

        var byShortKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (LocalizationStringEntity entry in localizationEntities.Values)
        {
            int sep = entry.StringKey.IndexOf("::", StringComparison.Ordinal);
            if (sep > 0)
            {
                string shortKey = entry.StringKey[(sep + 2)..];
                byShortKey.TryAdd(shortKey, entry.EnText);
            }
        }

        // 1. Seed directly from structured client Locres namespaces (TLItemLooks*, TLSkillPcLooks*, TLCodex/TLQuest*, TLNpc*).
        foreach (LocalizationStringEntity entry in localizationEntities.Values)
        {
            int sep = entry.StringKey.IndexOf("::", StringComparison.Ordinal);
            if (sep <= 0)
            {
                continue;
            }

            string ns = entry.StringKey[..sep];
            string key = entry.StringKey[(sep + 2)..];
            string text = entry.EnText.Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if ((ns.Equals("TLItemLooks_Equip", StringComparison.OrdinalIgnoreCase) ||
                 ns.Equals("TLItemLooks", StringComparison.OrdinalIgnoreCase) ||
                 ns.Equals("TLItemLooks_Live", StringComparison.OrdinalIgnoreCase)) &&
                key.EndsWith("_UIName", StringComparison.OrdinalIgnoreCase))
            {
                string rawNameKey = key[..^"_UIName".Length];
                string nameKey = UnrealDataTableReader.Truncate(rawNameKey, 128);
                if (!itemKeysSeen.Add(nameKey))
                {
                    continue;
                }

                int id = UnrealDataTableReader.ResolveIntId(rawNameKey, default);
                if (items.ContainsKey(id))
                {
                    continue;
                }

                (string category, string weaponType) = InferItemCategoryAndWeapon(rawNameKey);
                items[id] = new ItemTemplateEntity
                {
                    ItemId = id,
                    NameKey = nameKey,
                    DisplayName = UnrealDataTableReader.Truncate(text, 256),
                    Category = category,
                    EquipSlot = null,
                    ItemSlotIndex = null,
                    WeaponType = weaponType,
                    Grade = InferItemGrade(rawNameKey),
                    RawPropertiesJson = JsonSerializer.Serialize(new { Source = "Locres", Namespace = ns, LocKey = entry.StringKey })
                };
            }
            else if (ns.StartsWith("TLSkillPcLooks_", StringComparison.OrdinalIgnoreCase) ||
                     ns.Equals("TLPassiveSkillLooks", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryTrimSuffix(key, out string rawNameKey, "_UIName", "_Name", "_SkillName"))
                {
                    continue;
                }

                string nameKey = UnrealDataTableReader.Truncate(rawNameKey, 128);
                if (!skillKeysSeen.Add(nameKey))
                {
                    continue;
                }

                int id = UnrealDataTableReader.ResolveIntId(rawNameKey, default);
                if (skills.ContainsKey(id))
                {
                    continue;
                }

                string weaponType = InferSkillWeaponType(ns, rawNameKey);
                skills[id] = new SkillTemplateEntity
                {
                    SkillId = id,
                    NameKey = nameKey,
                    DisplayName = UnrealDataTableReader.Truncate(text, 256),
                    WeaponType = weaponType,
                    DefaultVariantId = 1,
                    RawPropertiesJson = JsonSerializer.Serialize(new { Source = "Locres", Namespace = ns, LocKey = entry.StringKey })
                };
            }
            else if ((ns.Equals("TLCodexCodeLooks", StringComparison.OrdinalIgnoreCase) ||
                      ns.Equals("TLCodexCodeLooks_TimeSpace", StringComparison.OrdinalIgnoreCase) ||
                      ns.Equals("TLQuestLooks", StringComparison.OrdinalIgnoreCase)) &&
                     TryTrimSuffix(key, out string rawQuestKey, "_TitleText", "_Quest_Title", "_Title"))
            {
                string nameKey = UnrealDataTableReader.Truncate(rawQuestKey, 128);
                if (!questKeysSeen.Add(nameKey))
                {
                    continue;
                }

                int id = UnrealDataTableReader.ResolveIntId(rawQuestKey, default);
                if (quests.ContainsKey(id))
                {
                    continue;
                }

                string chapter = rawQuestKey.StartsWith("CC_Adventure", StringComparison.OrdinalIgnoreCase)
                    ? "Adventure Codex"
                    : rawQuestKey.StartsWith("CC_Exploration", StringComparison.OrdinalIgnoreCase)
                        ? "Exploration Codex"
                        : ns.Contains("Quest", StringComparison.OrdinalIgnoreCase)
                            ? "Dungeon / World Quest"
                            : "Codex";

                quests[id] = new QuestTemplateEntity
                {
                    QuestId = id,
                    NameKey = nameKey,
                    DisplayName = UnrealDataTableReader.Truncate(text, 256),
                    Chapter = chapter,
                    ObjectivesJson = "[]",
                    RewardsJson = "[]"
                };
            }
            else if (ns.StartsWith("TLNpc", StringComparison.OrdinalIgnoreCase) &&
                     TryTrimSuffix(key, out string rawNpcKey, "_NpcName", "_UIName"))
            {
                string nameKey = UnrealDataTableReader.Truncate(rawNpcKey, 128);
                if (!npcKeysSeen.Add(nameKey))
                {
                    continue;
                }

                int id = UnrealDataTableReader.ResolveIntId(rawNpcKey, default);
                if (id == 1 || npcs.ContainsKey(id))
                {
                    continue;
                }

                bool isHostile = rawNpcKey.Contains("_M_", StringComparison.OrdinalIgnoreCase) ||
                                 rawNpcKey.Contains("Boss", StringComparison.OrdinalIgnoreCase) ||
                                 rawNpcKey.Contains("Monster", StringComparison.OrdinalIgnoreCase);

                npcs[id] = new NpcTemplateEntity
                {
                    NpcId = id,
                    NameKey = nameKey,
                    DisplayName = UnrealDataTableReader.Truncate(text, 256),
                    Level = 1,
                    MaxHp = 1000,
                    MoveSpeed = 400.0f,
                    IsHostile = isHostile,
                    RawPropertiesJson = JsonSerializer.Serialize(new { Source = "Locres", Namespace = ns, LocKey = entry.StringKey })
                };
            }
        }

        // 2. Also scan datatables_raw_index.json NameMap row keys for core TLItem/TLSkill/TLCodex/TLNpc tables.
        if (string.IsNullOrWhiteSpace(rawIndexJsonPath) || !File.Exists(rawIndexJsonPath))
        {
            return;
        }

        try
        {
            using FileStream stream = File.OpenRead(rawIndexJsonPath);
            using JsonDocument doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (JsonElement tableEl in doc.RootElement.EnumerateArray())
            {
                string assetPath = UnrealDataTableReader.GetString(tableEl, string.Empty, "AssetPath");
                string rowStruct = UnrealDataTableReader.GetString(tableEl, string.Empty, "RowStruct");
                if (!tableEl.TryGetProperty("RowKeys", out JsonElement rowKeysEl) || rowKeysEl.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                string tableName = Path.GetFileNameWithoutExtension(assetPath);
                bool isItemTable = tableName.Contains("ItemLooks", StringComparison.OrdinalIgnoreCase) ||
                                   tableName.Equals("TLItem", StringComparison.OrdinalIgnoreCase);
                bool isSkillTable = tableName.Contains("SkillPcLooks", StringComparison.OrdinalIgnoreCase) ||
                                    tableName.Contains("PassiveSkillLooks", StringComparison.OrdinalIgnoreCase);
                bool isQuestTable = tableName.Contains("CodexCodeLooks", StringComparison.OrdinalIgnoreCase) ||
                                    tableName.Contains("QuestLooks", StringComparison.OrdinalIgnoreCase);
                bool isNpcTable = tableName.StartsWith("TLNpc_", StringComparison.OrdinalIgnoreCase) ||
                                  tableName.Equals("TLNpcRace", StringComparison.OrdinalIgnoreCase);

                if (!isItemTable && !isSkillTable && !isQuestTable && !isNpcTable)
                {
                    continue;
                }

                foreach (JsonElement keyEl in rowKeysEl.EnumerateArray())
                {
                    string? rawKey = keyEl.GetString();
                    if (string.IsNullOrWhiteSpace(rawKey))
                    {
                        continue;
                    }

                    string nameKey = UnrealDataTableReader.Truncate(rawKey, 128);
                    if (isItemTable && itemKeysSeen.Add(nameKey))
                    {
                        int id = UnrealDataTableReader.ResolveIntId(rawKey, default);
                        if (!items.ContainsKey(id))
                        {
                            string resolved = ResolveAnyText(byShortKey, rawKey, "_UIName", "_Name") ?? nameKey;
                            (string category, string weaponType) = InferItemCategoryAndWeapon(rawKey);
                            items[id] = new ItemTemplateEntity
                            {
                                ItemId = id,
                                NameKey = nameKey,
                                DisplayName = UnrealDataTableReader.Truncate(resolved, 256),
                                Category = category,
                                WeaponType = weaponType,
                                Grade = InferItemGrade(rawKey),
                                RawPropertiesJson = JsonSerializer.Serialize(new { Source = "RawDataTableIndex", Table = tableName, RowStruct = rowStruct })
                            };
                        }
                    }
                    else if (isSkillTable && skillKeysSeen.Add(nameKey))
                    {
                        int id = UnrealDataTableReader.ResolveIntId(rawKey, default);
                        if (!skills.ContainsKey(id))
                        {
                            string resolved = ResolveAnyText(byShortKey, rawKey, "_UIName", "_Name", "_SkillName") ?? nameKey;
                            skills[id] = new SkillTemplateEntity
                            {
                                SkillId = id,
                                NameKey = nameKey,
                                DisplayName = UnrealDataTableReader.Truncate(resolved, 256),
                                WeaponType = InferSkillWeaponType(tableName, rawKey),
                                DefaultVariantId = 1,
                                RawPropertiesJson = JsonSerializer.Serialize(new { Source = "RawDataTableIndex", Table = tableName, RowStruct = rowStruct })
                            };
                        }
                    }
                    else if (isQuestTable && questKeysSeen.Add(nameKey))
                    {
                        int id = UnrealDataTableReader.ResolveIntId(rawKey, default);
                        if (!quests.ContainsKey(id))
                        {
                            string resolved = ResolveAnyText(byShortKey, rawKey, "_TitleText", "_Quest_Title", "_Title") ?? nameKey;
                            quests[id] = new QuestTemplateEntity
                            {
                                QuestId = id,
                                NameKey = nameKey,
                                DisplayName = UnrealDataTableReader.Truncate(resolved, 256),
                                Chapter = "Codex / Quest",
                                ObjectivesJson = "[]",
                                RewardsJson = "[]"
                            };
                        }
                    }
                    else if (isNpcTable && npcKeysSeen.Add(nameKey))
                    {
                        int id = UnrealDataTableReader.ResolveIntId(rawKey, default);
                        if (id != 1 && !npcs.ContainsKey(id))
                        {
                            string resolved = ResolveAnyText(byShortKey, rawKey, "_NpcName", "_UIName", "_Name") ?? nameKey;
                            npcs[id] = new NpcTemplateEntity
                            {
                                NpcId = id,
                                NameKey = nameKey,
                                DisplayName = UnrealDataTableReader.Truncate(resolved, 256),
                                Level = 1,
                                MaxHp = 1000,
                                MoveSpeed = 400.0f,
                                IsHostile = rawKey.Contains("_M_", StringComparison.OrdinalIgnoreCase),
                                RawPropertiesJson = JsonSerializer.Serialize(new { Source = "RawDataTableIndex", Table = tableName, RowStruct = rowStruct })
                            };
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            Console.WriteLine($"  [CatalogSeeder] Skipped raw index '{rawIndexJsonPath}': {ex.Message}");
        }
    }

    private static string? ResolveAnyText(IReadOnlyDictionary<string, string> byShortKey, string baseKey, params string[] suffixes)
    {
        foreach (string suffix in suffixes)
        {
            if (byShortKey.TryGetValue(baseKey + suffix, out string? value))
            {
                return value;
            }
        }

        return byShortKey.TryGetValue(baseKey, out string? direct) ? direct : null;
    }

    private static bool TryTrimSuffix(string key, out string trimmed, params string[] suffixes)
    {
        foreach (string suffix in suffixes)
        {
            if (key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && key.Length > suffix.Length)
            {
                trimmed = key[..^suffix.Length];
                return true;
            }
        }

        trimmed = string.Empty;
        return false;
    }

    private static (string Category, string WeaponType) InferItemCategoryAndWeapon(string key)
    {
        string lower = key.ToLowerInvariant();
        if (lower.Contains("blueprint"))
        {
            return ("Lithograph", string.Empty);
        }

        if (lower.StartsWith("head_") || lower.StartsWith("chest_") || lower.StartsWith("hands_") ||
            lower.StartsWith("legs_") || lower.StartsWith("feet_") || lower.StartsWith("cloak_"))
        {
            return ("Armor", string.Empty);
        }

        if (lower.StartsWith("ring_") || lower.StartsWith("necklace_") || lower.StartsWith("bracelet_") || lower.StartsWith("belt_"))
        {
            return ("Accessory", string.Empty);
        }

        if (lower.Contains("sword2h") || lower.Contains("_gs_") || lower.Contains("greatsword"))
        {
            return ("Weapon", "Greatsword");
        }

        if (lower.Contains("crossbow") || lower.Contains("_cb_"))
        {
            return ("Weapon", "Crossbow");
        }

        if (lower.Contains("dagger") || lower.Contains("_dg_"))
        {
            return ("Weapon", "Dagger");
        }

        if (lower.Contains("staff") || lower.Contains("_st_"))
        {
            return ("Weapon", "Staff");
        }

        if (lower.Contains("spear") || lower.Contains("_sp_"))
        {
            return ("Weapon", "Spear");
        }

        if (lower.Contains("bow") || lower.Contains("_lb_"))
        {
            return ("Weapon", "Longbow");
        }

        if (lower.Contains("sword") || lower.Contains("_sw_"))
        {
            return ("Weapon", "Sword");
        }

        if (lower.Contains("wand") || lower.Contains("_wd_"))
        {
            return ("Weapon", "Wand");
        }

        if (lower.Contains("orb"))
        {
            return ("Weapon", "Orb");
        }

        return ("Item", string.Empty);
    }

    private static int InferItemGrade(string key)
    {
        if (key.Contains("_aaa_", StringComparison.OrdinalIgnoreCase))
        {
            return 5;
        }

        if (key.Contains("_aa_", StringComparison.OrdinalIgnoreCase))
        {
            return 4;
        }

        if (key.Contains("_a_", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        if (key.Contains("_b_", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return 1;
    }

    private static string InferSkillWeaponType(string sourceName, string key)
    {
        if (sourceName.Contains("Sword2h", StringComparison.OrdinalIgnoreCase) || key.Contains("_SW2_", StringComparison.OrdinalIgnoreCase))
        {
            return "Greatsword";
        }

        if (sourceName.Contains("Crossbow", StringComparison.OrdinalIgnoreCase) || key.Contains("_CB_", StringComparison.OrdinalIgnoreCase))
        {
            return "Crossbow";
        }

        if (sourceName.Contains("Dagger", StringComparison.OrdinalIgnoreCase) || key.Contains("_DG_", StringComparison.OrdinalIgnoreCase))
        {
            return "Dagger";
        }

        if (sourceName.Contains("Spear", StringComparison.OrdinalIgnoreCase) || key.Contains("_SP_", StringComparison.OrdinalIgnoreCase))
        {
            return "Spear";
        }

        if (sourceName.Contains("Staff", StringComparison.OrdinalIgnoreCase) || key.Contains("_ST_", StringComparison.OrdinalIgnoreCase))
        {
            return "Staff";
        }

        if (sourceName.Contains("Bow", StringComparison.OrdinalIgnoreCase) || key.Contains("_LB_", StringComparison.OrdinalIgnoreCase))
        {
            return "Longbow";
        }

        if (sourceName.Contains("Sword", StringComparison.OrdinalIgnoreCase) || key.Contains("_SW_", StringComparison.OrdinalIgnoreCase))
        {
            return "Sword";
        }

        return sourceName.Contains("Passive", StringComparison.OrdinalIgnoreCase) ? "Passive" : "General";
    }
}
