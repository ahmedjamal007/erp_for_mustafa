<#
.SYNOPSIS
  Restores the database from a backup file. DESTRUCTIVE: replaces current data.
  Accepts the program's backups (Backup_*.bak / BeforeRestore_*.bak, gzip SQL without CREATE DATABASE)
  and this folder's own script backups (*.sql.gz / *.sql).

.DESCRIPTION
  Safe procedure:
   1. Stops the API service so no one writes during the restore.
   2. Takes a safety backup of the CURRENT database first (so a wrong restore can be undone).
   3. Restores the chosen file (needs the MySQL root password).
   4. Starts the API service again.

  Pending migrations are applied when the API service starts again.

.EXAMPLE
  .\restore-database.ps1 -BackupFile 'D:\Backups\BeforeRestore_2026-12-15_1430.bak'
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)] [string]$BackupFile,
    [string]$Database = 'medical_trading',
    [string]$ServiceName = 'MedicalTradingApi',
    [string]$MySqlBin,
    [int]$Port = 3306,
    [string]$RootUser = 'root'
)
. "$PSScriptRoot\..\common.ps1"

if (-not (Test-Path $BackupFile)) { throw "Backup file not found: $BackupFile" }
$bin = Find-MySqlBin $MySqlBin

Write-Warning "This REPLACES all data in '$Database' with the content of:`n  $BackupFile"
if (-not $PSCmdlet.ShouldProcess($Database, 'Restore from backup')) { return }
$answer = Read-Host "Type the database name ($Database) to confirm"
if ($answer -ne $Database) { Write-Host 'Cancelled.'; return }

$service = Get-Service $ServiceName -ErrorAction SilentlyContinue
if ($service -and $service.Status -eq 'Running') {
    Write-Host "Stopping $ServiceName..."
    Stop-Service $ServiceName -Force
}

try {
    Write-Host 'Safety backup of the current database...'
    & "$PSScriptRoot\backup-database.ps1" -BackupDirectory 'C:\MedicalTrading\Backups\before-restore' -KeepDays 365
    if ($LASTEXITCODE -ne 0) { throw 'Safety backup failed: restore aborted, nothing was changed.' }

    # gzip is recognized by its signature (1F 8B): the program's .bak files are compressed too.
    $sqlFile = $BackupFile
    $signature = New-Object byte[] 2
    $probe = [System.IO.File]::OpenRead($BackupFile)
    try { [void]$probe.Read($signature, 0, 2) } finally { $probe.Dispose() }
    if ($signature[0] -eq 0x1F -and $signature[1] -eq 0x8B) {
        $sqlFile = Join-Path $env:TEMP ("mt-restore-{0}.sql" -f [guid]::NewGuid())
        $in = [System.IO.File]::OpenRead($BackupFile)
        $gzip = New-Object System.IO.Compression.GZipStream($in, [System.IO.Compression.CompressionMode]::Decompress)
        $out = [System.IO.File]::Create($sqlFile)
        try { $gzip.CopyTo($out) } finally { $out.Dispose(); $gzip.Dispose(); $in.Dispose() }
    }

    $rootPassword = ConvertFrom-SecureStringPlain (Read-Host "MySQL '$RootUser' password" -AsSecureString)
    Write-Host 'Restoring (this can take a few minutes)...'
    # The program's backups have no CREATE DATABASE/USE (so they can be test-restored elsewhere): create and select
    # the database first. Script backups (made with --databases) repeat it harmlessly.
    Invoke-MySql -MySqlBin $bin -User $RootUser -Password $rootPassword -Port $Port `
        -Sql ("DROP DATABASE IF EXISTS ``$Database``; " +
              "CREATE DATABASE ``$Database`` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci; " +
              "USE ``$Database``; SOURCE $($sqlFile -replace '\\', '/');") | Out-Null
    Write-Host 'Restore completed.' -ForegroundColor Green
}
finally {
    if ($sqlFile -and $sqlFile -ne $BackupFile) { Remove-Item $sqlFile -Force -ErrorAction SilentlyContinue }
    if ($service) {
        Write-Host "Starting $ServiceName..."
        Start-Service $ServiceName
    }
}
