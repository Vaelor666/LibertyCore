using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LibertyCore.DataImporter;

/// <summary>
/// Parsed row extracted from an exported Unreal DataTable or StringTable JSON file.
/// </summary>
public readonly record struct UnrealDataTableRow(
    string RowKey,
    JsonElement Properties,
    string? DirectText = null,
    string? DirectShortKey = null);

/// <summary>
/// Normalizes FModel/CUE4Parse, UE4SS, and raw DataTable JSON exports into uniform row pairs,
/// with helpers for FText objects, numeric IDs, and Unreal FVector coordinates.
/// </summary>
public static partial class UnrealDataTableReader
{
    [GeneratedRegex(@"X=([-+\d.eE]+)\s+Y=([-+\d.eE]+)\s+Z=([-+\d.eE]+)", RegexOptions.IgnoreCase)]
    private static partial Regex UnrealVectorStringRegex();

    [GeneratedRegex(@"(\d+)$")]
    private static partial Regex TrailingDigitsRegex();

    public static IReadOnlyList<UnrealDataTableRow> ReadRows(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        using JsonDocument doc = JsonDocument.Parse(stream, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });

        List<UnrealDataTableRow> rows = [];
        JsonElement root = doc.RootElement;

        switch (root.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (JsonElement element in root.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    // CUE4Parse/FModel single DataTable / CompositeDataTable / TLJsonDataTable asset export
                    if (TryGetProperty(element, out JsonElement nestedRows, "Rows") &&
                        nestedRows.ValueKind == JsonValueKind.Object)
                    {
                        ReadRowObjectMap(nestedRows, rows);
                        continue;
                    }

                    // CUE4Parse/FModel StringTable asset export: [{ "Type": "StringTable", "StringTable": { "TableNamespace": "...", "KeysToEntries": { ... } } }]
                    if (TryReadStringTableObject(element, rows))
                    {
                        continue;
                    }

                    // Throne and Liberty TLJsonDataTable: unwrap embedded JSON string payload if present; skip metadata-only stubs cleanly.
                    string assetType = GetString(element, string.Empty, "Type");
                    if (assetType.Equals("TLJsonDataTable", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TryGetProperty(element, out JsonElement tljProps, "Properties") &&
                            tljProps.ValueKind == JsonValueKind.Object)
                        {
                            TryReadEmbeddedJsonTable(tljProps, rows);
                        }

                        continue;
                    }

                    // Skip non-DataTable UE asset metadata objects (CurveFloat, Function, BodySetup, BlueprintGeneratedClass, TLEnumTextData).
                    if (assetType.Equals("CurveFloat", StringComparison.OrdinalIgnoreCase) ||
                        assetType.Equals("Function", StringComparison.OrdinalIgnoreCase) ||
                        assetType.Equals("BodySetup", StringComparison.OrdinalIgnoreCase) ||
                        assetType.Equals("BlueprintGeneratedClass", StringComparison.OrdinalIgnoreCase) ||
                        assetType.Equals("TLEnumTextData", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // FModel row object: { "Name": "RowKey", "Properties": { ... } }
                    if (TryGetProperty(element, out JsonElement propsEl, "Properties") &&
                        propsEl.ValueKind == JsonValueKind.Object)
                    {
                        string key = GetString(element, string.Empty, "Name", "RowName", "Key", "Id");
                        rows.Add(new UnrealDataTableRow(key, propsEl.Clone()));
                        continue;
                    }

                    // Flat row object inside array
                    string flatKey = GetString(element, string.Empty, "RowKey", "RowName", "Name", "Key", "Id", "QuestId", "ItemId", "SkillId");
                    rows.Add(new UnrealDataTableRow(flatKey, element.Clone()));
                }
                break;

            case JsonValueKind.Object:
                if (TryReadStringTableObject(root, rows))
                {
                    break;
                }

                if (TryReadFModelLocresObject(root, rows))
                {
                    break;
                }

                if (TryGetProperty(root, out JsonElement rootRows, "Rows") &&
                    rootRows.ValueKind == JsonValueKind.Object)
                {
                    ReadRowObjectMap(rootRows, rows);
                }
                else
                {
                    ReadRowObjectMap(root, rows);
                }
                break;
        }

        return rows;
    }

    private static void TryReadEmbeddedJsonTable(JsonElement properties, List<UnrealDataTableRow> rows)
    {
        foreach (JsonProperty prop in properties.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string? raw = prop.Value.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            ReadOnlySpan<char> trimmed = raw.AsSpan().TrimStart();
            if (trimmed.IsEmpty || (trimmed[0] != '{' && trimmed[0] != '['))
            {
                continue;
            }

            try
            {
                using JsonDocument innerDoc = JsonDocument.Parse(raw, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });

                JsonElement innerRoot = innerDoc.RootElement;
                if (innerRoot.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetProperty(innerRoot, out JsonElement innerRows, "Rows") &&
                        innerRows.ValueKind == JsonValueKind.Object)
                    {
                        ReadRowObjectMap(innerRows, rows);
                    }
                    else
                    {
                        ReadRowObjectMap(innerRoot, rows);
                    }
                }
                else if (innerRoot.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in innerRoot.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        string key = GetString(item, string.Empty, "RowKey", "RowName", "Name", "Key", "Id", "ID", "QuestId", "ItemId", "SkillId", "NpcId");
                        rows.Add(new UnrealDataTableRow(key, item.Clone()));
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore non-JSON string properties inside TLJsonDataTable.
            }
        }
    }

