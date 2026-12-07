using System.Text.Json;
using LibertyCore.DataImporter;
using LibertyCore.DataImporter.Adapters;
using LibertyCore.Shared.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

string repoRoot = ResolveRepoRoot();
string importerAppSettings = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));
string localAppSettings = Path.GetFullPath(Path.Combine(repoRoot, "tools", "LibertyCore.DataImporter", "appsettings.json"));
string worldAppSettings = Path.GetFullPath(Path.Combine(repoRoot, "src", "LibertyCore.World", "appsettings.json"));
string worldDevAppSettings = Path.GetFullPath(Path.Combine(repoRoot, "src", "LibertyCore.World", "appsettings.Development.json"));
string localDevAppSettings = Path.GetFullPath(Path.Combine(repoRoot, "tools", "LibertyCore.DataImporter", "appsettings.Development.json"));

builder.Configuration.AddJsonFile(worldAppSettings, optional: true, reloadOnChange: false);
builder.Configuration.AddJsonFile(importerAppSettings, optional: true, reloadOnChange: false);
builder.Configuration.AddJsonFile(localAppSettings, optional: true, reloadOnChange: false);
builder.Configuration.AddJsonFile(worldDevAppSettings, optional: true, reloadOnChange: false);
builder.Configuration.AddJsonFile(localDevAppSettings, optional: true, reloadOnChange: false);
builder.Configuration.AddUserSecrets<Program>(optional: true);

string? inputDirArg = null;
string? paksDirArg = null;
string? aesKeyArg = null;
string? usmapArg = null;
string? explicitConnection = null;
string sourceMode = "auto";
bool dryRun = false;
bool inspectOnly = false;
bool migrateOnly = false;
bool dumpJson = false;
bool dumpCombatUsmap = false;
bool extractNav = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--input" when i + 1 < args.Length:
            inputDirArg = args[++i];
            break;
        case "--source" when i + 1 < args.Length:
            sourceMode = args[++i].Trim().ToLowerInvariant();
            break;
        case "--paks" when i + 1 < args.Length:
            paksDirArg = args[++i];
            break;
        case "--aes" when i + 1 < args.Length:
            aesKeyArg = args[++i];
            break;
        case "--usmap" when i + 1 < args.Length:
            usmapArg = args[++i];
            break;
        case "--connection" when i + 1 < args.Length:
            explicitConnection = args[++i];
            break;
        case "--dry-run":
            dryRun = true;
            break;
        case "--inspect":
            inspectOnly = true;
            dryRun = true;
            break;
        case "--dump-json":
            dumpJson = true;
            break;
        case "--dump-combat-usmap":
            dumpCombatUsmap = true;
            break;
        case "--extract-nav":
            extractNav = true;
            break;
        case "--migrate-only":
            migrateOnly = true;
            break;
    }
}

string clientPaksPath = paksDirArg
    ?? builder.Configuration["DataImporter:ClientPaksPath"]
    ?? @"C:\Program Files (x86)\Steam\steamapps\common\Throne and Liberty\TL\Content\Paks";
string aesKey = aesKeyArg ?? builder.Configuration["DataImporter:AesKey"] ?? string.Empty;
string primaryDumpDir = ResolveRepoRelative(repoRoot, inputDirArg ?? builder.Configuration["DataImporter:ClientDumpPath"] ?? "data/client_dump");
string usmapPath = ResolveUsmapPath(repoRoot, primaryDumpDir, usmapArg, builder.Configuration["DataImporter:UsmapPath"]);
string fmodelExportsDir = ResolveRepoRelative(
    repoRoot,
    inputDirArg is not null
        ? Path.Combine(primaryDumpDir, "Exports")
        : (builder.Configuration["DataImporter:FModelExportsPath"] ?? Path.Combine(primaryDumpDir, "Exports")));
string legacyDumpDir = ResolveRepoRelative(repoRoot, builder.Configuration["DataImporter:LegacyDumpPath"] ?? "data/raw");

