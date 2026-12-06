using System.Security.Cryptography.X509Certificates;
using System.Text;
using LibertyCore.Launcher.Configuration;

namespace LibertyCore.Launcher.Security;

/// <summary>
/// Indicates the local CA PEM files and optional game .pem bundles were prepared cleanly.
/// </summary>
public sealed record CaBundleReady(
    string DevPemPath,
    string MergedBundlePath,
    int RootCertCount,
    IReadOnlyList<string> PatchedGamePemFiles);

/// <summary>
/// Indicates the ControlApi public dev certificate has not been generated yet.
/// </summary>
public sealed record CaBundleMissingCert(string ExpectedCertPath);

/// <summary>
/// Indicates CA bundle preparation failed.
/// </summary>
public sealed record CaBundleFailed(string Reason);

/// <summary>
/// Closed C# 15 union for CA bundle preparation outcomes.
/// </summary>
public union CaBundleResult(CaBundleReady, CaBundleMissingCert, CaBundleFailed);

/// <summary>
/// Exports libertycore-dev.cer to Base64 PEM, merges it with system root CAs,
/// and optionally appends it to game content .pem bundles with .bak backups.
/// </summary>
public sealed class CaBundleManager
{
    public const string BeginMarker = "# BEGIN LIBERTYCORE CA";
    public const string EndMarker = "# END LIBERTYCORE CA";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _syncLock = new();
    private readonly HashSet<string> _patchedFiles = new(StringComparer.OrdinalIgnoreCase);

    public CaBundleResult Prepare(LauncherConfig config, string workspaceRoot, bool patchGamePems)
    {
        lock (_syncLock)
        {
            try
            {
                string devCertPath = LauncherConfigLoader.ResolvePathFromWorkspace(config.DevCertPath, workspaceRoot);
                if (!File.Exists(devCertPath))
                {
                    string legacyCertPath = LauncherConfigLoader.ResolvePathFromWorkspace(
                        "captures/certs/libertycore-dev.cer",
                        workspaceRoot);

                    if (File.Exists(legacyCertPath))
                    {
                        Console.Error.WriteLine(
                            $"[CA] Warning: '{devCertPath}' not found; falling back to legacy '{legacyCertPath}'. Start LibertyCore.ControlApi first to generate the 2-tier Root CA.");
                        devCertPath = legacyCertPath;
                    }
                    else
                    {
                        return new CaBundleMissingCert(devCertPath);
                    }
                }

                string mergedPath = LauncherConfigLoader.ResolvePathFromWorkspace(config.MergedCaBundlePath, workspaceRoot);
                string certsDir = Path.GetDirectoryName(mergedPath) ?? Path.GetDirectoryName(devCertPath) ?? ".";
                Directory.CreateDirectory(certsDir);

                string devPemPath = Path.ChangeExtension(devCertPath, ".pem");
                using X509Certificate2 devCert = X509CertificateLoader.LoadCertificateFromFile(devCertPath);
                string devPem = devCert.ExportCertificatePem();
                File.WriteAllText(devPemPath, devPem + Environment.NewLine, Utf8NoBom);

                (string mergedContent, int rootCount) = BuildMergedBundle(devCert, devPem);
                File.WriteAllText(mergedPath, mergedContent, Utf8NoBom);

                var patchedList = new List<string>();
                if (patchGamePems)
                {
                    string? gameRoot = ResolveGameContentRoot(config.GameExePath);
                    if (gameRoot is not null)
                    {
                        foreach (string pemFile in EnumerateCandidatePemFiles(gameRoot))
                        {
                            if (TryPatchPemFile(pemFile, devPem))
                            {
                                _patchedFiles.Add(pemFile);
                                patchedList.Add(pemFile);
                            }
                        }
                    }
                }

                return new CaBundleReady(devPemPath, mergedPath, rootCount, patchedList);
            }
            catch (Exception ex)
            {
                return new CaBundleFailed(ex.Message);
            }
        }
    }

