# Starts the WorkWatch server on this PC only.
# On first run, the server prints a one-time administrator setup secret.

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "..\src\WorkWatch.Server\WorkWatch.Server.csproj"
$project = [System.IO.Path]::GetFullPath($project)

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET 8 SDK was not found. Install the .NET 8 SDK, then run this script again."
}

Write-Host ""
Write-Host "WorkWatch local server is starting." -ForegroundColor Green
Write-Host "Dashboard: http://127.0.0.1:5080"
Write-Host "If this is the first run, a one-time administrator setup secret will appear below."
Write-Host "Enter that secret on the dashboard to create your administrator account."
Write-Host ""
Write-Host "Keep this PowerShell window open. Press Ctrl+C to stop the server."
Write-Host "This server is accessible only from this PC."
Write-Host ""

dotnet run --project $project
