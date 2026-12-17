param(
    [string]$DnsName = $env:COMPUTERNAME,
    [string]$IpAddress = ""
)

$ErrorActionPreference = "Stop"
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this LAN server launcher from PowerShell as Administrator."
}
$serverExe = Join-Path $PSScriptRoot "WorkWatch.Server.exe"
$pfxPath = Join-Path $env:ProgramData "WorkWatch\server.pfx"
if (-not (Test-Path $serverExe)) { throw "WorkWatch.Server.exe was not found beside this script." }
if (-not (Test-Path $pfxPath)) { throw "LAN certificate PFX was not found: $pfxPath. Run New-WorkWatch-LanCertificate.ps1 first." }
if ([string]::IsNullOrWhiteSpace($DnsName)) { throw "Provide the server DNS name used in the certificate." }

$hostNames = @($DnsName, "localhost", "127.0.0.1")
if (-not [string]::IsNullOrWhiteSpace($IpAddress)) {
    $parsedAddress = $null
    if (-not [System.Net.IPAddress]::TryParse($IpAddress, [ref]$parsedAddress)) {
        throw "IpAddress must be a valid IP address."
    }
    $hostNames += $IpAddress
}

$securePassword = Read-Host "Enter the WorkWatch LAN certificate PFX password" -AsSecureString
$pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePassword)
try {
    $password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    $env:WorkWatch__LanCertificatePath = $pfxPath
    $env:WorkWatch__LanCertificatePassword = $password
    $env:WorkWatch__LanHostNames = ($hostNames -join ",")

    $ruleName = "WorkWatch TV Discovery (UDP 5081)"
    if (-not (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue)) {
        $ruleParameters = @{
            DisplayName = $ruleName
            Direction = "Inbound"
            Action = "Allow"
            Protocol = "UDP"
            LocalPort = 5081
            RemoteAddress = "LocalSubnet"
            Profile = @("Domain", "Private")
            Program = $serverExe
        }
        New-NetFirewallRule @ruleParameters | Out-Null
    }
    $env:WorkWatch__DatabasePath = Join-Path $env:LOCALAPPDATA "WorkWatch\workwatch.db"

    Write-Host ""
    Write-Host "Starting WorkWatch over HTTPS."
    Write-Host ("Dashboard: https://{0}:5080/" -f $DnsName)
    if ($IpAddress) { Write-Host ("Alternative: https://{0}:5080/" -f $IpAddress) }
    Write-Host "Use only a trusted Domain/Private company network with a restricted firewall rule."
    Write-Host "The server remains running while this window is open. Press Ctrl+C to stop."
    & $serverExe
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    Remove-Item Env:WorkWatch__LanCertificatePath -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__LanCertificatePassword -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__LanHostNames -ErrorAction SilentlyContinue
    Remove-Item Env:WorkWatch__DatabasePath -ErrorAction SilentlyContinue
}
