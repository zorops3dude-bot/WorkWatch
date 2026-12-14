$ErrorActionPreference = "Stop"

$serverExe = Join-Path $PSScriptRoot "WorkWatch.Server.exe"
if (-not (Test-Path $serverExe)) {
    throw "WorkWatch.Server.exe was not found beside this script."
}

$dataDirectory = Join-Path $env:LOCALAPPDATA "WorkWatch"
New-Item -ItemType Directory -Path $dataDirectory -Force | Out-Null
$env:WorkWatch__DatabasePath = Join-Path $dataDirectory "workwatch.db"

Write-Host ""
Write-Host "WorkWatch local server is starting." -ForegroundColor Cyan
Write-Host "Dashboard: http://127.0.0.1:5080"
Write-Host "If this is the first run, a one-time administrator setup secret will appear below."
Write-Host "Enter that secret on the dashboard to create your administrator account."
Write-Host ""
Write-Host "This server is local-PC only. It is not available to phones, TVs, or other PCs."
Write-Host "Keep this PowerShell window open. Press Ctrl+C to stop the server."
Write-Host ""

try {
    & $serverExe
}
finally {
    Remove-Item Env:WorkWatch__DatabasePath -ErrorAction SilentlyContinue
}
