using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using LibertyCore.Launcher.Configuration;

namespace LibertyCore.Launcher.Hosts;

/// <summary>
/// Manages temporary /32 IPv4 aliases on Windows Loopback Pseudo-Interface 1 (ifIndex 1)
/// so direct-IP TCP connections (e.g. Gate server) route locally without altering physical adapters.
/// </summary>
public sealed class LoopbackAliasManager
{
    private const int LoopbackInterfaceIndex = 1;
    private static readonly string[] KnownGateCleanupIps = ["193.203.4.8", "206.127.147.8"];
    private readonly Lock _syncLock = new();
    private readonly HashSet<string> _appliedIps = new(StringComparer.OrdinalIgnoreCase);

    public void ApplyAliases(IEnumerable<LoopbackIpAlias> aliases)
    {
        lock (_syncLock)
        {
            foreach (LoopbackIpAlias alias in aliases)
            {
                if (!TryValidateDirectIpv4(alias.Ip, out string validatedIp))
                {
                    if (alias.Enabled && !string.IsNullOrWhiteSpace(alias.Ip))
                    {
                        Console.Error.WriteLine($"[Loopback] Skipping invalid or reserved alias IP '{alias.Ip}'.");
                    }

                    continue;
                }

                if (!alias.Enabled)
                {
                    // Remove any leftover alias from a previous run when disabled in launcher.json.
                    RemoveAliasIfPresent(validatedIp);
                    continue;
                }

                string checkScript =
                    $"$existing = Get-NetIPAddress -InterfaceIndex {LoopbackInterfaceIndex} -IPAddress '{validatedIp}' -ErrorAction SilentlyContinue; " +
                    $"if ($null -eq $existing) {{ New-NetIPAddress -InterfaceIndex {LoopbackInterfaceIndex} -IPAddress '{validatedIp}' -PrefixLength 32 -SkipAsSource $true -ErrorAction Stop | Out-Null; Write-Output 'ADDED' }} else {{ Write-Output 'EXISTS' }}";

                (int exitCode, string stdout, string stderr) = RunPowerShell(checkScript);
                if (exitCode != 0)
                {
                    Console.Error.WriteLine(
                        $"[Loopback] Failed adding {validatedIp}/32 on InterfaceIndex {LoopbackInterfaceIndex}: {stderr.Trim()}");
                    continue;
                }

                _appliedIps.Add(validatedIp);
                string desc = string.IsNullOrWhiteSpace(alias.Description) ? string.Empty : $" ({alias.Description})";
                Console.WriteLine(
                    $"[Loopback] Alias {validatedIp}/32 {stdout.Trim().ToLowerInvariant()} on Loopback Pseudo-Interface {LoopbackInterfaceIndex}{desc}");
            }
        }
    }

    public void Cleanup(LauncherConfig? config = null)
    {
        lock (_syncLock)
        {
            var targets = new HashSet<string>(_appliedIps, StringComparer.OrdinalIgnoreCase);
            if (config is not null)
            {
                foreach (LoopbackIpAlias alias in config.LoopbackIpAliases)
                {
                    if (TryValidateDirectIpv4(alias.Ip, out string validatedIp))
                    {
                        targets.Add(validatedIp);
                    }
                }
            }

            foreach (string knownIp in KnownGateCleanupIps)
            {
                targets.Add(knownIp);
            }

            foreach (string ip in targets)
            {
                RemoveAliasIfPresent(ip);
            }

            _appliedIps.Clear();
        }
    }

    private static void RemoveAliasIfPresent(string ip)
    {
        string removeScript =
            $"if ($null -ne (Get-NetIPAddress -InterfaceIndex {LoopbackInterfaceIndex} -IPAddress '{ip}' -ErrorAction SilentlyContinue)) {{ " +
            $"Remove-NetIPAddress -InterfaceIndex {LoopbackInterfaceIndex} -IPAddress '{ip}' -Confirm:$false -ErrorAction SilentlyContinue; Write-Output 'REMOVED' }}";

        (int exitCode, string stdout, string stderr) = RunPowerShell(removeScript);
        if (exitCode != 0 && !string.IsNullOrWhiteSpace(stderr))
        {
            Console.Error.WriteLine($"[Loopback] Cleanup warning for {ip}: {stderr.Trim()}");
        }
        else if (stdout.Contains("REMOVED", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"[Loopback] Removed {ip}/32 from Loopback Pseudo-Interface {LoopbackInterfaceIndex}");
        }
    }

    private static bool TryValidateDirectIpv4(string rawIp, out string normalizedIp)
    {
        normalizedIp = string.Empty;
        if (!IPAddress.TryParse(rawIp?.Trim(), out IPAddress? ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        byte[] bytes = ip.GetAddressBytes();
        if (bytes[0] == 127 || IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any))
        {
            return false;
        }

        normalizedIp = ip.ToString();
        return true;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPowerShell(string script)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -Command \"{script.Replace("\"", "\\\"")}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }
}
