<#
.SYNOPSIS
    Toggles Windows hosts redirection between Live Retail mode (AION 2 / PURPLE)
    and Local Emulator mode (LibertyCore).

.DESCRIPTION
    Manages the `# BEGIN LIBERTYCORE` ... `# END LIBERTYCORE` block inside
    `C:\Windows\System32\drivers\etc\hosts` and flushes the Windows DNS resolver
    cache (`ipconfig /flushdns`).

.PARAMETER Mode
    - toggle (default): Switches Local -> Live or Live -> Local.
    - local:  Inserts/updates the `# BEGIN LIBERTYCORE` block and flushes DNS.
    - live:   Strips the `# BEGIN LIBERTYCORE` block (unblocking PURPLE / AION 2) and flushes DNS.
    - status: Reports the current mode without modifying the hosts file.

.EXAMPLE
    .\scripts\toggle-hosts.ps1
    .\scripts\toggle-hosts.ps1 -Mode live
    .\scripts\toggle-hosts.ps1 -Mode local
    .\scripts\toggle-hosts.ps1 -Mode status
#>
param(
    [ValidateSet("toggle", "local", "live", "status")]
    [string]$Mode = "toggle",

    [string]$HostsPath = "$env:SystemRoot\System32\drivers\etc\hosts",

    [string]$LauncherConfigPath = "",

    [switch]$AllowNonAdmin
)

$ErrorActionPreference = "Stop"

$BeginMarker = "# BEGIN LIBERTYCORE"
$EndMarker   = "# END LIBERTYCORE"

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-LibertyCoreMappings {
    param([string]$ConfigPath)

    if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
        $repoRoot = Split-Path -Parent $PSScriptRoot
        $ConfigPath = Join-Path $repoRoot "tools\LibertyCore.Launcher\launcher.json"
    }

    if (Test-Path $ConfigPath) {
        try {
            $json = Get-Content -Path $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($json.hostMappings) {
                $entries = @()
                foreach ($m in $json.hostMappings) {
                    $enabled = $true
                    if ($null -ne $m.enabled) { $enabled = [bool]$m.enabled }
                    if ($enabled -and -not [string]::IsNullOrWhiteSpace($m.ip) -and -not [string]::IsNullOrWhiteSpace($m.domain)) {
                        $entries += [pscustomobject]@{
                            Ip     = $m.ip.Trim()
                            Domain = $m.domain.Trim()
                        }
                    }
                }
                if ($entries.Count -gt 0) {
                    return $entries
                }
            }
        }
        catch {
            Write-Warning "[Hosts] Could not parse '$ConfigPath' ($($_.Exception.Message)); using built-in mappings."
        }
    }

    return @(
        [pscustomobject]@{ Ip = "127.0.0.1"; Domain = "lagavulin.ncsoft.com" },
        [pscustomobject]@{ Ip = "127.0.0.1"; Domain = "mobileappconfig.g.nc.com" },
        [pscustomobject]@{ Ip = "127.0.0.1"; Domain = "api.g.nc.com" },
        [pscustomobject]@{ Ip = "127.0.0.1"; Domain = "kilchoman.ncsoft.com" },
        [pscustomobject]@{ Ip = "127.0.0.1"; Domain = "tlcrash.gg.nc.com" }
    )
}

function Remove-LibertyCoreBlockFromText {
    param([string]$Content)

    if ([string]::IsNullOrEmpty($Content)) {
        return [pscustomobject]@{ Text = ""; Removed = $false }
    }

    $lines = $Content -replace "`r`n", "`n" -split "`n"
    $kept = New-Object System.Collections.Generic.List[string]
    $inside = $false
    $removed = $false

    foreach ($line in $lines) {
        $trimmed = $line.Trim()
        if (-not $inside -and $trimmed.Equals($BeginMarker, [StringComparison]::OrdinalIgnoreCase)) {
            $inside = $true
            $removed = $true
            continue
        }

        if ($inside) {
            if ($trimmed.Equals($EndMarker, [StringComparison]::OrdinalIgnoreCase)) {
                $inside = $false
            }
            continue
        }

        $kept.Add($line)
    }

    if (-not $removed) {
        return [pscustomobject]@{ Text = $Content; Removed = $false }
    }

    while ($kept.Count -gt 0 -and [string]::IsNullOrWhiteSpace($kept[$kept.Count - 1])) {
        $kept.RemoveAt($kept.Count - 1)
    }

    $cleaned = if ($kept.Count -eq 0) { "" } else { ($kept -join "`r`n") + "`r`n" }
    return [pscustomobject]@{ Text = $cleaned; Removed = $true }
}

