[CmdletBinding()]
param(
    [switch]$LaunchFModel,
    [string]$InputDir = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$ClientDumpDir = Join-Path $RepoRoot "data\client_dump"
$ExportsDir = if ([string]::IsNullOrWhiteSpace($InputDir)) {
    Join-Path $ClientDumpDir "Exports"
} else {
    $InputDir
}

if (-not (Test-Path $ExportsDir)) {
    New-Item -ItemType Directory -Path $ExportsDir -Force | Out-Null
}

if ($LaunchFModel) {
    $FModelExe = Get-ChildItem -Path (Join-Path $RepoRoot "tools\FModel\FModel\bin") -Filter "FModel.exe" -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
    if ($FModelExe) {
        Write-Host "Launching FModel: $FModelExe" -ForegroundColor Cyan
        Write-Host "  Set FModel Output Directory to: $ClientDumpDir" -ForegroundColor Yellow
        Start-Process -FilePath $FModelExe
        return
    }
    Write-Warning "FModel.exe not found under tools\FModel\FModel\bin."
    return
}

Write-Host "LibertyCore AssetProbe + Python Table Builders -> tools/data/*.json" -ForegroundColor Cyan
Push-Location $RepoRoot
try {
    & dotnet run --project tools/AssetProbe -- --exports $ExportsDir
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & dotnet run --project tools/NavProbe
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & python tools/build_all.py
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} finally {
    Pop-Location
}