Directory.CreateDirectory(primaryDumpDir);
Directory.CreateDirectory(fmodelExportsDir);
Directory.CreateDirectory(Path.Combine(primaryDumpDir, "Mappings"));
Directory.CreateDirectory(Path.GetDirectoryName(usmapPath) ?? Path.Combine(repoRoot, "data", "client_dump", "Mappings"));

bool isFModelSource = string.Equals(sourceMode, "fmodel", StringComparison.OrdinalIgnoreCase);
int fmodelJsonCount = Directory.Exists(fmodelExportsDir)
    ? Directory.GetFiles(fmodelExportsDir, "*.json", SearchOption.AllDirectories).Length
    : 0;

Console.WriteLine("LibertyCore.DataImporter — Static Client Reference Importer");
Console.WriteLine($"  Source         : {sourceMode}");
Console.WriteLine($"  ClientPaksPath : {clientPaksPath}");
Console.WriteLine($"  UsmapPath      : {usmapPath} (exists={File.Exists(usmapPath)})");
Console.WriteLine($"  ClientDumpPath : {primaryDumpDir}");
Console.WriteLine($"  FModelExports  : {fmodelExportsDir} ({fmodelJsonCount} .json files)");
Console.WriteLine($"  LegacyDumpPath : {legacyDumpDir}");
Console.WriteLine($"  Mode           : {(migrateOnly ? "MigrateOnly" : dumpJson ? "DumpJson+Import" : inspectOnly ? "Inspect" : dryRun ? "DryRun" : "FullImport")}");

if (migrateOnly)
{
    string? migConnStr = PersistenceServiceCollectionExtensions.ResolveConnectionString(builder.Configuration, explicitConnection);
    if (string.IsNullOrWhiteSpace(migConnStr))
    {
        Console.Error.WriteLine("Missing PostgreSQL connection string. Configure ConnectionStrings:DefaultConnection via user-secrets or pass --connection.");
        return 1;
    }

    var migrator = new PostgresDataUpsertService(migConnStr);
    await migrator.EnsureMigratedAsync(CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine("EF Core migrations applied successfully.");
    return 0;
}

if (!isFModelSource)
{
    InspectClientContainerLayout(clientPaksPath, usmapPath, aesKey);
    bool hasManifestAndIndex = File.Exists(Path.Combine(primaryDumpDir, "asset_manifest.json")) &&
                               File.Exists(Path.Combine(primaryDumpDir, "datatables_raw_index.json"));
    if (inspectOnly || dumpJson || dumpCombatUsmap || extractNav || (!migrateOnly && !hasManifestAndIndex && Directory.Exists(clientPaksPath)))
    {
        bool performDump = dumpJson || (!inspectOnly && !dumpCombatUsmap && !extractNav && !hasManifestAndIndex);
        Cue4ParsePakExtractor.MountAndOptionallyDump(
            clientPaksPath,
            aesKey,
            usmapPath,
            primaryDumpDir,
            performDump,
            dumpCombatUsmap: dumpCombatUsmap,
            extractZoneFloorNav: extractNav || dumpJson || dumpCombatUsmap,
            zoneFloorNavOutputPath: Path.Combine(repoRoot, "data", "nav", "zone_20212_floor.json"));
    }
}
else
{
    Console.WriteLine($"  [FModel] Skipping .pak/.utoc mount (--source fmodel); ingesting JSON exports from '{fmodelExportsDir}' and '{primaryDumpDir}'.");
}

// Scan baseline data/raw first, then data/client_dump, and finally FModel's Exports/ directory last
// so newly exported FModel DataTable/StringTable JSONs always enrich/override earlier baseline rows.
List<string> sourceDirectories = [];
if (inputDirArg is null && Directory.Exists(legacyDumpDir) &&
    !string.Equals(Path.GetFullPath(primaryDumpDir), Path.GetFullPath(legacyDumpDir), StringComparison.OrdinalIgnoreCase))
{
    sourceDirectories.Add(legacyDumpDir);
}

sourceDirectories.Add(primaryDumpDir);

string fullFModelExportsDir = Path.GetFullPath(fmodelExportsDir)
    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

List<(string SourceRoot, string FilePath)> regularJsonFiles = [];
List<(string SourceRoot, string FilePath)> fmodelExportJsonFiles = [];
List<(string SourceRoot, string FilePath)> skillSetXmlFiles = [];
var seenFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

static bool IsNonEnglishLocalizationFile(string fullPath)
{
    string norm = fullPath.Replace('\\', '/');
    int locIdx = norm.IndexOf("/Localization/Game/", StringComparison.OrdinalIgnoreCase);
    if (locIdx < 0)
    {
        return false;
    }

    string tail = norm[(locIdx + "/Localization/Game/".Length)..];
    int slash = tail.IndexOf('/');
    if (slash <= 0)
    {
        // Root Game.json manifest inside Localization/Game/ — not a localization string table
        return true;
    }

    string culture = tail[..slash];
    return !culture.Equals("en", StringComparison.OrdinalIgnoreCase) &&
           !culture.Equals("en-US", StringComparison.OrdinalIgnoreCase);
}

void QueueDataFile(string sourceRoot, string file)
{
    string fullFile = Path.GetFullPath(file);
    if (!seenFullPaths.Add(fullFile) || IsNonEnglishLocalizationFile(fullFile))
    {
        return;
    }

    if (fullFile.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || SkillSetXmlReader.IsXmlDocumentFile(fullFile))
    {
        skillSetXmlFiles.Add((sourceRoot, fullFile));
        return;
    }

    if (fullFile.StartsWith(fullFModelExportsDir, StringComparison.OrdinalIgnoreCase))
    {
        fmodelExportJsonFiles.Add((fmodelExportsDir, fullFile));
    }
    else
    {
        regularJsonFiles.Add((sourceRoot, fullFile));
    }
}

foreach (string dir in sourceDirectories)
{
    if (!Directory.Exists(dir))
    {
        continue;
    }

    foreach (string file in Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories))
    {
        QueueDataFile(dir, file);
    }

    foreach (string file in Directory.GetFiles(dir, "*.xml", SearchOption.AllDirectories))
    {
        QueueDataFile(dir, file);
    }
}

