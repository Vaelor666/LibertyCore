using System.Diagnostics;
using System.Net;
using System.Security.Principal;
using System.Text;
using LibertyCore.Launcher.Configuration;

namespace LibertyCore.Launcher.Hosts;

/// <summary>
/// Manages safe, reversible Windows hosts file redirection for LibertyCore.
/// </summary>
public sealed class HostsFileManager(string? hostsFilePath = null)
{
    public const string BeginMarker = "# BEGIN LIBERTYCORE";
    public const string EndMarker = "# END LIBERTYCORE";
    public const string BackupFileName = "hosts.libertycore.bak";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _syncLock = new();
    private bool _hasAppliedMappings;

    public string HostsFilePath { get; } = string.IsNullOrWhiteSpace(hostsFilePath)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts")
        : hostsFilePath;

    public string BackupFilePath => Path.Combine(
        Path.GetDirectoryName(HostsFilePath) ?? ".",
        BackupFileName);

    public static bool IsRunningAsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static List<HostMapping> ValidateMappings(IReadOnlyList<HostMapping> mappings)
    {
        var validMappings = new List<HostMapping>();

        foreach (HostMapping mapping in mappings)
        {
            if (!mapping.Enabled)
            {
                continue;
            }

            if (!IPAddress.TryParse(mapping.Ip?.Trim(), out IPAddress? parsedIp))
            {
                throw new InvalidDataException($"Invalid IP address in hostMappings: '{mapping.Ip}'.");
            }

            string domain = mapping.Domain?.Trim() ?? string.Empty;
            if (!IsValidDomain(domain))
            {
                throw new InvalidDataException($"Invalid domain name in hostMappings: '{mapping.Domain}'.");
            }

            validMappings.Add(new HostMapping
            {
                Ip = parsedIp.ToString(),
                Domain = domain,
                Enabled = true
            });
        }

        return validMappings;
    }

    public static (string CleanedContent, bool RemovedExistingBlock) StripLibertyCoreBlock(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return (string.Empty, false);
        }

        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');

        var keptLines = new List<string>(lines.Length);
        bool insideBlock = false;
        bool removed = false;

        foreach (string line in lines)
        {
            string trimmed = line.Trim();

            if (!insideBlock && trimmed.Equals(BeginMarker, StringComparison.OrdinalIgnoreCase))
            {
                insideBlock = true;
                removed = true;
                continue;
            }

            if (insideBlock)
            {
                if (trimmed.Equals(EndMarker, StringComparison.OrdinalIgnoreCase))
                {
                    insideBlock = false;
                }

                continue;
            }

            keptLines.Add(line);
        }

        if (!removed)
        {
            return (content, false);
        }

        while (keptLines.Count > 0 && string.IsNullOrWhiteSpace(keptLines[^1]))
        {
            keptLines.RemoveAt(keptLines.Count - 1);
        }

        string cleaned = keptLines.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, keptLines) + Environment.NewLine;

        return (cleaned, true);
    }

    public void ApplyMappings(IReadOnlyList<HostMapping> rawMappings)
    {
        List<HostMapping> validMappings = ValidateMappings(rawMappings);

        lock (_syncLock)
        {
            EnsureHostsDirectoryExists();

            string originalContent = File.Exists(HostsFilePath)
                ? File.ReadAllText(HostsFilePath, Utf8NoBom)
                : string.Empty;

            (string cleanedContent, bool removedStaleBlock) = StripLibertyCoreBlock(originalContent);
            if (removedStaleBlock)
            {
                Console.WriteLine("[Hosts] Removed leftover LibertyCore block from a previous session.");
            }

            File.WriteAllText(BackupFilePath, cleanedContent, Utf8NoBom);
            Console.WriteLine($"[Hosts] Backup written to {BackupFilePath}");

            if (validMappings.Count == 0)
            {
                if (removedStaleBlock)
                {
                    File.WriteAllText(HostsFilePath, cleanedContent, Utf8NoBom);
                    FlushDns();
                }

                Console.WriteLine("[Hosts] No enabled hostMappings found; skipping hosts injection.");
                _hasAppliedMappings = false;
                return;
            }

            var sb = new StringBuilder(cleanedContent.Length + 256);
            if (!string.IsNullOrEmpty(cleanedContent))
            {
                sb.Append(cleanedContent);
                if (!cleanedContent.EndsWith('\n'))
                {
                    sb.Append(Environment.NewLine);
                }

                sb.Append(Environment.NewLine);
            }

            sb.AppendLine(BeginMarker);
            foreach (HostMapping mapping in validMappings)
            {
                sb.AppendLine($"{mapping.Ip,-15} {mapping.Domain}");
            }
            sb.AppendLine(EndMarker);

            File.WriteAllText(HostsFilePath, sb.ToString(), Utf8NoBom);
            _hasAppliedMappings = true;

            Console.WriteLine($"[Hosts] Injected {validMappings.Count} mapping(s) into {HostsFilePath}");
            FlushDns();
        }
    }

    public void Cleanup()
    {
        lock (_syncLock)
        {
            try
            {
                if (!File.Exists(HostsFilePath))
                {
                    return;
                }

                string currentContent = File.ReadAllText(HostsFilePath, Utf8NoBom);
                (string cleanedContent, bool removedBlock) = StripLibertyCoreBlock(currentContent);

                if (removedBlock)
                {
                    File.WriteAllText(HostsFilePath, cleanedContent, Utf8NoBom);
                    Console.WriteLine($"[Hosts] Removed LibertyCore mappings from {HostsFilePath}");
                    FlushDns();
                }
                else if (_hasAppliedMappings)
                {
                    FlushDns();
                }

                _hasAppliedMappings = false;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[Hosts] Cleanup warning: {ex.Message}");
            }
        }
    }

    public static void FlushDns()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "ipconfig",
                Arguments = "/flushdns",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });

            if (process is null)
            {
                Console.Error.WriteLine("[DNS] Warning: Failed to start ipconfig /flushdns.");
                return;
            }

            if (!process.WaitForExit(5000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore kill failures on timed-out ipconfig.
                }

                Console.Error.WriteLine("[DNS] Warning: ipconfig /flushdns timed out.");
                return;
            }

            if (process.ExitCode == 0)
            {
                Console.WriteLine("[DNS] Flushed Windows DNS resolver cache (ipconfig /flushdns).");
            }
            else
            {
                string err = process.StandardError.ReadToEnd().Trim();
                Console.Error.WriteLine($"[DNS] ipconfig /flushdns exited with code {process.ExitCode}: {err}");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[DNS] Failed to run ipconfig /flushdns: {ex.Message}");
        }
    }

    private void EnsureHostsDirectoryExists()
    {
        string? dir = Path.GetDirectoryName(HostsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static bool IsValidDomain(string domain)
    {
        if (string.IsNullOrWhiteSpace(domain) || domain.Length > 253)
        {
            return false;
        }

        foreach (char ch in domain)
        {
            if (char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_')
            {
                continue;
            }

            return false;
        }

        return true;
    }
}
