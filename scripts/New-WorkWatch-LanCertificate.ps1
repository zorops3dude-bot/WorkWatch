param(
    [string]$DnsName = $env:COMPUTERNAME,
    [string]$IpAddress = "",
    [string]$PfxPath = (Join-Path $env:ProgramData "WorkWatch\server.pfx"),
    [string]$TrustCertificatePath = (Join-Path $PSScriptRoot "WorkWatch-Server-Trust.cer"),
    [System.Security.SecureString]$PfxPassword
)

$ErrorActionPreference = "Stop"
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this certificate setup script from PowerShell as Administrator."
}
if ([string]::IsNullOrWhiteSpace($DnsName)) { throw "A DNS name for the server is required." }
if (-not [string]::IsNullOrWhiteSpace($IpAddress)) {
    $parsedAddress = $null
    if (-not [System.Net.IPAddress]::TryParse($IpAddress, [ref]$parsedAddress)) {
        throw "IpAddress must be a valid IP address."
    }
}
if (Test-Path $PfxPath) { throw "PFX file already exists; choose a new path rather than overwriting it: $PfxPath" }
if (Test-Path $TrustCertificatePath) { throw "Trust certificate already exists; choose a new path rather than overwriting it: $TrustCertificatePath" }

$pfxDirectory = Split-Path -Parent $PfxPath
New-Item -ItemType Directory -Path $pfxDirectory -Force | Out-Null
$sanParts = @("DNS=$DnsName", "DNS=localhost", "IPAddress=127.0.0.1")
if (-not [string]::IsNullOrWhiteSpace($IpAddress)) { $sanParts += "IPAddress=$IpAddress" }
$sanExtension = "2.5.29.17={text}" + ($sanParts -join "&")

$certificateParameters = @{
    Subject = "CN=$DnsName"
    TextExtension = @($sanExtension)
    CertStoreLocation = "Cert:\LocalMachine\My"
    KeyAlgorithm = "RSA"
    KeyLength = 3072
    HashAlgorithm = "SHA256"
    KeyExportPolicy = "Exportable"
    Type = "SSLServerAuthentication"
    NotAfter = (Get-Date).AddYears(2)
    FriendlyName = "WorkWatch LAN HTTPS"
}
$certificate = New-SelfSignedCertificate @certificateParameters

$password = $PfxPassword
if ($null -eq $password) { $password = Read-Host "Choose a strong PFX password (you will enter it each time the LAN server starts)" -AsSecureString }
if ($password.Length -lt 16) {
    Remove-Item -LiteralPath ("Cert:\LocalMachine\My\" + $certificate.Thumbprint) -Force
    throw "Use a PFX password of at least 16 characters."
}

Export-PfxCertificate -Cert $certificate -FilePath $PfxPath -Password $password | Out-Null
Export-Certificate -Cert $certificate -FilePath $TrustCertificatePath -Type CERT | Out-Null
Import-Certificate -FilePath $TrustCertificatePath -CertStoreLocation "Cert:\LocalMachine\Root" | Out-Null

$administratorsSid = [System.Security.Principal.SecurityIdentifier]::new("S-1-5-32-544")
$systemSid = [System.Security.Principal.SecurityIdentifier]::new("S-1-5-18")
& icacls.exe $PfxPath /inheritance:r /grant:r "*$($administratorsSid.Value):(F)" "*$($systemSid.Value):(F)" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not restrict the PFX file permissions." }

Write-Host ""
Write-Host "WorkWatch LAN certificate created."
Write-Host "Server DNS name: $DnsName"
if ($IpAddress) { Write-Host "Server IP: $IpAddress" }
Write-Host "Private PFX: $PfxPath"
Write-Host "Public trust certificate: $TrustCertificatePath"
Write-Host "Copy only the .cer trust certificate to authorised client PCs. Never copy the PFX."
Write-Host "Import the .cer into LocalMachine\Root on each authorised client PC."
Write-Host "Keep the PFX password private; it is not saved by this script."
Write-Output $certificate.Thumbprint