if (Directory.Exists(fmodelExportsDir))
{
    foreach (string file in Directory.GetFiles(fmodelExportsDir, "*.json", SearchOption.AllDirectories))
    {
        QueueDataFile(fmodelExportsDir, file);
    }

    foreach (string file in Directory.GetFiles(fmodelExportsDir, "*.xml", SearchOption.AllDirectories))
    {
        QueueDataFile(fmodelExportsDir, file);
    }
}

List<(string SourceRoot, string FilePath)> jsonFiles = [.. regularJsonFiles, .. fmodelExportJsonFiles];
if (fmodelExportJsonFiles.Count > 0 || skillSetXmlFiles.Count > 0)
{
    Console.WriteLine($"  [FModel] Queued {fmodelExportJsonFiles.Count} FModel JSON export(s) and {skillSetXmlFiles.Count} ClientXml/SkillSet XML file(s) from '{fmodelExportsDir}'.");
}

if (jsonFiles.Count == 0)
{
    Console.WriteLine($"No .json DataTable/StringTable exports found in '{primaryDumpDir}'.");
    Console.WriteLine("Export DataTable/StringTable/Level assets to data/client_dump/ (via FModel/CUE4Parse) and re-run.");
    return 0;
}

var localizationAdapter = new LocalizationDataTableAdapter();
var itemAdapter = new ItemDataTableAdapter();
var skillAdapter = new SkillDataTableAdapter();
var questAdapter = new QuestDataTableAdapter();
var npcTemplateAdapter = new NpcTemplateDataTableAdapter();
var safePointAdapter = new SafePointDataTableAdapter();
var staticNpcSpawnAdapter = new StaticNpcSpawnDataTableAdapter();

// Pass 1: Read all JSON exports and collect localization strings first so subsequent adapters can resolve NameKey -> DisplayName.
var parsedFiles = new List<(string RelativePath, IReadOnlyList<UnrealDataTableRow> Rows)>(jsonFiles.Count);
var localizationDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
var localizationEntities = new Dictionary<string, LocalizationStringEntity>(StringComparer.OrdinalIgnoreCase);
var localizationFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

