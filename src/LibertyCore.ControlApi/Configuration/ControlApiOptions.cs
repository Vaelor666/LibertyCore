namespace LibertyCore.ControlApi.Configuration;

/// <summary>
/// Configuration settings for <see cref="LibertyCore.ControlApi"/> request capture and TLS behavior.
/// </summary>
public sealed class ControlApiOptions
{
    public const string SectionName = "ControlApi";

    public string CapturesDirectory { get; set; } = "captures";

    public int MaxCaptureBodyBytes { get; set; } = 1_048_576;

    public string? HttpsCertificatePath { get; set; }

    public string? HttpsCertificatePassword { get; set; }

    public string? RedisConnectionString { get; set; }

    public bool RecordMissingBootstrapAssets { get; set; } = true;

    public int UpstreamTimeoutSeconds { get; set; } = 10;

    public Dictionary<string, string> UpstreamBootstrapHosts { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mobileappconfig.g.nc.com"] = "216.107.253.9",
        ["lagavulin.ncsoft.com"] = "3.175.115.50"
    };

    public static string ResolveCapturesDirectory(string configuredPath)
    {
        string target = string.IsNullOrWhiteSpace(configuredPath) ? "captures" : configuredPath;
        string resolved = Path.IsPathRooted(target)
            ? Path.GetFullPath(target)
            : Path.GetFullPath(Path.Combine(ResolveWorkspaceRoot(), target));

        Directory.CreateDirectory(resolved);
        return resolved;
    }

    private static string ResolveWorkspaceRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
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
}
