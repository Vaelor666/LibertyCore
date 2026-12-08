using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using LibertyCore.Launcher.Configuration;

namespace LibertyCore.Launcher.Launch;

/// <summary>
/// Launches Throne and Liberty through Steam URI protocol and monitors the spawned client process.
/// </summary>
public sealed record SteamUriLaunch(
    int SteamAppId,
    string ExpectedProcessName,
    TimeSpan SpawnTimeout,
    TimeSpan PollInterval);

/// <summary>
/// Launches TL.exe directly after writing steam_appid.txt next to the executable.
/// </summary>
public sealed record DirectExecutableLaunch(
    string GameExePath,
    int SteamAppId,
    string ExtraArgs,
    TimeSpan PollInterval,
    string? MergedCaBundlePath = null);

/// <summary>
/// Closed C# 15 union for game launch modes.
/// </summary>
public union LaunchMode(SteamUriLaunch, DirectExecutableLaunch);

/// <summary>
/// Game client exited normally.
/// </summary>
public sealed record GameExitedNormally(int? ExitCode, TimeSpan Runtime);

/// <summary>
/// Steam URI launch timed out waiting for the game process to appear.
/// </summary>
public sealed record GameSpawnTimedOut(string ProcessName, TimeSpan Waited);

/// <summary>
/// Launcher session was cancelled via Ctrl+C or shutdown signal.
/// </summary>
public sealed record LaunchCancelled(string Stage);

/// <summary>
/// Launch failed before a client process could be monitored.
/// </summary>
public sealed record LaunchFailed(string Reason);

/// <summary>
/// Closed C# 15 union for game launch outcomes.
/// </summary>
public union LaunchOutcome(GameExitedNormally, GameSpawnTimedOut, LaunchCancelled, LaunchFailed);

