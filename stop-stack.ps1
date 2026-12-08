$ErrorActionPreference = "Stop"

$repoRoot = $PSScriptRoot
$toggleHostsScript = Join-Path $repoRoot "scripts\toggle-hosts.ps1"

Write-Host "Stopping all LibertyCore services..." -ForegroundColor Red

# 1. Sweep any LibertyCore.*.exe processes by image name
Get-Process -Name "LibertyCore*" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

# 2. Sweep any stray dotnet.exe processes running LibertyCore projects
Get-CimInstance Win32_Process -Filter "Name = 'dotnet.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -match "LibertyCore\.(ControlApi|Gateway|World|PacketLogger|Launcher|GmTool)" } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

# 3. Wait briefly for exited processes to release file handles
$deadline = (Get-Date).AddSeconds(4)
while ((Get-Date) -lt $deadline) {
    $remainingExe = Get-Process -Name "LibertyCore*" -ErrorAction SilentlyContinue
    $remainingDotnet = Get-CimInstance Win32_Process -Filter "Name = 'dotnet.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -match "LibertyCore\.(ControlApi|Gateway|World|PacketLogger|Launcher)" }
    if (-not $remainingExe -and -not $remainingDotnet) {
        break
    }
    Start-Sleep -Milliseconds 200
}

# 4. Strip '# BEGIN LIBERTYCORE' ... '# END LIBERTYCORE' from Windows hosts and flush DNS
if (Test-Path $toggleHostsScript) {
    & $toggleHostsScript -Mode live -AllowNonAdmin
}

Write-Host "LibertyCore stack stopped and Live Retail hosts restored." -ForegroundColor Green