foreach ((string sourceRoot, string file) in jsonFiles)
{
    string fileName = Path.GetFileName(file);
    if (string.Equals(fileName, "asset_manifest.json", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(fileName, "datatables_raw_index.json", StringComparison.OrdinalIgnoreCase))
    {
        continue;
    }

    string relPath = Path.GetRelativePath(sourceRoot, file);
    IReadOnlyList<UnrealDataTableRow> rows;
    try
    {
        rows = UnrealDataTableReader.ReadRows(file);
    }
    catch (JsonException ex)
    {
        Console.WriteLine($"  [Warn] Failed parsing '{relPath}': {ex.Message}");
        continue;
    }

    parsedFiles.Add((relPath, rows));

    if (localizationAdapter.MatchesFile(file, relPath) || localizationAdapter.MatchesSignature(rows))
    {
        int count = 0;
        foreach (UnrealDataTableRow row in rows)
        {
            LocalizationStringEntity? entry = localizationAdapter.MapRow(row, null);
            if (entry is not null)
            {
                localizationEntities[entry.StringKey] = entry;
                localizationDict[entry.StringKey] = entry.EnText;

                string shortKey = !string.IsNullOrWhiteSpace(row.DirectShortKey)
                    ? row.DirectShortKey
                    : UnrealDataTableReader.GetString(row.Properties, string.Empty, "ShortKey");
                if (!string.IsNullOrWhiteSpace(shortKey))
                {
                    localizationDict.TryAdd(shortKey, entry.EnText);
                }

                count++;
            }
        }

        if (count > 0)
        {
            localizationFiles.Add(relPath);
        }

        Console.WriteLine($"  [{localizationAdapter.DatasetName}] {relPath}: mapped {count}/{rows.Count} rows");
    }
}

string? ResolveLocalization(string? key) =>
    !string.IsNullOrWhiteSpace(key) && localizationDict.TryGetValue(key, out string? text) ? text : null;

// Pass 2: Discover and map all remaining datasets by filename pattern or column signature.
var items = new Dictionary<int, ItemTemplateEntity>();
var skills = new Dictionary<int, SkillTemplateEntity>();
var quests = new Dictionary<int, QuestTemplateEntity>();
var npcTemplates = new Dictionary<int, NpcTemplateEntity>();
var safePoints = new Dictionary<int, ZoneSafePointEntity>();
var staticNpcSpawns = new Dictionary<long, StaticNpcSpawnEntity>();
int emptyStubFiles = 0;
int unrecognizedFiles = 0;

foreach ((string relPath, IReadOnlyList<UnrealDataTableRow> rows) in parsedFiles)
{
    if (localizationFiles.Contains(relPath))
    {
        continue;
    }

    if (rows.Count == 0)
    {
        emptyStubFiles++;
        continue;
    }

    if (itemAdapter.MatchesFile(relPath, relPath) || itemAdapter.MatchesSignature(rows))
    {
        CollectMapped(rows, itemAdapter, ResolveLocalization, items, e => e.ItemId, relPath);
    }
    else if (skillAdapter.MatchesFile(relPath, relPath) || skillAdapter.MatchesSignature(rows))
    {
        CollectMapped(rows, skillAdapter, ResolveLocalization, skills, e => e.SkillId, relPath);
    }
    else if (questAdapter.MatchesFile(relPath, relPath) || questAdapter.MatchesSignature(rows))
    {
        CollectMapped(rows, questAdapter, ResolveLocalization, quests, e => e.QuestId, relPath);
    }
    else if (safePointAdapter.MatchesFile(relPath, relPath) || safePointAdapter.MatchesSignature(rows))
    {
        CollectMapped(rows, safePointAdapter, ResolveLocalization, safePoints, e => e.Id, relPath);
    }
    else if (staticNpcSpawnAdapter.MatchesFile(relPath, relPath) || staticNpcSpawnAdapter.MatchesSignature(rows))
    {
        CollectMapped(rows, staticNpcSpawnAdapter, ResolveLocalization, staticNpcSpawns, e => e.Id, relPath);
    }
    else if (npcTemplateAdapter.MatchesFile(relPath, relPath) || npcTemplateAdapter.MatchesSignature(rows))
    {
        CollectMapped(rows, npcTemplateAdapter, ResolveLocalization, npcTemplates, e => e.NpcId, relPath);
    }
    else
    {
        unrecognizedFiles++;
    }
}

if (emptyStubFiles > 0 || unrecognizedFiles > 0)
{
    Console.WriteLine($"  [Info] Skipped {emptyStubFiles} metadata-only/empty JSON stub(s) and {unrecognizedFiles} non-template JSON file(s).");
}

// Pass 2B: Ingest ClientXml/SkillSet XML definitions (combo chains, basic attacks, weapon skill sets, skill effects).
var skillSets = new Dictionary<long, SkillSetEntity>();
var skillEffects = new Dictionary<long, SkillEffectEntity>();
int xmlSkillsImported = 0;
int xmlFilesParsed = 0;
foreach ((string sourceRoot, string xmlFile) in skillSetXmlFiles)
{
    try
    {
        List<SkillTemplateEntity> xmlSkills = [];
        List<SkillSetEntity> xmlSets = [];
        List<SkillEffectEntity> xmlEffects = [];
        SkillSetXmlReader.ReadSkillsSetsAndEffectsFromXml(xmlFile, ResolveLocalization, xmlSkills, xmlSets, xmlEffects);
        if (xmlSkills.Count == 0)
        {
            continue;
        }

        xmlFilesParsed++;
        foreach (SkillSetEntity setRow in xmlSets)
        {
            skillSets[setRow.Id] = setRow;
        }

        foreach (SkillEffectEntity efRow in xmlEffects)
        {
            skillEffects[efRow.Id] = efRow;
        }

        foreach (SkillTemplateEntity skill in xmlSkills)
        {
            if (skills.TryGetValue(skill.SkillId, out SkillTemplateEntity? existing))
            {
                // Preserve verified combat stats (ManaCost/CooldownMs/RangeCm) from DT_Skills while enriching RawPropertiesJson.
                skills[skill.SkillId] = new SkillTemplateEntity
                {
                    SkillId = existing.SkillId,
                    NameKey = !string.IsNullOrWhiteSpace(existing.NameKey) ? existing.NameKey : skill.NameKey,
                    DisplayName = !string.IsNullOrWhiteSpace(existing.DisplayName) ? existing.DisplayName : skill.DisplayName,
                    WeaponType = !string.IsNullOrWhiteSpace(existing.WeaponType) ? existing.WeaponType : skill.WeaponType,
                    SkillGroupId = existing.SkillGroupId ?? skill.SkillGroupId,
                    DefaultVariantId = existing.DefaultVariantId,
                    CooldownMs = existing.CooldownMs > 0 ? existing.CooldownMs : skill.CooldownMs,
                    ManaCost = existing.ManaCost > 0 ? existing.ManaCost : skill.ManaCost,
                    RangeCm = existing.RangeCm > 0 ? existing.RangeCm : skill.RangeCm,
                    RawPropertiesJson = skill.RawPropertiesJson
                };
            }
            else
            {
                skills[skill.SkillId] = skill;
            }

            xmlSkillsImported++;
        }
    }
    catch (Exception ex)
    {
        string relPath = Path.GetRelativePath(sourceRoot, xmlFile);
        Console.WriteLine($"  [Warn] Failed parsing SkillSet XML '{relPath}': {ex.Message}");
    }
}

if (xmlSkillsImported > 0)
{
    Console.WriteLine($"  [SkillSetXml] Parsed {xmlFilesParsed}/{skillSetXmlFiles.Count} SkillSet XML files -> mapped {xmlSkillsImported} skill complexes, {skillSets.Count} combo steps.");
}

string rawIndexFile = Path.Combine(primaryDumpDir, "datatables_raw_index.json");
ClientCatalogSeeder.PopulateFromLocalizationAndRawIndex(
    localizationEntities,
    File.Exists(rawIndexFile) ? rawIndexFile : null,
    items,
    skills,
    quests,
    npcTemplates);

foreach (SkillTemplateEntity skill in skills.Values)
{
    if (!skillEffects.ContainsKey(skill.SkillId))
    {
        skillEffects[skill.SkillId] = SkillSetXmlReader.BuildEffectForTemplate(skill);
    }
}

// Merge .usmap-extracted TLSkill.json / TLSkillOptionalDataForPc.json timings, ClientXml/SkillSet combos,
// TLTutorial.json + Content/TutorialCondition Blueprints, and retail spawns_20212.json into the normalized catalog.
string dataRootDir = Path.Combine(repoRoot, "data");
var rawCatalogRepo = new JsonGameDataRepository(
    dataRootDir,
    infoLogger: msg => Console.WriteLine($"  [UsmapMerge] {msg}"),
    warnLogger: msg => Console.WriteLine($"  [UsmapMerge][Warn] {msg}"));
WorldTemplateCatalog usmapCatalog = await rawCatalogRepo.LoadWorldCatalogAsync(CancellationToken.None).ConfigureAwait(false);

foreach ((int skillId, SkillTemplateEntity usmapSkill) in usmapCatalog.Skills)
{
    if (!skills.TryGetValue(skillId, out SkillTemplateEntity? existing))
    {
        skills[skillId] = usmapSkill;
    }
    else
    {
        // Prefer .usmap TLSkill.json timing & optional PC cost/cooldown metadata when present.
        if (!string.IsNullOrWhiteSpace(usmapSkill.RawPropertiesJson) &&
            usmapSkill.RawPropertiesJson.Contains("skill_delay", StringComparison.Ordinal))
        {
            existing.RawPropertiesJson = usmapSkill.RawPropertiesJson;
        }
        if (usmapSkill.CooldownMs > 0 && existing.CooldownMs <= 0) existing.CooldownMs = usmapSkill.CooldownMs;
        if (usmapSkill.ManaCost > 0 && existing.ManaCost <= 0) existing.ManaCost = usmapSkill.ManaCost;
        if (usmapSkill.RangeCm > 0 && existing.RangeCm <= 0) existing.RangeCm = usmapSkill.RangeCm;
        if (string.IsNullOrWhiteSpace(existing.WeaponType) && !string.IsNullOrWhiteSpace(usmapSkill.WeaponType))
        {
            existing.WeaponType = usmapSkill.WeaponType;
        }
    }
}

if (usmapCatalog.SkillEffects is not null)
{
    foreach ((int skillId, SkillEffectEntity usmapEffect) in usmapCatalog.SkillEffects)
    {
        if (!skillEffects.TryGetValue(skillId, out SkillEffectEntity? existing))
        {
            skillEffects[skillId] = usmapEffect;
        }
        else if (!string.IsNullOrWhiteSpace(usmapEffect.RawPropertiesJson) &&
                 usmapEffect.RawPropertiesJson.Contains("skill_delay", StringComparison.Ordinal))
        {
            existing.RawPropertiesJson = usmapEffect.RawPropertiesJson;
            if (usmapEffect.CooldownMs > 0) existing.CooldownMs = usmapEffect.CooldownMs;
            if (usmapEffect.GlobalCooldownMs > 0) existing.GlobalCooldownMs = usmapEffect.GlobalCooldownMs;
            if (usmapEffect.MpCost > 0 && existing.MpCost <= 0) existing.MpCost = usmapEffect.MpCost;
            if (usmapEffect.MaxRangeCm > 0 && existing.MaxRangeCm <= 0) existing.MaxRangeCm = usmapEffect.MaxRangeCm;
        }
    }
}

foreach ((int itemId, ItemTemplateEntity usmapItem) in usmapCatalog.Items)
{
    items.TryAdd(itemId, usmapItem);
}

foreach ((int npcId, NpcTemplateEntity usmapNpc) in usmapCatalog.Npcs)
{
    npcTemplates.TryAdd(npcId, usmapNpc);
}

foreach ((int questId, QuestTemplateEntity usmapQuest) in usmapCatalog.Quests)
{
    quests.TryAdd(questId, usmapQuest);
}

foreach (ZoneSafePointEntity sp in usmapCatalog.SafePoints)
{
    safePoints.TryAdd(sp.Id, sp);
}

foreach (StaticNpcSpawnEntity spawn in usmapCatalog.StaticNpcSpawns)
{
    staticNpcSpawns.TryAdd(spawn.Id, spawn);
}

IReadOnlyList<SkillSetEntity> mergedSkillSets = skillSets.Count > 0
    ? skillSets.Values.ToArray()
    : (usmapCatalog.SkillSets ?? []);
IReadOnlyDictionary<uint, SkillSetComboMetadata> mergedCombos =
    usmapCatalog.SkillSetCombos ?? new Dictionary<uint, SkillSetComboMetadata>();
IReadOnlyDictionary<string, TutorialStepDefinition> mergedTutorials =
    usmapCatalog.TutorialSteps ?? new Dictionary<string, TutorialStepDefinition>();
IReadOnlyDictionary<string, IReadOnlyList<string>> mergedTutorialBps =
    usmapCatalog.TutorialConditionBlueprints ?? new Dictionary<string, IReadOnlyList<string>>();

Console.WriteLine();
Console.WriteLine("Summary Report:");
Console.WriteLine($"  localization         : {localizationDict.Count}");
Console.WriteLine($"  items                : {items.Count}");
Console.WriteLine($"  skills               : {skills.Count}");
Console.WriteLine($"  skill_effects        : {skillEffects.Count}");
Console.WriteLine($"  skill_sets           : {mergedSkillSets.Count}");
Console.WriteLine($"  skillset_combos      : {mergedCombos.Count}");
Console.WriteLine($"  quests               : {quests.Count}");
Console.WriteLine($"  npcs                 : {npcTemplates.Count}");
Console.WriteLine($"  safe_points          : {safePoints.Count}");
Console.WriteLine($"  static_npc_spawns    : {staticNpcSpawns.Count}");
Console.WriteLine($"  tutorial_steps       : {mergedTutorials.Count}");

if (dryRun)
{
    Console.WriteLine("Dry-run / inspect complete. No files were written.");
    return 0;
}

string serverDataDir = Path.Combine(repoRoot, "data", "server_data");
using var cts = new CancellationTokenSource();
ServerDataExportSummary summary = await ServerDataJsonExporter.ExportAllAsync(
    serverDataDir,
    skills,
    skillEffects,
    mergedSkillSets,
    mergedCombos,
    npcTemplates,
    items,
    quests,
    safePoints.Values.ToArray(),
    staticNpcSpawns.Values.ToArray(),
    mergedTutorials,
    mergedTutorialBps,
    localizationDict,
    cts.Token).ConfigureAwait(false);

Console.WriteLine();
Console.WriteLine($"Normalized JSON catalog exported to '{serverDataDir}':");
Console.WriteLine($"  skills.json          : {summary.Skills}");
Console.WriteLine($"  skill_effects.json   : {summary.SkillEffects}");
Console.WriteLine($"  skill_sets.json      : {summary.SkillSets}");
Console.WriteLine($"  skillset_combos.json : {summary.SkillSetCombos}");
Console.WriteLine($"  npcs.json            : {summary.Npcs}");
Console.WriteLine($"  items.json           : {summary.Items}");
Console.WriteLine($"  quests.json          : {summary.Quests}");
Console.WriteLine($"  spawns.json          : {summary.StaticNpcSpawns} spawns, {summary.SafePoints} safe points");
Console.WriteLine($"  tutorial_steps.json  : {summary.TutorialSteps}");
Console.WriteLine($"  localization.json    : {summary.Localization} (GmTool display names only)");

return 0;

static void InspectClientContainerLayout(string paksPath, string usmapPath, string aesKey)
{
    if (!Directory.Exists(paksPath))
    {
        Console.WriteLine($"  [ClientPaks] Directory not accessible from current environment: {paksPath}");
        return;
    }

    int pakCount = Directory.GetFiles(paksPath, "*.pak", SearchOption.AllDirectories).Length;
    int utocCount = Directory.GetFiles(paksPath, "*.utoc", SearchOption.AllDirectories).Length;
    int ucasCount = Directory.GetFiles(paksPath, "*.ucas", SearchOption.AllDirectories).Length;
    Console.WriteLine($"  [ClientPaks] Detected {pakCount} .pak, {utocCount} .utoc, {ucasCount} .ucas containers.");
    if (utocCount > 0 && !File.Exists(usmapPath))
    {
        Console.WriteLine($"  [ClientPaks] Unversioned Zen/IoStore (.utoc/.ucas) detected; place '{Path.GetFileName(usmapPath)}' in data/mappings/ for native CUE4Parse mounting, or place exported JSON dumps in data/client_dump/.");
    }

    if (string.IsNullOrWhiteSpace(aesKey))
    {
        Console.WriteLine("  [ClientPaks] DataImporter:AesKey is empty; reading pre-exported JSON assets from data/client_dump/ and data/raw/.");
    }
}

static void CollectMapped<TKey, TEntity>(
    IReadOnlyList<UnrealDataTableRow> rows,
    IDataTableAdapter<TEntity> adapter,
    LocalizationLookup resolveText,
    Dictionary<TKey, TEntity> destination,
    Func<TEntity, TKey> keySelector,
    string relativePath)
    where TKey : notnull
{
    int count = 0;
    foreach (UnrealDataTableRow row in rows)
    {
        TEntity? mapped = adapter.MapRow(row, resolveText);
        if (mapped is not null)
        {
            destination[keySelector(mapped)] = mapped;
            count++;
        }
    }

    Console.WriteLine($"  [{adapter.DatasetName}] {relativePath}: mapped {count}/{rows.Count} rows");
}

static string ResolveUsmapPath(string repoRoot, string primaryDumpDir, string? explicitUsmapArg, string? configuredUsmapPath)
{
    if (!string.IsNullOrWhiteSpace(explicitUsmapArg))
    {
        string explicitResolved = ResolveRepoRelative(repoRoot, explicitUsmapArg);
        if (File.Exists(explicitResolved))
        {
            return explicitResolved;
        }

        if (Directory.Exists(explicitResolved))
        {
            string? newest = Directory.GetFiles(explicitResolved, "*.usmap", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (newest is not null)
            {
                return newest;
            }
        }
    }

    string[] candidateDirs =
    [
        Path.Combine(primaryDumpDir, "Mappings"),
        Path.Combine(repoRoot, "data", "client_dump", "Mappings"),
        Path.Combine(repoRoot, "data", "mappings")
    ];

    if (!string.IsNullOrWhiteSpace(configuredUsmapPath))
    {
        string configuredResolved = ResolveRepoRelative(repoRoot, configuredUsmapPath);
        if (File.Exists(configuredResolved))
        {
            return configuredResolved;
        }

        if (Directory.Exists(configuredResolved))
        {
            string? newest = Directory.GetFiles(configuredResolved, "*.usmap", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (newest is not null)
            {
                return newest;
            }
        }
    }

    foreach (string dir in candidateDirs.Distinct(StringComparer.OrdinalIgnoreCase))
    {
        if (!Directory.Exists(dir))
        {
            continue;
        }

        string? newest = Directory.GetFiles(dir, "*.usmap", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (newest is not null)
        {
            return newest;
        }
    }

    return Path.Combine(primaryDumpDir, "Mappings", "mappings.usmap");
}

static string ResolveRepoRelative(string root, string configuredPath) =>
    Path.IsPathRooted(configuredPath)
        ? Path.GetFullPath(configuredPath)
        : Path.GetFullPath(Path.Combine(root, configuredPath));

static string ResolveRepoRoot()
{
    string dir = Directory.GetCurrentDirectory();
    if (File.Exists(Path.Combine(dir, "LibertyCore.sln")))
    {
        return dir;
    }

    string? probe = AppContext.BaseDirectory;
    while (!string.IsNullOrEmpty(probe))
    {
        if (File.Exists(Path.Combine(probe, "LibertyCore.sln")))
        {
            return probe;
        }

        probe = Path.GetDirectoryName(probe);
    }

    return dir;
}