/// <summary>
/// Handles launching TL.exe (via Steam URI or directly) and waiting cleanly for process exit.
/// </summary>
public static class GameProcessRunner
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static LaunchMode BuildMode(LauncherConfig config, string? mergedCaBundlePath = null)
    {
        var pollInterval = TimeSpan.FromMilliseconds(config.ProcessPollIntervalMs);

        if (config.LaunchViaSteamUri)
        {
            string processName = Path.GetFileNameWithoutExtension(config.GameExePath);
            if (string.IsNullOrWhiteSpace(processName))
            {
                processName = "TL";
            }

            return new SteamUriLaunch(
                config.SteamAppId,
                processName,
                TimeSpan.FromSeconds(config.ProcessSpawnTimeoutSeconds),
                pollInterval);
        }

        return new DirectExecutableLaunch(
            config.GameExePath,
            config.SteamAppId,
            config.ExtraLaunchArgs,
            pollInterval,
            mergedCaBundlePath);
    }

    public static Task<LaunchOutcome> RunAsync(LaunchMode mode, CancellationToken cancellationToken) => mode switch
    {
        SteamUriLaunch steam => RunSteamUriAsync(steam, cancellationToken),
        DirectExecutableLaunch direct => RunDirectAsync(direct, cancellationToken)
    };

    private static async Task<LaunchOutcome> RunSteamUriAsync(
        SteamUriLaunch steam,
        CancellationToken cancellationToken)
    {
        HashSet<int> existingPids = GetProcessIdsByName(steam.ExpectedProcessName);
        string steamUri = $"steam://rungameid/{steam.SteamAppId}";

        Console.WriteLine($"[Launch] Starting via Steam URI: {steamUri}");
        try
        {
            using var uriProcess = Process.Start(new ProcessStartInfo
            {
                FileName = steamUri,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            return new LaunchFailed($"Failed to invoke Steam URI '{steamUri}': {ex.Message}");
        }

        Console.WriteLine(
            $"[Launch] Waiting up to {steam.SpawnTimeout.TotalSeconds:F0}s for '{steam.ExpectedProcessName}.exe' to spawn...");

        var spawnWatch = Stopwatch.StartNew();
        int? spawnedPid = null;

        while (spawnWatch.Elapsed < steam.SpawnTimeout)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new LaunchCancelled("waiting for game process spawn");
            }

            spawnedPid = FindNewProcessId(steam.ExpectedProcessName, existingPids);
            if (spawnedPid.HasValue)
            {
                break;
            }

            try
            {
                await Task.Delay(steam.PollInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new LaunchCancelled("waiting for game process spawn");
            }
        }

        if (!spawnedPid.HasValue)
        {
            return new GameSpawnTimedOut(steam.ExpectedProcessName, spawnWatch.Elapsed);
        }

        Console.WriteLine($"[Launch] Detected '{steam.ExpectedProcessName}' (PID {spawnedPid.Value}). Monitoring until exit...");
        return await WaitForProcessExitAsync(
            spawnedPid.Value,
            steam.ExpectedProcessName,
            steam.PollInterval,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<LaunchOutcome> RunDirectAsync(
        DirectExecutableLaunch direct,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(direct.GameExePath) || !File.Exists(direct.GameExePath))
        {
            return new LaunchFailed($"Game executable not found at '{direct.GameExePath}'.");
        }

        string? exeDir = Path.GetDirectoryName(direct.GameExePath);
        if (string.IsNullOrEmpty(exeDir))
        {
            return new LaunchFailed($"Invalid game executable directory for '{direct.GameExePath}'.");
        }

        string steamAppIdPath = Path.Combine(exeDir, "steam_appid.txt");
        try
        {
            File.WriteAllText(
                steamAppIdPath,
                direct.SteamAppId.ToString(CultureInfo.InvariantCulture),
                Utf8NoBom);
            Console.WriteLine($"[Launch] Wrote {steamAppIdPath} ({direct.SteamAppId})");
        }
        catch (Exception ex)
        {
            return new LaunchFailed($"Failed to write '{steamAppIdPath}': {ex.Message}");
        }

        Console.WriteLine($"[Launch] Starting directly: {direct.GameExePath}");
        Process? started;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = direct.GameExePath,
                Arguments = direct.ExtraArgs,
                WorkingDirectory = exeDir,
                UseShellExecute = false
            };

            if (!string.IsNullOrWhiteSpace(direct.MergedCaBundlePath))
            {
                startInfo.Environment["SSL_CERT_FILE"] = direct.MergedCaBundlePath;
                startInfo.Environment["CURL_CA_BUNDLE"] = direct.MergedCaBundlePath;
                Console.WriteLine($"[Launch] Set SSL_CERT_FILE & CURL_CA_BUNDLE -> {direct.MergedCaBundlePath}");
            }

            started = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            return new LaunchFailed($"Failed to start '{direct.GameExePath}': {ex.Message}");
        }

        if (started is null)
        {
            return new LaunchFailed($"Process.Start returned null for '{direct.GameExePath}'.");
        }

        using (started)
        {
            string processName = Path.GetFileNameWithoutExtension(direct.GameExePath);
            Console.WriteLine($"[Launch] Started '{processName}' (PID {started.Id}). Monitoring until exit...");
            return await WaitForKnownProcessExitAsync(
                started,
                processName,
                direct.PollInterval,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<LaunchOutcome> WaitForProcessExitAsync(
        int pid,
        string processName,
        TimeSpan pollInterval,
        CancellationToken cancellationToken)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return await WaitForKnownProcessExitAsync(process, processName, pollInterval, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            return new GameExitedNormally(null, TimeSpan.Zero);
        }
        catch (Win32Exception)
        {
            return await PollForPidExitAsync(pid, processName, pollInterval, Stopwatch.StartNew(), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<LaunchOutcome> WaitForKnownProcessExitAsync(
        Process process,
        string processName,
        TimeSpan pollInterval,
        CancellationToken cancellationToken)
    {
        var runtime = Stopwatch.StartNew();

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            int? exitCode = TryReadExitCode(process);
            return new GameExitedNormally(exitCode, runtime.Elapsed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new LaunchCancelled("monitoring running game process");
        }
        catch (Win32Exception)
        {
            Console.WriteLine(
                $"[Launch] Protected handle on '{processName}' (PID {process.Id}); falling back to process polling.");
            return await PollForPidExitAsync(process.Id, processName, pollInterval, runtime, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<LaunchOutcome> PollForPidExitAsync(
        int pid,
        string processName,
        TimeSpan pollInterval,
        Stopwatch runtime,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!IsProcessAlive(pid, processName))
            {
                return new GameExitedNormally(null, runtime.Elapsed);
            }

            try
            {
                await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new LaunchCancelled("monitoring running game process");
            }
        }

        return new LaunchCancelled("monitoring running game process");
    }

    private static HashSet<int> GetProcessIdsByName(string processName)
    {
        var pids = new HashSet<int>();
        foreach (Process proc in Process.GetProcessesByName(processName))
        {
            using (proc)
            {
                pids.Add(proc.Id);
            }
        }

        return pids;
    }

    private static int? FindNewProcessId(string processName, HashSet<int> baselinePids)
    {
        foreach (Process proc in Process.GetProcessesByName(processName))
        {
            using (proc)
            {
                if (!baselinePids.Contains(proc.Id))
                {
                    return proc.Id;
                }
            }
        }

        return null;
    }

    private static bool IsProcessAlive(int pid, string processName)
    {
        foreach (Process proc in Process.GetProcessesByName(processName))
        {
            using (proc)
            {
                if (proc.Id == pid)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static int? TryReadExitCode(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitCode : null;
        }
        catch
        {
            return null;
        }
    }
}
