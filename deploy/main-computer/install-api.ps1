<#
.SYNOPSIS
  Installs or upgrades the Medical Trading API as a Windows service on the Main Computer.

.DESCRIPTION
  First install:
    1. Copies the published API to C:\MedicalTrading\Api
    2. Creates appsettings.Production.json (DB connection from setup-database.ps1, random JWT key)
    3. Creates the HTTPS certificate (unless -UseHttp)
    4. Registers the "MedicalTradingApi" service: automatic start, starts after MySQL, auto-restart on failure
    5. Opens the API port in Windows Firewall for Private/Domain networks only
  Upgrade (service already exists): backs up the database, stops the service, replaces the program
  files (configuration and certificate are kept), and starts it again. Migrations run at start-up.

.EXAMPLE
  .\install-api.ps1 -PublishDirectory ..\..\artifacts\api
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$PublishDirectory,
    [string]$InstallDirectory = 'C:\MedicalTrading\Api',
    [int]$Port = 5443,
    [switch]$UseHttp,
    [string]$MySqlServiceName,
    [string]$ServiceName = 'MedicalTradingApi'
)
. "$PSScriptRoot\..\common.ps1"
Assert-Administrator

$PublishDirectory = (Resolve-Path $PublishDirectory).Path
if (-not (Test-Path (Join-Path $PublishDirectory 'MedicalTrading.Api.exe'))) { throw "MedicalTrading.Api.exe not found in $PublishDirectory. Run deploy\publish.ps1 first." }
if (-not (Test-Path $MtDbSecretsFile)) { throw "Database credentials not found. Run deploy\mysql\setup-database.ps1 -Environment Production first." }

$exe = Join-Path $InstallDirectory 'MedicalTrading.Api.exe'
$existing = Get-Service $ServiceName -ErrorAction SilentlyContinue

if ($existing) {
    Write-Host 'Existing installation found: upgrading.'
    & "$PSScriptRoot\..\backup\backup-database.ps1" -BackupDirectory 'C:\MedicalTrading\Backups\before-upgrade' -KeepDays 365
    if ($LASTEXITCODE -ne 0) { throw 'Pre-upgrade backup failed: upgrade aborted.' }
    Stop-Service $ServiceName -Force
    Start-Sleep -Seconds 2
}

# --- Program files (keep configuration, certificate and logs) ---
New-Item -ItemType Directory -Force $InstallDirectory | Out-Null
Get-ChildItem $PublishDirectory | Where-Object { $_.Name -notin @('appsettings.Production.json', 'certs', 'logs') } |
    Copy-Item -Destination $InstallDirectory -Recurse -Force

# --- Production configuration (always refresh the DB connection; keep the JWT key) ---
$configPath = Join-Path $InstallDirectory 'appsettings.Production.json'
$db = Get-Content $MtDbSecretsFile -Raw | ConvertFrom-Json
$config = if (Test-Path $configPath) { Get-Content $configPath -Raw | ConvertFrom-Json } else { $null }
$jwtKey = if ($config -and $config.Jwt.SigningKey -and $config.Jwt.SigningKey -notlike '__*') { $config.Jwt.SigningKey } else { New-RandomSecret 64 }

$kestrel = if ($UseHttp) {
    @{ Endpoints = @{ Http = @{ Url = "http://0.0.0.0:$Port" } } }
} else {
    $certDir = Join-Path $InstallDirectory 'certs'
    $certPassword = if ($config -and $config.Kestrel.Endpoints.Https.Certificate.Password) { $config.Kestrel.Endpoints.Https.Certificate.Password } else { New-RandomSecret 32 }
    if (-not (Test-Path (Join-Path $certDir 'api.pfx'))) {
        & "$PSScriptRoot\create-https-certificate.ps1" -OutputDirectory $certDir -PfxPassword $certPassword
    }
    @{ Endpoints = @{ Https = @{ Url = "https://0.0.0.0:$Port"; Certificate = @{ Path = 'certs/api.pfx'; Password = $certPassword } } } }
}

@{
    ConnectionStrings = @{ MainDatabase = $db.ConnectionString }
    Jwt               = @{ SigningKey = $jwtKey }
    Kestrel           = $kestrel
    LogFiles          = @{ Directory = 'C:\MedicalTrading\Logs\Api' }
} | ConvertTo-Json -Depth 6 | Set-Content -Path $configPath -Encoding UTF8
Protect-Path $configPath
if (Test-Path (Join-Path $InstallDirectory 'certs')) { Protect-Path (Join-Path $InstallDirectory 'certs') }

# --- Windows service ---
if (-not $existing) {
    if (-not $MySqlServiceName) {
        $MySqlServiceName = Get-Service 'MySQL*' | Where-Object Status -eq 'Running' | Select-Object -First 1 -ExpandProperty Name
    }
    New-Service -Name $ServiceName -BinaryPathName "`"$exe`"" -DisplayName 'Medical Trading API' `
        -Description 'Medical Trading Management System - API server for desktop clients' -StartupType Automatic | Out-Null
    if ($MySqlServiceName) { & sc.exe config $ServiceName depend= $MySqlServiceName | Out-Null }
    & sc.exe config $ServiceName start= delayed-auto | Out-Null
    & sc.exe failure $ServiceName reset= 86400 actions= restart/10000/restart/30000/restart/60000 | Out-Null
    # ASPNETCORE_ENVIRONMENT=Production for this service only.
    New-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name Environment `
        -PropertyType MultiString -Value @('ASPNETCORE_ENVIRONMENT=Production') -Force | Out-Null
}

# --- Firewall: LAN only (Private/Domain), never Public networks ---
$ruleName = "Medical Trading API ($Port)"
if (-not (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Protocol TCP -LocalPort $Port `
        -Action Allow -Profile Private, Domain | Out-Null
}

Start-Service $ServiceName
$scheme = if ($UseHttp) { 'http' } else { 'https' }
Write-Host "Service '$ServiceName' started. Waiting for the health check..."
Start-Sleep -Seconds 8
try {
    if (-not $UseHttp) { [System.Net.ServicePointManager]::ServerCertificateValidationCallback = { $true } }
    $health = Invoke-WebRequest "${scheme}://localhost:$Port/health" -UseBasicParsing -TimeoutSec 20
    Write-Host "Health: $($health.Content)" -ForegroundColor Green
}
catch { Write-Warning "Health check failed: $($_.Exception.Message). See C:\MedicalTrading\Logs\Api." }

Write-Host ''
Write-Host "Clients connect to: ${scheme}://$($env:COMPUTERNAME):$Port/" -ForegroundColor Yellow
if (-not $UseHttp) { Write-Host "Certificate thumbprint: $(Get-Content (Join-Path $InstallDirectory 'certs\thumbprint.txt') -ErrorAction SilentlyContinue)" -ForegroundColor Yellow }
Write-Host 'First install: the initial administrator password is in the API log (search for "FIRST RUN").'
