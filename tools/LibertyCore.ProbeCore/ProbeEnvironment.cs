using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Usmap;

namespace LibertyCore.ProbeCore;

public delegate string? LocalizationLookup(string? key);

/// <summary>
/// Shared workspace, `.usmap` mapping discovery, and probe output path resolution for
/// <c>TLClientProbe</c>, <c>AssetProbe</c>, <c>WorldProbe</c>, <c>TerrainProbe</c>, and <c>NavProbe</c>.
/// </summary>
public static class ProbeEnvironment
{
    public const string DefaultClientPaksPath =
        @"C:\Program Files (x86)\Steam\steamapps\common\Throne and Liberty\TL\Content\Paks";

    public const string DefaultClientAesKey =
        "0x005F3903E2E5C5A1B85442C196F2D18321D7203F38E4E19812FEFE17AD26440C";

    public const string DefaultClientExePath =
        @"C:\Program Files (x86)\Steam\steamapps\common\Throne and Liberty\TL\Binaries\Win64\TL.exe";

    public static string ResolveRepoRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            DirectoryInfo? dir = new(start);
            for (int depth = 0; depth < 8 && dir is not null; depth++)
            {
                if (File.Exists(Path.Combine(dir.FullName, "LibertyCore.sln")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }
        }

        return Directory.GetCurrentDirectory();
    }

    /// <summary>
    /// Auto-discovers the newest <c>.usmap</c> schema mapping file checking
    /// <c>research/local/tooling/mappings/*.usmap</c> first, then <c>tools/mappings/</c>,
    /// <c>data/client_dump/Mappings/</c>, and <c>data/mappings/</c>.
    /// </summary>
    public static string ResolveUsmapPath(string repoRoot, string? explicitUsmapArg = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitUsmapArg))
        {
            string resolved = Path.IsPathRooted(explicitUsmapArg)
                ? explicitUsmapArg
                : Path.GetFullPath(Path.Combine(repoRoot, explicitUsmapArg));
            if (File.Exists(resolved))
            {
                return resolved;
            }

            if (Directory.Exists(resolved))
            {
                string? newest = FindNewestUsmap(resolved);
                if (newest is not null) return newest;
            }
        }

        string[] candidateDirs =
        [
            Path.Combine(repoRoot, "research", "local", "tooling", "mappings"),
            Path.Combine(repoRoot, "tools", "mappings"),
            Path.Combine(repoRoot, "data", "client_dump", "Mappings"),
            Path.Combine(repoRoot, "data", "mappings")
        ];

        foreach (string dir in candidateDirs)
        {
            string? newest = FindNewestUsmap(dir);
            if (newest is not null)
            {
                return newest;
            }
        }

        return Path.Combine(repoRoot, "research", "local", "tooling", "mappings", "ThroneAndLiberty.usmap");
    }

    public static ITypeMappingsProvider? CreateUsmapProvider(string usmapPath) =>
        File.Exists(usmapPath) ? new FileUsmapTypeMappingsProvider(usmapPath) : null;

    public static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static string? FindNewestUsmap(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        return Directory.GetFiles(dir, "*.usmap", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }
}
