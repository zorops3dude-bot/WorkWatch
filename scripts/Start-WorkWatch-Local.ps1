# Starts the WorkWatch server on this PC only.
# A fresh temporary admin key is generated each time this script runs.

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "..\src\WorkWatch.Server\WorkWatch.Server.csproj"
$project = [System.IO.Path]::GetFullPath($project)

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET 8 SDK was not found. Install the .NET 8 SDK, then run this script again."
}

$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $bytes = New-Object byte[] 32
    $rng.GetBytes($bytes)
    $adminKey = [Convert]::ToBase64String($bytes)
}
finally {
    $rng.Dispose()
}

$env:WorkWatch__AdminKey = $adminKey

Write-Host ""
Write-Host "WorkWatch local server is starting." -ForegroundColor Green
Write-Host "Dashboard: http://127.0.0.1:5080"
Write-Host "Admin key for this run (enter it in the dashboard):"
Write-Host $adminKey -ForegroundColor Yellow
Write-Host ""
Write-Host "Keep this PowerShell window open. Press Ctrl+C to stop the server."
Write-Host "This server is accessible only from this PC."
Write-Host ""

try {
    dotnet run --project $project
}
finally {
    Remove-Item Env:WorkWatch__AdminKey -ErrorAction SilentlyContinue
}
