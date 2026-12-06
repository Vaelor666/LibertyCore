using System.Diagnostics;
using System.Security.Principal;

namespace LibertyCore.PacketLogger.Capture;

/// <summary>
/// Runs an automated passive Windows pktmon full-payload (--pkt-size 0) capture against configured
/// live server TCP ports without binding local MITM listeners.
/// </summary>
public static class PktmonCaptureRunner
{
    private const string TargetProcessName = "TL";
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    public static async Task<int> RunAsync(
        IReadOnlyList<int> configuredPorts,
        string capturesDirectory,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("[LivePassive] Windows pktmon capture is only supported on Windows.");
            return 1;
        }

        if (!IsRunningAsAdministrator())
        {
            Console.Error.WriteLine("[LivePassive] Administrator elevation is required to run Windows pktmon.");
            Console.Error.WriteLine("Please re-run LibertyCore.PacketLogger --mode live from an elevated terminal.");
            return 1;
        }

        int[] ports = configuredPorts
            .Where(p => p is >= 1 and <= 65535)
            .Distinct()
            .ToArray();

        if (ports.Length == 0)
        {
            ports = [10000];
        }

        string portTag = string.Join("-", ports);
        string tempEtlPath = Path.Combine(capturesDirectory, $"tcp_{portTag}_live.etl");
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string outputPcapngPath = Path.Combine(capturesDirectory, $"tcp_{portTag}_live_{timestamp}.pcapng");

        // Ensure no stale pktmon session or leftover temp ETL blocks startup.
        await RunPktmonAsync(["stop"], CancellationToken.None).ConfigureAwait(false);
        await RunPktmonAsync(["filter", "remove"], CancellationToken.None).ConfigureAwait(false);
        TryDeleteFile(tempEtlPath);

        foreach (int port in ports)
        {
            (int code, _, string stderr) = await RunPktmonAsync(
                ["filter", "add", $"LibertyCore_{port}", "-p", port.ToString(), "-t", "TCP"],
                cancellationToken).ConfigureAwait(false);

            if (code != 0)
            {
                Console.Error.WriteLine($"[LivePassive] Failed adding pktmon TCP port {port} filter: {stderr}");
                await RunPktmonAsync(["filter", "remove"], CancellationToken.None).ConfigureAwait(false);
                return 1;
            }

            Console.WriteLine($"[LivePassive] Added pktmon filter: TCP port {port}");
        }

        bool started = false;
        try
        {
            (int startCode, string startOut, string startErr) = await RunPktmonAsync(
                ["start", "--capture", "--pkt-size", "0", "-f", tempEtlPath],
                cancellationToken).ConfigureAwait(false);

            if (startCode != 0)
            {
                Console.Error.WriteLine(
                    $"[LivePassive] Failed to start pktmon capture (exit {startCode}): {startErr} {startOut}".Trim());
                return 1;
            }

            started = true;
            Console.WriteLine($"[LivePassive] pktmon capture active (--pkt-size 0) -> {tempEtlPath}");
            Console.WriteLine(
                $"[LivePassive] Monitoring '{TargetProcessName}.exe' (launch via LibertyCore.Launcher --mode live; press Ctrl+C to stop manually)...");

            await WaitForGameExitOrCancelAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (started)
            {
                Console.WriteLine("[LivePassive] Stopping pktmon capture...");
                await RunPktmonAsync(["stop"], CancellationToken.None).ConfigureAwait(false);

                if (File.Exists(tempEtlPath))
                {
                    (int convCode, string convOut, string convErr) = await RunPktmonAsync(
                        ["etl2pcap", tempEtlPath, "-o", outputPcapngPath],
                        CancellationToken.None).ConfigureAwait(false);

                    if (convCode == 0 && File.Exists(outputPcapngPath))
                    {
                        var info = new FileInfo(outputPcapngPath);
                        Console.WriteLine(
                            $"[LivePassive] Saved untruncated capture ({info.Length:N0} bytes): {outputPcapngPath}");
                        TryDeleteFile(tempEtlPath);
                    }
                    else
                    {
                        Console.Error.WriteLine(
                            $"[LivePassive] pktmon etl2pcap failed (exit {convCode}): {convErr} {convOut}".Trim());
                        Console.Error.WriteLine($"[LivePassive] Temporary ETL preserved at: {tempEtlPath}");
                    }
                }
                else
                {
                    Console.WriteLine("[LivePassive] No ETL capture file was created by pktmon.");
                }
            }

            await RunPktmonAsync(["filter", "remove"], CancellationToken.None).ConfigureAwait(false);
            Console.WriteLine("[LivePassive] Cleared pktmon filters.");
        }

        return 0;
    }

    private static async Task WaitForGameExitOrCancelAsync(CancellationToken cancellationToken)
    {
        bool seenGameProcess = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            int[] pids = GetRunningTargetPids();
            if (pids.Length > 0)
            {
                if (!seenGameProcess)
                {
                    seenGameProcess = true;
                    Console.WriteLine(
                        $"[LivePassive] Detected {TargetProcessName}.exe (PID {string.Join(", ", pids)}). Capturing until exit or Ctrl+C...");
                }
            }
            else if (seenGameProcess)
            {
                Console.WriteLine($"[LivePassive] {TargetProcessName}.exe exited.");
                break;
            }

            try
            {
                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static int[] GetRunningTargetPids()
    {
        Process[] procs = Process.GetProcessesByName(TargetProcessName);
        var pids = new int[procs.Length];
        for (int i = 0; i < procs.Length; i++)
        {
            using (procs[i])
            {
                pids[i] = procs[i].Id;
            }
        }

        return pids;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPktmonAsync(
        IReadOnlyList<string> args,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "pktmon",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi);
        if (process is null)
        {
            return (-1, string.Empty, "Failed to start pktmon process.");
        }

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        return (process.ExitCode, stdout.Trim(), stderr.Trim());
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[LivePassive] Warning: could not delete '{path}': {ex.Message}");
        }
    }

    private static bool IsRunningAsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }
}
