$ErrorActionPreference = "Stop"

$serverExe = Join-Path $PSScriptRoot "WorkWatch.Server.exe"
if (-not (Test-Path $serverExe)) {
    throw "WorkWatch.Server.exe was not found beside this script."
}

$dataDirectory = Join-Path $env:LOCALAPPDATA "WorkWatch"
New-Item -ItemType Directory -Path $dataDirectory -Force | Out-Null

# Compatible with Windows PowerShell 5.1 (Windows 10).
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$bytes = New-Object byte[] 48
try {
    $rng.GetBytes($bytes)
}
finally {
    $rng.Dispose()
}
$adminKey = [Convert]::ToBase64String($bytes)

$env:WorkWatch__AdminKey = $adminKey
$env:WorkWatch__DatabasePath = Join-Path $dataDirectory "workwatch.db"

Write-Host ""
Write-Host "WorkWatch local server is starting." -ForegroundColor Cyan
Write-Host "Dashboard: http://127.0.0.1:5080"
Write-Host "Administrator key (enter it in the dashboard):" -ForegroundColor Yellow
Write-Host $adminKey -ForegroundColor White
Write-Host ""
Write-Host "This server is local-PC only. It is not available to phones, TVs, or other PCs."
Write-Host "Keep this PowerShell window open. Press Ctrl+C to stop the server."
Write-Host ""

try {
    & $serverExe
}
finally {
    Remove-Item Env:WorkWatch__AdminKey -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__DatabasePath -ErrorAction SilentlyContinue
    [Array]::Clear($bytes, 0, $bytes.Length)
    $adminKey = $null
}
