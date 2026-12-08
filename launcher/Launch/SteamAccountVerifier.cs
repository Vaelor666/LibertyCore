using System.Diagnostics;
using Microsoft.Win32;

namespace LibertyCore.Launcher.Launch;

/// <summary>
/// Indicates the active Steam AutoLoginUser matches LiveSteamAccountName.
/// </summary>
public sealed record SteamAccountMatched(string ActiveUser, string? SteamExePath);

/// <summary>
/// Indicates LiveSteamAccountName was not configured in launcher.json.
/// </summary>
public sealed record SteamAccountNotConfigured(string? ActiveUser, string? SteamExePath);

/// <summary>
/// Indicates HKCU\Software\Valve\Steam\AutoLoginUser differs from LiveSteamAccountName.
/// </summary>
public sealed record SteamAccountMismatch(string? ActiveUser, string ExpectedUser, string? SteamExePath);

/// <summary>
/// Closed C# 15 union for Steam test-account verification before live launches.
/// </summary>
public union SteamAccountCheckResult(SteamAccountMatched, SteamAccountNotConfigured, SteamAccountMismatch);

/// <summary>
/// Verifies HKCU\Software\Valve\Steam\AutoLoginUser before LivePassive launches so a primary
/// Steam account is not logged into live NCSoft servers accidentally.
/// </summary>
public static class SteamAccountVerifier
{
    private const string SteamRegistryPath = @"HKEY_CURRENT_USER\Software\Valve\Steam";
    private const string DefaultSteamExe = @"C:\Program Files (x86)\Steam\steam.exe";

    public static SteamAccountCheckResult CheckAccount(string? expectedAccountName)
    {
        (string? activeUser, string? steamExePath) = ReadSteamRegistry();
        string? expected = string.IsNullOrWhiteSpace(expectedAccountName) ? null : expectedAccountName.Trim();

        if (expected is null)
        {
            return new SteamAccountNotConfigured(activeUser, steamExePath);
        }

        if (string.Equals(activeUser, expected, StringComparison.OrdinalIgnoreCase))
        {
            return new SteamAccountMatched(activeUser!, steamExePath);
        }

        return new SteamAccountMismatch(activeUser, expected, steamExePath);
    }

    /// <summary>
    /// Prompts the user to verify/switch Steam accounts when LivePassive mode is starting.
    /// Returns true to proceed with game launch, or false to abort cleanly.
    /// </summary>
    public static bool ConfirmLiveSteamAccount(string? expectedAccountName)
    {
        while (true)
        {
            SteamAccountCheckResult result = CheckAccount(expectedAccountName);
            switch (result)
            {
                case SteamAccountMatched matched:
                    Console.WriteLine(
                        $"[Steam] Verified AutoLoginUser='{matched.ActiveUser}' matches LiveSteamAccountName.");
                    return true;

                case SteamAccountNotConfigured unconfigured:
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine(
                        $"[Steam] Warning: 'liveSteamAccountName' is empty in launcher.json (current AutoLoginUser='{unconfigured.ActiveUser ?? "<unknown>"}').");
                    Console.ResetColor();

                    if (Console.IsInputRedirected)
                    {
                        Console.Error.WriteLine("[Steam] Aborting non-interactive LivePassive launch until liveSteamAccountName is confirmed.");
                        return false;
                    }

                    Console.Write("Continue launching live with this Steam account? [y/N]: ");
                    string? answer = Console.ReadLine()?.Trim();
                    return answer is not null &&
                           (answer.Equals("y", StringComparison.OrdinalIgnoreCase) ||
                            answer.Equals("yes", StringComparison.OrdinalIgnoreCase));

                case SteamAccountMismatch mismatch:
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine(
                        $"[Steam] WARNING: Active Steam AutoLoginUser='{mismatch.ActiveUser ?? "<unset>"}' does NOT match LiveSteamAccountName='{mismatch.ExpectedUser}'!");
                    Console.ResetColor();

                    if (Console.IsInputRedirected)
                    {
                        Console.Error.WriteLine("[Steam] Aborting non-interactive LivePassive launch due to Steam account mismatch.");
                        return false;
                    }

                    Console.WriteLine("  [1] Launch steam.exe to switch accounts, then re-check");
                    Console.WriteLine("  [2] Launch anyway (ignore mismatch)");
                    Console.WriteLine("  [3] Abort");
                    Console.Write("Select action [1/2/3]: ");

                    string? choice = Console.ReadLine()?.Trim();
                    switch (choice)
                    {
                        case "1":
                            TryLaunchSteamClient(mismatch.SteamExePath);
                            Console.Write("Switch accounts in Steam, then press Enter to re-check AutoLoginUser...");
                            Console.ReadLine();
                            break;

                        case "2":
                            return true;

                        default:
                            return false;
                    }

                    break;
            }
        }
    }

    private static (string? ActiveUser, string? SteamExePath) ReadSteamRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return (null, null);
        }

        try
        {
            string? activeUser = Registry.GetValue(SteamRegistryPath, "AutoLoginUser", null) as string;
            string? steamExe = Registry.GetValue(SteamRegistryPath, "SteamExe", null) as string;
            if (string.IsNullOrWhiteSpace(steamExe) && File.Exists(DefaultSteamExe))
            {
                steamExe = DefaultSteamExe;
            }

            return (
                string.IsNullOrWhiteSpace(activeUser) ? null : activeUser.Trim(),
                string.IsNullOrWhiteSpace(steamExe) ? null : steamExe.Trim());
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Steam] Could not read HKCU\\Software\\Valve\\Steam: {ex.Message}");
            return (null, File.Exists(DefaultSteamExe) ? DefaultSteamExe : null);
        }
    }

    private static void TryLaunchSteamClient(string? steamExePath)
    {
        string? exe = !string.IsNullOrWhiteSpace(steamExePath) && File.Exists(steamExePath)
            ? steamExePath
            : File.Exists(DefaultSteamExe) ? DefaultSteamExe : null;

        if (exe is null)
        {
            Console.Error.WriteLine("[Steam] Could not locate steam.exe automatically; please open Steam manually.");
            return;
        }

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true
            });
            Console.WriteLine($"[Steam] Started {exe}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Steam] Failed to start steam.exe: {ex.Message}");
        }
    }
}