    private static void ReadRowObjectMap(JsonElement obj, List<UnrealDataTableRow> rows)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                JsonElement payload = TryGetProperty(prop.Value, out JsonElement innerProps, "Properties") &&
                                      innerProps.ValueKind == JsonValueKind.Object
                    ? innerProps
                    : prop.Value;
                rows.Add(new UnrealDataTableRow(prop.Name, payload.Clone()));
            }
            else if (prop.Value.ValueKind == JsonValueKind.String)
            {
                // Flat Key -> English string localization export
                using JsonDocument wrapped = JsonDocument.Parse(
                    JsonSerializer.Serialize(new Dictionary<string, string>
                    {
                        ["StringKey"] = prop.Name,
                        ["EnText"] = prop.Value.GetString() ?? string.Empty
                    }));
                rows.Add(new UnrealDataTableRow(prop.Name, wrapped.RootElement.Clone()));
            }
        }
    }

    private static bool TryReadStringTableObject(JsonElement container, List<UnrealDataTableRow> rows)
    {
        JsonElement keysMap = default;
        if (TryGetProperty(container, out JsonElement stringTableObj, "StringTable") &&
            stringTableObj.ValueKind == JsonValueKind.Object &&
            TryGetProperty(stringTableObj, out JsonElement nestedKeys, "KeysToEntries") &&
            nestedKeys.ValueKind == JsonValueKind.Object)
        {
            keysMap = nestedKeys;
        }
        else if (TryGetProperty(container, out JsonElement directKeys, "KeysToEntries") &&
                 directKeys.ValueKind == JsonValueKind.Object)
        {
            keysMap = directKeys;
        }

        if (keysMap.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        string tableNamespace = TryGetProperty(container, out JsonElement stObj, "StringTable")
            ? GetString(stObj, string.Empty, "TableNamespace")
            : GetString(container, string.Empty, "TableNamespace");

        foreach (JsonProperty entry in keysMap.EnumerateObject())
        {
            string? enText = entry.Value.ValueKind == JsonValueKind.String
                ? entry.Value.GetString()
                : ExtractText(entry.Value);

            if (string.IsNullOrEmpty(enText))
            {
                continue;
            }

            string fullKey = string.IsNullOrWhiteSpace(tableNamespace) || entry.Name.Contains("::", StringComparison.Ordinal)
                ? entry.Name
                : $"{tableNamespace}::{entry.Name}";

            rows.Add(new UnrealDataTableRow(fullKey, default, enText, entry.Name));
        }

        return true;
    }

    /// <summary>
    /// Detects FModel's exported .locres JSON shape: { "NamespaceA": { "Key1": "English text", ... }, ... }.
    /// </summary>
    private static bool TryReadFModelLocresObject(JsonElement root, List<UnrealDataTableRow> rows)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        // Reject standard DataTable/StringTable containers that have Type/Rows/Properties/StringTable metadata.
        if (TryGetProperty(root, out _, "Type", "Rows", "Properties", "StringTable", "KeysToEntries"))
        {
            return false;
        }

        int checkedNamespaces = 0;
        int stringLeafNamespaces = 0;
        foreach (JsonProperty nsProp in root.EnumerateObject())
        {
            if (nsProp.Value.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            checkedNamespaces++;
            int innerChecked = 0;
            bool allStrings = true;
            foreach (JsonProperty entry in nsProp.Value.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.String)
                {
                    allStrings = false;
                    break;
                }

                if (++innerChecked >= 5)
                {
                    break;
                }
            }

            if (innerChecked > 0 && allStrings)
            {
                stringLeafNamespaces++;
            }

            if (checkedNamespaces >= 8)
            {
                break;
            }
        }

        if (checkedNamespaces == 0 || stringLeafNamespaces == 0 || stringLeafNamespaces * 2 < checkedNamespaces)
        {
            return false;
        }

        foreach (JsonProperty nsProp in root.EnumerateObject())
        {
            if (nsProp.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string ns = nsProp.Name;
            foreach (JsonProperty entry in nsProp.Value.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                string? enText = entry.Value.GetString();
                if (string.IsNullOrEmpty(enText))
                {
                    continue;
                }

                string fullKey = string.IsNullOrWhiteSpace(ns) || entry.Name.Contains("::", StringComparison.Ordinal)
                    ? entry.Name
                    : $"{ns}::{entry.Name}";
                rows.Add(new UnrealDataTableRow(fullKey, default, enText, entry.Name));
            }
        }

        return rows.Count > 0;
    }

    public static string StripEnumPrefix(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        int sep = value.LastIndexOf("::", StringComparison.Ordinal);
        return sep >= 0 && sep + 2 < value.Length ? value[(sep + 2)..] : value;
    }

    public static bool HasAnyProperty(IReadOnlyList<UnrealDataTableRow> rows, params string[] candidateColumns)
    {
        int sampleCount = Math.Min(rows.Count, 12);
        for (int i = 0; i < sampleCount; i++)
        {
            if (rows[i].DirectText is not null)
            {
                if (candidateColumns.Contains("EnText") || candidateColumns.Contains("StringKey"))
                {
                    return true;
                }
                continue;
            }

            JsonElement props = rows[i].Properties;
            if (TryGetProperty(props, out _, candidateColumns))
            {
                return true;
            }
        }

        return false;
    }

    public static (string NameKey, string DisplayName) ResolveNamePair(
        JsonElement props,
        string rowKey,
        string fallbackDisplay,
        Adapters.LocalizationLookup? resolveText,
        params string[] fieldNames)
    {
        string explicitKey = GetString(props, string.Empty, "NameKey", "DisplayNameKey", "TitleKey", "StringKey", "LocalizationKey");
        string? inlineText = null;
        string? ftextKey = null;

        foreach (string name in fieldNames)
        {
            if (!TryGetProperty(props, out JsonElement el, name))
            {
                continue;
            }

            if (el.ValueKind == JsonValueKind.Object)
            {
                ftextKey ??= GetString(el, string.Empty, "Key", "TextKey", "Id");
                string? tableId = GetString(el, string.Empty, "TableId", "Namespace");
                if (!string.IsNullOrWhiteSpace(ftextKey) && !string.IsNullOrWhiteSpace(tableId))
                {
                    string composite = $"{tableId}::{ftextKey}";
                    inlineText ??= resolveText?.Invoke(composite);
                }

                inlineText ??= resolveText?.Invoke(ftextKey);
                inlineText ??= ExtractText(el);
            }
            else if (el.ValueKind == JsonValueKind.String)
            {
                string? raw = el.GetString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    inlineText ??= resolveText?.Invoke(raw) ?? raw;
                    if (string.IsNullOrWhiteSpace(explicitKey))
                    {
                        explicitKey = raw;
                    }
                }
            }
        }

        string nameKey = !string.IsNullOrWhiteSpace(explicitKey)
            ? explicitKey
            : (!string.IsNullOrWhiteSpace(ftextKey) ? ftextKey : rowKey);

        string? resolved = resolveText?.Invoke(nameKey) ?? resolveText?.Invoke(rowKey);
        string displayName = !string.IsNullOrWhiteSpace(resolved)
            ? resolved
            : (!string.IsNullOrWhiteSpace(inlineText) ? inlineText : fallbackDisplay);

        return (Truncate(nameKey, 128), Truncate(displayName, 256));
    }

    public static bool TryGetProperty(JsonElement obj, out JsonElement value, params string[] names)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (string target in names)
            {
                if (obj.TryGetProperty(target, out value))
                {
                    return true;
                }

                foreach (JsonProperty prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, target, StringComparison.OrdinalIgnoreCase))
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }
        }

        value = default;
        return false;
    }

    public static int? GetNullableInt(JsonElement obj, params string[] names)
    {
        if (!TryGetProperty(obj, out JsonElement val, names))
        {
            return null;
        }

        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num))
        {
            return num;
        }

        if (val.ValueKind == JsonValueKind.String &&
            int.TryParse(val.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }

        return null;
    }

    public static int GetInt(JsonElement obj, int fallback, params string[] names) =>
        GetNullableInt(obj, names) ?? fallback;

    public static long? GetNullableLong(JsonElement obj, params string[] names)
    {
        if (!TryGetProperty(obj, out JsonElement val, names))
        {
            return null;
        }

        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out long num))
        {
            return num;
        }

        if (val.ValueKind == JsonValueKind.String &&
            long.TryParse(val.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return parsed;
        }

        return null;
    }

    public static float GetFloat(JsonElement obj, float fallback, params string[] names)
    {
        if (!TryGetProperty(obj, out JsonElement val, names))
        {
            return fallback;
        }

        if (val.ValueKind == JsonValueKind.Number && val.TryGetSingle(out float num))
        {
            return num;
        }

        if (val.ValueKind == JsonValueKind.String &&
            float.TryParse(val.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
        {
            return parsed;
        }

        return fallback;
    }

    public static bool GetBool(JsonElement obj, bool fallback, params string[] names)
    {
        if (!TryGetProperty(obj, out JsonElement val, names))
        {
            return fallback;
        }

        return val.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => val.TryGetInt32(out int n) && n != 0,
            JsonValueKind.String => bool.TryParse(val.GetString(), out bool b) ? b : fallback,
            _ => fallback
        };
    }

    public static string GetString(JsonElement obj, string fallback, params string[] names)
    {
        if (!TryGetProperty(obj, out JsonElement val, names))
        {
            return fallback;
        }

        return ExtractText(val) ?? fallback;
    }

    public static string? ExtractText(JsonElement val)
    {
        switch (val.ValueKind)
        {
            case JsonValueKind.String:
                return val.GetString();

            case JsonValueKind.Number:
                return val.GetRawText();

            case JsonValueKind.Object:
                foreach (string key in (ReadOnlySpan<string>)["LocalizedString", "SourceString", "CultureInvariantString", "Text", "Name", "AssetPathName"])
                {
                    if (TryGetProperty(val, out JsonElement nested, key) && nested.ValueKind == JsonValueKind.String)
                    {
                        return nested.GetString();
                    }
                }
                return null;

            default:
                return null;
        }
    }

    public static (float X, float Y, float Z) GetVector3(JsonElement obj, params string[] names)
    {
        if (TryGetProperty(obj, out JsonElement vecEl, names))
        {
            if (vecEl.ValueKind == JsonValueKind.Object)
            {
                return (
                    GetFloat(vecEl, 0f, "X", "PosX"),
                    GetFloat(vecEl, 0f, "Y", "PosY"),
                    GetFloat(vecEl, 0f, "Z", "PosZ"));
            }

            if (vecEl.ValueKind == JsonValueKind.String && vecEl.GetString() is { } text)
            {
                Match match = UnrealVectorStringRegex().Match(text);
                if (match.Success &&
                    float.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                    float.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                    float.TryParse(match.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                {
                    return (x, y, z);
                }
            }
        }

        return (
            GetFloat(obj, 0f, "PosX", "LocationX", "X"),
            GetFloat(obj, 0f, "PosY", "LocationY", "Y"),
            GetFloat(obj, 0f, "PosZ", "LocationZ", "Z"));
    }

    public static string GetJsonFragmentOrDefault(JsonElement obj, string fallbackJson, params string[] names)
    {
        if (TryGetProperty(obj, out JsonElement val, names) &&
            (val.ValueKind == JsonValueKind.Array || val.ValueKind == JsonValueKind.Object))
        {
            return val.GetRawText();
        }

        return fallbackJson;
    }

    public static int ResolveIntId(string rowKey, JsonElement props, params string[] idFieldNames)
    {
        int? explicitId = GetNullableInt(props, idFieldNames);
        if (explicitId is > 0)
        {
            return explicitId.Value;
        }

        if (int.TryParse(rowKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out int keyNum) && keyNum > 0)
        {
            return keyNum;
        }

        Match trailing = TrailingDigitsRegex().Match(rowKey);
        if (trailing.Success &&
            int.TryParse(trailing.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int suffixNum) &&
            suffixNum > 0)
        {
            return suffixNum;
        }

        return ComputeDeterministicIntHash(rowKey);
    }

    public static long ResolveLongId(string rowKey, JsonElement props, params string[] idFieldNames)
    {
        long? explicitId = GetNullableLong(props, idFieldNames);
        if (explicitId is > 0)
        {
            return explicitId.Value;
        }

        if (long.TryParse(rowKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out long keyNum) && keyNum > 0)
        {
            return keyNum;
        }

        return ComputeDeterministicIntHash(rowKey);
    }

    public static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static int ComputeDeterministicIntHash(string value)
    {
        unchecked
        {
            uint hash = 2166136261u;
            foreach (char c in value)
            {
                hash ^= c;
                hash *= 16777619u;
            }

            int result = (int)(hash & 0x7FFFFFFFu);
            return result == 0 ? 1 : result;
        }
    }
}
