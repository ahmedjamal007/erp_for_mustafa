<#
.SYNOPSIS
  Creates a self-signed HTTPS certificate for the API so LAN traffic (passwords, data) is encrypted.

.DESCRIPTION
  Valid for the Main Computer's name and IP addresses, for 10 years. Writes:
    <OutputDirectory>\api.pfx  - used by the API (password protected)
    <OutputDirectory>\api.cer  - public part (optional: install on clients instead of using the thumbprint)
  Prints the SHA-256 thumbprint to put in each client's settings ("Certificate thumbprint").
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$OutputDirectory,
    [Parameter(Mandatory)] [string]$PfxPassword,
    [string[]]$ExtraNames = @()
)
. "$PSScriptRoot\..\common.ps1"

$ips = Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '169.254*' } | Select-Object -ExpandProperty IPAddress
$names = @($env:COMPUTERNAME, 'localhost') + $ExtraNames
$san = (($names | ForEach-Object { "DNS=$_" }) + ($ips | ForEach-Object { "IPAddress=$_" })) -join '&'

$cert = New-SelfSignedCertificate -Subject "CN=$env:COMPUTERNAME MedicalTrading API" `
    -TextExtension @("2.5.29.17={text}$san") -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 `
    -KeyExportPolicy Exportable -NotAfter (Get-Date).AddYears(10) -CertStoreLocation 'Cert:\LocalMachine\My'

New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$pfxPath = Join-Path $OutputDirectory 'api.pfx'
Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password (ConvertTo-SecureString $PfxPassword -AsPlainText -Force) | Out-Null
Export-Certificate -Cert $cert -FilePath (Join-Path $OutputDirectory 'api.cer') | Out-Null
Remove-Item "Cert:\LocalMachine\My\$($cert.Thumbprint)" -Force   # Kestrel loads the .pfx file

$sha256 = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($cert.RawData)) -replace '-', ''
Write-Host "Certificate created for: $($names -join ', '), $($ips -join ', ')" -ForegroundColor Green
Write-Host "SHA-256 thumbprint (enter it in each client's Server settings):"
Write-Host "  $sha256" -ForegroundColor Yellow
Set-Content -Path (Join-Path $OutputDirectory 'thumbprint.txt') -Value $sha256
