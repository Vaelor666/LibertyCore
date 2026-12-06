param(
    [switch]$LaunchGmTool
)

$ErrorActionPreference = "Stop"

$repoRoot = $PSScriptRoot
$toggleHostsScript = Join-Path $repoRoot "scripts\toggle-hosts.ps1"

function Stop-LibertyCoreServices {
    param([System.Diagnostics.Process[]]$TrackedProcs = @())

    Write-Host "`nStopping all LibertyCore services..." -ForegroundColor Red

    # 1. Kill tracked dotnet process trees (/T kills child LibertyCore.*.exe processes too)
    foreach ($p in $TrackedProcs) {
        if ($p -and !$p.HasExited) {
            cmd /c "taskkill /PID $($p.Id) /T /F >nul 2>&1"
        }
    }

    # 2. Sweep any orphaned LibertyCore.*.exe processes by image name
    Get-Process -Name "LibertyCore*" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

    # 3. Sweep any stray dotnet.exe processes still running these project paths
    Get-CimInstance Win32_Process -Filter "Name = 'dotnet.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -match "LibertyCore\.(ControlApi|Gateway|World|PacketLogger)" } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

    # 4. Wait briefly for exited processes to release redirected logs/*.log file handles
    $deadline = (Get-Date).AddSeconds(4)
    while ((Get-Date) -lt $deadline) {
        $remainingExe = Get-Process -Name "LibertyCore*" -ErrorAction SilentlyContinue
        $remainingDotnet = Get-CimInstance Win32_Process -Filter "Name = 'dotnet.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.CommandLine -match "LibertyCore\.(ControlApi|Gateway|World|PacketLogger)" }
        if (-not $remainingExe -and -not $remainingDotnet) {
            break
        }
        Start-Sleep -Milliseconds 200
    }
    Start-Sleep -Milliseconds 200
}

function Restore-LiveHosts {
    if (Test-Path $toggleHostsScript) {
        & $toggleHostsScript -Mode live -AllowNonAdmin
    }
}

# Pre-clean any leftover processes before starting
Stop-LibertyCoreServices

Write-Host "Building LibertyCore solution..." -ForegroundColor Cyan
dotnet build LibertyCore.sln --nologo

New-Item -ItemType Directory -Force -Path "logs" | Out-Null

$services = @(
    @{ Name = "ControlApi";   Project = "src/LibertyCore.ControlApi";     Args = "";               Log = "logs/controlapi.log" },
    @{ Name = "Gateway";      Project = "src/LibertyCore.Gateway";        Args = "";               Log = "logs/gateway.log" },
    @{ Name = "World";        Project = "src/LibertyCore.World";          Args = "";               Log = "logs/world.log" },
    @{ Name = "PacketLogger"; Project = "tools/LibertyCore.PacketLogger"; Args = "-- --mode local"; Log = "logs/packetlogger.log" }
)

$procs = @()

# Ensure cleanup AND hosts restoration also run if the PowerShell window is closed via the X button
$exitEvent = Register-EngineEvent -SourceIdentifier PowerShell.Exiting -MessageData $toggleHostsScript -Action {
    Get-Process -Name "LibertyCore*" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    $scriptPath = $Event.MessageData
    if ($scriptPath -and (Test-Path $scriptPath)) {
        & $scriptPath -Mode live -AllowNonAdmin
    }
}

try {
    # Inject '# BEGIN LIBERTYCORE' ... '# END LIBERTYCORE' and flush DNS before starting services
    if (Test-Path $toggleHostsScript) {
        & $toggleHostsScript -Mode local -AllowNonAdmin
    }

    foreach ($svc in $services) {
        "" | Set-Content $svc.Log
        Write-Host "Starting $($svc.Name)..." -ForegroundColor Green
        $argList = "run --project $($svc.Project) --no-build $($svc.Args)".Trim()
        $p = Start-Process -FilePath "dotnet" `
            -ArgumentList $argList `
            -RedirectStandardOutput $svc.Log `
            -RedirectStandardError "$($svc.Log).err" `
            -NoNewWindow `
            -PassThru
        $procs += $p
        Start-Sleep -Milliseconds 800
    }

    if ($LaunchGmTool) {
        $gmExe = Join-Path $repoRoot "tools\LibertyCore.GmTool\bin\Debug\net11.0-windows\LibertyCore.GmTool.exe"
        if (Test-Path $gmExe) {
            Write-Host "Launching Solisium GM Console (LibertyCore.GmTool)..." -ForegroundColor Cyan
            $gmProc = Start-Process -FilePath $gmExe -PassThru
            $procs += $gmProc
        }
        else {
            Write-Warning "LibertyCore.GmTool.exe not found at '$gmExe'."
        }
    }

    Write-Host "`nAll 4 services running in this window. Press Ctrl+C (or close window) to stop all & restore Live hosts.`n" -ForegroundColor Yellow

    Get-Content -Path "logs/controlapi.log", "logs/gateway.log", "logs/world.log", "logs/packetlogger.log" -Wait -Tail 10
}
finally {
    Unregister-Event -SourceIdentifier PowerShell.Exiting -ErrorAction SilentlyContinue
    Stop-LibertyCoreServices -TrackedProcs $procs
    Restore-LiveHosts
}
