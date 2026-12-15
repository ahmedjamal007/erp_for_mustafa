<#
.SYNOPSIS
  Creates the medical_trading database and its least-privilege MySQL accounts.

.DESCRIPTION
  - mt_app    : used by the API only. Full rights on medical_trading, nothing else. Local connections only.
                Also full rights on medical_trading_verify: the scratch database where every backup is
                test-restored and checked, then dropped (plan 01 §4).
  - mt_backup : read-only rights needed by mysqldump. Local connections only.
  Passwords are generated randomly and never printed.

  Development : stores the connection string and a JWT signing key in the API's dotnet user-secrets.
  Production  : stores them in C:\MedicalTrading\Config (readable by Administrators/SYSTEM only),
                where install-api.ps1 and backup-database.ps1 pick them up.

  Safe to re-run: existing database and data are kept; account passwords are rotated.

.EXAMPLE
  .\setup-database.ps1                       # development machine
.EXAMPLE
  .\setup-database.ps1 -Environment Production   # Main Computer (as administrator)
#>
[CmdletBinding()]
param(
    [ValidateSet('Development', 'Production')] [string]$Environment = 'Development',
    [string]$MySqlBin,
    [int]$Port = 3306,
    [string]$Database = 'medical_trading',
    [string]$RootUser = 'root'
)
. "$PSScriptRoot\..\common.ps1"

if ($Environment -eq 'Production') { Assert-Administrator }
$bin = Find-MySqlBin $MySqlBin
Write-Host "Using MySQL tools in: $bin"

$rootPassword = ConvertFrom-SecureStringPlain (Read-Host "MySQL '$RootUser' password" -AsSecureString)
$version = Invoke-MySql -MySqlBin $bin -User $RootUser -Password $rootPassword -Port $Port -Sql 'SELECT VERSION();'
Write-Host "Connected to MySQL $version"

$appPassword    = New-RandomSecret 32
$backupPassword = New-RandomSecret 32

$sql = @"
CREATE DATABASE IF NOT EXISTS ``$Database`` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;

CREATE USER IF NOT EXISTS 'mt_app'@'localhost' IDENTIFIED BY '$appPassword';
CREATE USER IF NOT EXISTS 'mt_app'@'127.0.0.1' IDENTIFIED BY '$appPassword';
ALTER USER 'mt_app'@'localhost' IDENTIFIED BY '$appPassword';
ALTER USER 'mt_app'@'127.0.0.1' IDENTIFIED BY '$appPassword';
GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, DROP, INDEX, REFERENCES, CREATE TEMPORARY TABLES,
      LOCK TABLES, EXECUTE, CREATE VIEW, SHOW VIEW, CREATE ROUTINE, ALTER ROUTINE, TRIGGER
  ON ``$Database``.* TO 'mt_app'@'localhost', 'mt_app'@'127.0.0.1';
GRANT ALL PRIVILEGES ON ``${Database}_verify``.* TO 'mt_app'@'localhost', 'mt_app'@'127.0.0.1';

CREATE USER IF NOT EXISTS 'mt_backup'@'localhost' IDENTIFIED BY '$backupPassword';
CREATE USER IF NOT EXISTS 'mt_backup'@'127.0.0.1' IDENTIFIED BY '$backupPassword';
ALTER USER 'mt_backup'@'localhost' IDENTIFIED BY '$backupPassword';
ALTER USER 'mt_backup'@'127.0.0.1' IDENTIFIED BY '$backupPassword';
GRANT SELECT, SHOW VIEW, TRIGGER, LOCK TABLES, EVENT ON ``$Database``.* TO 'mt_backup'@'localhost', 'mt_backup'@'127.0.0.1';

FLUSH PRIVILEGES;
"@
Invoke-MySql -MySqlBin $bin -User $RootUser -Password $rootPassword -Port $Port -Sql $sql | Out-Null
Write-Host "Database '$Database' and accounts mt_app / mt_backup are ready." -ForegroundColor Green

$connectionString = "Server=127.0.0.1;Port=$Port;Database=$Database;User=mt_app;Password=$appPassword;"
$backupCnf = "[client]`nuser=mt_backup`npassword=`"$backupPassword`"`nhost=127.0.0.1`nport=$Port`n"

if ($Environment -eq 'Development') {
    $apiProject = Resolve-Path "$PSScriptRoot\..\..\src\MedicalTrading.Api\MedicalTrading.Api.csproj"
    & dotnet user-secrets set --project $apiProject 'ConnectionStrings:MainDatabase' $connectionString | Out-Null
    $existingKey = & dotnet user-secrets list --project $apiProject | Select-String '^Jwt:SigningKey'
    if (-not $existingKey) {
        & dotnet user-secrets set --project $apiProject 'Jwt:SigningKey' (New-RandomSecret 64) | Out-Null
    }
    # Developer backups use a per-user file.
    $devCnf = Join-Path $env:APPDATA 'MedicalTrading\backup.my.cnf'
    New-Item -ItemType Directory -Force (Split-Path $devCnf) | Out-Null
    Set-Content -Path $devCnf -Value $backupCnf -Encoding ASCII
    Write-Host 'Connection string and JWT signing key stored in dotnet user-secrets for MedicalTrading.Api.' -ForegroundColor Green
    Write-Host "Backup credentials stored in $devCnf"
}
else {
    New-Item -ItemType Directory -Force $MtConfigDir | Out-Null
    Protect-Path $MtConfigDir
    @{ ConnectionString = $connectionString; Database = $Database; Port = $Port } |
        ConvertTo-Json | Set-Content -Path $MtDbSecretsFile -Encoding UTF8
    Set-Content -Path $MtBackupCnf -Value $backupCnf -Encoding ASCII
    Write-Host "Credentials stored in $MtConfigDir (Administrators and SYSTEM only)." -ForegroundColor Green
    Write-Host 'Next: run deploy\main-computer\install-api.ps1 (if the API is already installed, re-run it to apply the new password).'
}