    public void Cleanup(LauncherConfig? config = null)
    {
        lock (_syncLock)
        {
            var targets = new HashSet<string>(_patchedFiles, StringComparer.OrdinalIgnoreCase);
            if (config is not null)
            {
                string? gameRoot = ResolveGameContentRoot(config.GameExePath);
                if (gameRoot is not null)
                {
                    foreach (string pemFile in EnumerateCandidatePemFiles(gameRoot))
                    {
                        targets.Add(pemFile);
                    }
                }
            }

            foreach (string pemFile in targets)
            {
                try
                {
                    if (!File.Exists(pemFile))
                    {
                        continue;
                    }

                    string content = File.ReadAllText(pemFile, Utf8NoBom);
                    (string cleaned, bool removed) = StripLibertyCoreCaBlock(content);
                    if (removed)
                    {
                        File.WriteAllText(pemFile, cleaned, Utf8NoBom);
                        Console.WriteLine($"[CA] Removed LibertyCore CA entry from {pemFile}");
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[CA] Cleanup warning for '{pemFile}': {ex.Message}");
                }
            }

            _patchedFiles.Clear();
        }
    }

    public static (string CleanedContent, bool RemovedExistingBlock) StripLibertyCoreCaBlock(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return (string.Empty, false);
        }

        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');
        var kept = new List<string>(lines.Length);
        bool inside = false;
        bool removed = false;

        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (!inside && trimmed.Equals(BeginMarker, StringComparison.OrdinalIgnoreCase))
            {
                inside = true;
                removed = true;
                continue;
            }

            if (inside)
            {
                if (trimmed.Equals(EndMarker, StringComparison.OrdinalIgnoreCase))
                {
                    inside = false;
                }

                continue;
            }

            kept.Add(line);
        }

        if (!removed)
        {
            return (content, false);
        }

        while (kept.Count > 0 && string.IsNullOrWhiteSpace(kept[^1]))
        {
            kept.RemoveAt(kept.Count - 1);
        }

        string result = kept.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, kept) + Environment.NewLine;

        return (result, true);
    }

    private static (string BundlePem, int RootCount) BuildMergedBundle(X509Certificate2 devCert, string devPem)
    {
        var sb = new StringBuilder(256 * 1024);
        sb.AppendLine("# LibertyCore Merged Root CA Bundle");
        sb.AppendLine($"# Generated: {DateTimeOffset.UtcNow:O}");
        sb.AppendLine();

        var seenThumbprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            devCert.Thumbprint
        };

        int rootCount = 0;
        if (OperatingSystem.IsWindows())
        {
            foreach (StoreLocation location in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
            {
                try
                {
                    using var store = new X509Store(StoreName.Root, location);
                    store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

                    foreach (X509Certificate2 cert in store.Certificates)
                    {
                        using (cert)
                        {
                            if (!seenThumbprints.Add(cert.Thumbprint))
                            {
                                continue;
                            }

                            sb.AppendLine($"# {cert.Subject}");
                            sb.AppendLine(cert.ExportCertificatePem());
                            rootCount++;
                        }
                    }
                }
                catch
                {
                    // Skip inaccessible certificate store locations.
                }
            }
        }

        sb.AppendLine(BeginMarker);
        sb.AppendLine($"# {devCert.Subject}");
        sb.AppendLine(devPem);
        sb.AppendLine(EndMarker);

        return (sb.ToString(), rootCount);
    }

    private static bool TryPatchPemFile(string pemFilePath, string devPem)
    {
        string content = File.ReadAllText(pemFilePath, Utf8NoBom);
        if (!content.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal)
            || content.Contains("PRIVATE KEY", StringComparison.Ordinal))
        {
            return false;
        }

        (string cleaned, _) = StripLibertyCoreCaBlock(content);
        string backupPath = pemFilePath + ".bak";
        if (!File.Exists(backupPath))
        {
            File.WriteAllText(backupPath, cleaned, Utf8NoBom);
            Console.WriteLine($"[CA] Created backup: {backupPath}");
        }

        var sb = new StringBuilder(cleaned.Length + devPem.Length + 64);
        sb.Append(cleaned);
        if (!string.IsNullOrEmpty(cleaned) && !cleaned.EndsWith('\n'))
        {
            sb.Append(Environment.NewLine);
        }

        sb.AppendLine();
        sb.AppendLine(BeginMarker);
        sb.AppendLine(devPem);
        sb.AppendLine(EndMarker);

        File.WriteAllText(pemFilePath, sb.ToString(), Utf8NoBom);
        Console.WriteLine($"[CA] Appended libertycore-dev.pem to {pemFilePath}");
        return true;
    }

    private static string? ResolveGameContentRoot(string gameExePath)
    {
        if (string.IsNullOrWhiteSpace(gameExePath))
        {
            return null;
        }

        string? binDir = Path.GetDirectoryName(gameExePath);
        if (string.IsNullOrEmpty(binDir) || !Directory.Exists(binDir))
        {
            return null;
        }

        // Walk up from TL\Binaries\Win64 to the Throne and Liberty install root when present.
        var dir = new DirectoryInfo(binDir);
        for (int i = 0; i < 3 && dir.Parent is not null; i++)
        {
            if (dir.Name.Equals("Throne and Liberty", StringComparison.OrdinalIgnoreCase))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return dir.Parent?.FullName ?? binDir;
    }

    private static IEnumerable<string> EnumerateCandidatePemFiles(string rootDir)
    {
        if (!Directory.Exists(rootDir))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(rootDir, "*.pem", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true
            }).ToArray();
        }
        catch
        {
            return [];
        }
    }
}
