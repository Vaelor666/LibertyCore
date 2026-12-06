[CmdletBinding()]
param(
    [switch]$DryRun,
    [switch]$LaunchFModel,
    [string]$InputDir = "",
    [string]$Connection = ""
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
        Write-Host "  Export DataTables/StringTables via: Right-click folder -> Save Folder's Packages Properties (.json)" -ForegroundColor Yellow
        Start-Process -FilePath $FModelExe
        return
    }
    Write-Warning "FModel.exe not found under tools\FModel\FModel\bin. Build tools\FModel\FModel\FModel.csproj first."
    return
}

$JsonCount = (Get-ChildItem -Path $ExportsDir -Filter "*.json" -Recurse -File -ErrorAction SilentlyContinue | Measure-Object).Count
Write-Host "LibertyCore FModel -> PostgreSQL Importer" -ForegroundColor Cyan
Write-Host "  FModel Output Dir : $ClientDumpDir"
Write-Host "  Exports Scan Dir  : $ExportsDir ($JsonCount .json files)"

if ($JsonCount -eq 0) {
    Write-Host "  [Note] No .json files found in '$ExportsDir' yet." -ForegroundColor Yellow
    Write-Host "  In FModel: Settings -> General -> Output Directory = '$ClientDumpDir'" -ForegroundColor Yellow
    Write-Host "  Then right-click a DataTable/StringTable folder -> Save Folder's Packages Properties (.json)." -ForegroundColor Yellow
    Write-Host "  Continuing with existing dumps in '$ClientDumpDir' and 'data\raw'..." -ForegroundColor DarkGray
}

$ImporterArgs = @("--source", "fmodel")
if (-not [string]::IsNullOrWhiteSpace($InputDir)) {
    $ImporterArgs += @("--input", $InputDir)
}
if ($DryRun) {
    $ImporterArgs += "--dry-run"
}
if (-not [string]::IsNullOrWhiteSpace($Connection)) {
    $ImporterArgs += @("--connection", $Connection)
}

Push-Location $RepoRoot
try {
    & dotnet run --project tools/LibertyCore.DataImporter -- @ImporterArgs
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
} finally {
    Pop-Location
}
