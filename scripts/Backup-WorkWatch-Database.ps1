$ErrorActionPreference = "Stop"

$serverExe = Join-Path $PSScriptRoot "WorkWatch.Server.exe"
if (-not (Test-Path $serverExe)) {
    throw "WorkWatch.Server.exe was not found beside this script."
}

$dataDirectory = Join-Path $env:LOCALAPPDATA "WorkWatch"
$databasePath = Join-Path $dataDirectory "workwatch.db"
if (-not (Test-Path $databasePath)) {
    throw "WorkWatch database was not found at $databasePath"
}

$backupDirectory = Join-Path $dataDirectory "Backups"
New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null
$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
$backupPath = Join-Path $backupDirectory "workwatch-$timestamp.db"

$env:WorkWatch__DatabasePath = $databasePath
try {
    & $serverExe --backup-db $backupPath
    if ($LASTEXITCODE -ne 0) {
        throw "WorkWatch database backup failed with exit code $LASTEXITCODE."
    }
}
finally {
    Remove-Item Env:WorkWatch__DatabasePath -ErrorAction SilentlyContinue
}

if (-not (Test-Path $backupPath) -or (Get-Item $backupPath).Length -le 0) {
    throw "The backup command did not produce a valid non-empty file."
}

$hash = (Get-FileHash -LiteralPath $backupPath -Algorithm SHA256).Hash
Write-Host ""
Write-Host "Verified WorkWatch database backup created:" -ForegroundColor Green
Write-Host $backupPath
Write-Host "SHA-256: $hash"
Write-Host "Keep this backup somewhere access-controlled. It contains device and administrator data."
