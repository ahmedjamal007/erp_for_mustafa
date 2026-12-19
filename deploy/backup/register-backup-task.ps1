<#
.SYNOPSIS
  Schedules the automatic daily backup in Windows Task Scheduler (run as administrator).

.EXAMPLE
  .\register-backup-task.ps1 -At '23:00' -CopyTo 'E:\MT-Backups'
#>
[CmdletBinding()]
param(
    [string]$At = '23:00',
    [Parameter(Mandatory)] [string]$CopyTo,
    [string]$BackupDirectory = 'C:\MedicalTrading\Backups',
    [int]$KeepDays = 30,
    [string]$TaskName = 'MedicalTrading - Daily database backup'
)
. "$PSScriptRoot\..\common.ps1"
Assert-Administrator

# Copy the scripts next to the installation so the task does not depend on the source folder.
$scriptDir = Join-Path $MtRoot 'Scripts'
New-Item -ItemType Directory -Force (Join-Path $scriptDir 'backup') | Out-Null
Copy-Item "$PSScriptRoot\..\common.ps1" $scriptDir -Force
Copy-Item "$PSScriptRoot\backup-database.ps1" (Join-Path $scriptDir 'backup') -Force
$script = Join-Path $scriptDir 'backup\backup-database.ps1'

$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument (
    "-NoProfile -ExecutionPolicy Bypass -File `"$script`" -BackupDirectory `"$BackupDirectory`" -CopyTo `"$CopyTo`" -KeepDays $KeepDays")
$trigger = New-ScheduledTaskTrigger -Daily -At $At
# Run as SYSTEM: works when nobody is signed in, and can read C:\MedicalTrading\Config.
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 2) `
    -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 15)

Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Write-Host "Scheduled '$TaskName' daily at $At (copy to $CopyTo, keep $KeepDays days)." -ForegroundColor Green
Write-Host 'NOTE: if -CopyTo is a network share, give the Main Computer account (MAINPC$) write access to it,'
Write-Host '      or use a local/USB drive. Check the result in backup.log after the first run.'
Write-Host "Test it now with: Start-ScheduledTask -TaskName '$TaskName'"
