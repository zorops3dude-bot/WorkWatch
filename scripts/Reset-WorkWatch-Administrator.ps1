# Local recovery only. Stop the normal WorkWatch server before running this script.
$ErrorActionPreference = "Stop"

$serverExe = Join-Path $PSScriptRoot "WorkWatch.Server.exe"
if (-not (Test-Path $serverExe)) {
    throw "WorkWatch.Server.exe was not found beside this script."
}

$probe = [System.Net.Sockets.TcpClient]::new()
$serverRunning = $false
try {
    $probe.Connect("127.0.0.1", 5080)
    $serverRunning = $true
}
catch [System.Net.Sockets.SocketException] {
}
finally {
    $probe.Dispose()
}
if ($serverRunning) {
    throw "Stop the normal WorkWatch server before running administrator recovery."
}

$dataDirectory = Join-Path $env:LOCALAPPDATA "WorkWatch"
$databasePath = Join-Path $dataDirectory "workwatch.db"
if (-not (Test-Path $databasePath)) {
    throw "WorkWatch database was not found at $databasePath. No changes were made."
}

Write-Host ""
Write-Host "ADMINISTRATOR RECOVERY" -ForegroundColor Yellow
Write-Host "Make sure the normal WorkWatch server is stopped."
Write-Host "This clears administrator accounts and sessions only."
Write-Host "Registered devices and audit history will be preserved."
Write-Host ""

$env:WorkWatch__DatabasePath = $databasePath
try {
    & $serverExe --reset-admin
    if ($LASTEXITCODE -ne 0) {
        throw "Administrator recovery did not complete (exit code $LASTEXITCODE)."
    }
}
finally {
    Remove-Item Env:WorkWatch__DatabasePath -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "Recovery complete. Start WorkWatch normally and use the new one-time setup secret shown in its PowerShell window." -ForegroundColor Green
