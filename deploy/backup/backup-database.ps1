<#
.SYNOPSIS
  Full, consistent backup of the medical_trading database (users keep working during the backup).

.DESCRIPTION
  - mysqldump --single-transaction: an InnoDB snapshot, no table locks, safe while the system is in use.
  - Output: <BackupDirectory>\medical_trading_yyyy-MM-dd_HHmmss.sql.gz (compressed)
  - Keeps the newest -KeepDays days of backups and deletes older ones.
  - -CopyTo: ALSO copy each backup to a second location (USB disk, another PC's shared folder).
    A backup stored only on the Main Computer is lost together with that computer: always use -CopyTo.
  Exit code 0 = success, 1 = failure (visible in Task Scheduler "Last Run Result").

.EXAMPLE
  .\backup-database.ps1 -CopyTo '\\OFFICE-PC2\MT-Backups'
#>
[CmdletBinding()]
param(
    [string]$BackupDirectory = 'C:\MedicalTrading\Backups',
    [string]$CopyTo,
    [int]$KeepDays = 30,
    [string]$Database = 'medical_trading',
    [string]$CredentialsFile,
    [string]$MySqlBin
)
. "$PSScriptRoot\..\common.ps1"

if (-not $CredentialsFile) {
    $CredentialsFile = if (Test-Path $MtBackupCnf) { $MtBackupCnf } else { Join-Path $env:APPDATA 'MedicalTrading\backup.my.cnf' }
}
if (-not (Test-Path $CredentialsFile)) { throw "Backup credentials not found ($CredentialsFile). Run deploy\mysql\setup-database.ps1 first." }

$bin = Find-MySqlBin $MySqlBin
New-Item -ItemType Directory -Force $BackupDirectory | Out-Null
$logFile = Join-Path $BackupDirectory 'backup.log'
function Write-Log([string]$message) {
    $line = '{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $message
    Add-Content -Path $logFile -Value $line
    Write-Host $line
}

$stamp   = Get-Date -Format 'yyyy-MM-dd_HHmmss'
$sqlFile = Join-Path $BackupDirectory "${Database}_$stamp.sql"
$gzFile  = "$sqlFile.gz"

try {
    Write-Log "Backup started: $Database"
    $dumpArgs = @(
        "--defaults-extra-file=$CredentialsFile",
        '--single-transaction', '--quick', '--routines', '--triggers', '--events',
        '--no-tablespaces', '--set-gtid-purged=OFF', '--default-character-set=utf8mb4',
        '--hex-blob', "--result-file=$sqlFile", '--databases', $Database
    )
    $output = & (Join-Path $bin 'mysqldump.exe') @dumpArgs 2>&1
    if ($LASTEXITCODE -ne 0) { throw "mysqldump failed: $output" }

    # A complete dump always ends with this marker; a missing marker means a truncated file.
    $tail = Get-Content $sqlFile -Tail 1
    if ($tail -notmatch 'Dump completed') { throw 'Backup file is incomplete (no "Dump completed" marker).' }

    $in = [System.IO.File]::OpenRead($sqlFile)
    $out = [System.IO.File]::Create($gzFile)
    $gzip = New-Object System.IO.Compression.GZipStream($out, [System.IO.Compression.CompressionLevel]::Optimal)
    try { $in.CopyTo($gzip) } finally { $gzip.Dispose(); $out.Dispose(); $in.Dispose() }
    Remove-Item $sqlFile -Force

    $sizeMb = [math]::Round((Get-Item $gzFile).Length / 1MB, 2)
    Write-Log "Backup written: $gzFile ($sizeMb MB)"

    if ($CopyTo) {
        New-Item -ItemType Directory -Force $CopyTo | Out-Null
        Copy-Item $gzFile -Destination $CopyTo -Force
        Write-Log "Copied to: $CopyTo"
    }

    $cutoff = (Get-Date).AddDays(-$KeepDays)
    foreach ($dir in @($BackupDirectory, $CopyTo) | Where-Object { $_ }) {
        Get-ChildItem $dir -Filter "${Database}_*.sql.gz" | Where-Object LastWriteTime -lt $cutoff | ForEach-Object {
            Remove-Item $_.FullName -Force
            Write-Log "Deleted old backup: $($_.FullName)"
        }
    }
    Write-Log 'Backup finished successfully.'
    exit 0
}
catch {
    Remove-Item $sqlFile -Force -ErrorAction SilentlyContinue
    Write-Log "BACKUP FAILED: $($_.Exception.Message)"
    exit 1
}