function Invoke-FlushDns {
    try {
        & ipconfig /flushdns | Out-Null
        if ($LASTEXITCODE -eq 0) {
            Write-Host "[DNS] Flushed Windows DNS resolver cache (ipconfig /flushdns)." -ForegroundColor DarkCyan
        }
        else {
            Write-Warning "[DNS] ipconfig /flushdns exited with code $LASTEXITCODE."
        }
    }
    catch {
        Write-Warning "[DNS] Failed to run ipconfig /flushdns: $($_.Exception.Message)"
    }
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$existingContent = if (Test-Path $HostsPath) { [System.IO.File]::ReadAllText($HostsPath, $utf8NoBom) } else { "" }
$hasBlock = $existingContent -match "(?im)^\s*# BEGIN LIBERTYCORE\s*$"

if ($Mode -eq "status") {
    if ($hasBlock) {
        Write-Host "[Hosts] Current Mode: LOCAL EMULATOR (LibertyCore active -- PURPLE/AION 2 redirected to 127.0.0.1)" -ForegroundColor Yellow
    }
    else {
        Write-Host "[Hosts] Current Mode: LIVE RETAIL (clean hosts -- PURPLE / AION 2 connect to live NCSOFT servers)" -ForegroundColor Green
    }
    exit 0
}

$targetMode = if ($Mode -eq "toggle") {
    if ($hasBlock) { "live" } else { "local" }
} else {
    $Mode
}

if (-not (Test-IsAdministrator)) {
    if ($AllowNonAdmin) {
        try {
            $argList = @(
                "-NoProfile",
                "-ExecutionPolicy", "Bypass",
                "-File", "`"$PSCommandPath`"",
                "-Mode", $targetMode,
                "-HostsPath", "`"$HostsPath`""
            )
            if (-not [string]::IsNullOrWhiteSpace($LauncherConfigPath)) {
                $argList += @("-LauncherConfigPath", "`"$LauncherConfigPath`"")
            }
            Write-Host "[Hosts] Elevating to Administrator to switch hosts to '$targetMode' mode..." -ForegroundColor Yellow
            $elev = Start-Process -FilePath "powershell.exe" -ArgumentList $argList -Verb RunAs -Wait -PassThru
            exit $elev.ExitCode
        }
        catch {
            Write-Warning "[Hosts] Could not elevate to modify '$HostsPath' ($($_.Exception.Message)). Re-run as Administrator."
            exit 0
        }
    }
    Write-Error "[Hosts] Administrator privileges are required to modify '$HostsPath' (target mode: $targetMode). Re-run PowerShell as Administrator."
    exit 1
}

if ($targetMode -eq "live") {
    $stripped = Remove-LibertyCoreBlockFromText -Content $existingContent
    if ($stripped.Removed) {
        [System.IO.File]::WriteAllText($HostsPath, $stripped.Text, $utf8NoBom)
        Write-Host "[Hosts] Removed '# BEGIN LIBERTYCORE' block -> LIVE RETAIL mode active (AION 2 / PURPLE unblocked)." -ForegroundColor Green
    }
    else {
        Write-Host "[Hosts] Already in LIVE RETAIL mode (no '# BEGIN LIBERTYCORE' block present)." -ForegroundColor Green
    }
    Invoke-FlushDns
    exit 0
}

# targetMode == "local"
$mappings = Get-LibertyCoreMappings -ConfigPath $LauncherConfigPath
$stripped = Remove-LibertyCoreBlockFromText -Content $existingContent
$baseText = $stripped.Text

$sb = New-Object System.Text.StringBuilder
if (-not [string]::IsNullOrEmpty($baseText)) {
    [void]$sb.Append($baseText)
    if (-not $baseText.EndsWith("`n")) {
        [void]$sb.Append("`r`n")
    }
    [void]$sb.Append("`r`n")
}

[void]$sb.AppendLine($BeginMarker)
foreach ($m in $mappings) {
    [void]$sb.AppendLine(("{0,-15} {1}" -f $m.Ip, $m.Domain))
}
[void]$sb.AppendLine($EndMarker)

[System.IO.File]::WriteAllText($HostsPath, $sb.ToString(), $utf8NoBom)
Write-Host "[Hosts] Injected $($mappings.Count) LibertyCore mapping(s) -> LOCAL EMULATOR mode active." -ForegroundColor Cyan
Invoke-FlushDns
exit 0
