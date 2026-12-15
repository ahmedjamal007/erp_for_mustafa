# Shared helpers for the deployment scripts. Dot-source it: . "$PSScriptRoot\..\common.ps1"
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:MtRoot          = 'C:\MedicalTrading'
$script:MtConfigDir     = Join-Path $MtRoot 'Config'      # secrets: Administrators + SYSTEM only
$script:MtDbSecretsFile = Join-Path $MtConfigDir 'database.secrets.json'
$script:MtBackupCnf     = Join-Path $MtConfigDir 'backup.my.cnf'

function Find-MySqlBin {
    param([string]$Preferred)
    if ($Preferred) { return $Preferred }
    $found = Get-ChildItem 'C:\Program Files\MySQL' -Directory -Filter 'MySQL Server *' -ErrorAction SilentlyContinue |
        Sort-Object { [version]($_.Name -replace 'MySQL Server ', '') } -Descending |
        ForEach-Object { Join-Path $_.FullName 'bin' } |
        Where-Object { Test-Path (Join-Path $_ 'mysql.exe') } |
        Select-Object -First 1
    if (-not $found) { throw 'MySQL client tools not found. Pass -MySqlBin "C:\Program Files\MySQL\MySQL Server X.Y\bin".' }
    return $found
}

function New-RandomSecret {
    param([int]$Length = 32)
    $chars = 'abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'.ToCharArray()
    $bytes = New-Object byte[] $Length
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
}

function ConvertFrom-SecureStringPlain {
    param([securestring]$Secure)
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Secure)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
}

# Restrict a file or folder to Administrators + SYSTEM (+ optional extra account, e.g. the service account).
function Protect-Path {
    param([string]$Path, [string]$ExtraAccount)
    $grants = @('*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F')   # Administrators, SYSTEM
    if ((Get-Item $Path) -isnot [System.IO.DirectoryInfo]) { $grants = $grants -replace '\(OI\)\(CI\)', '' }
    if ($ExtraAccount) { $grants += "${ExtraAccount}:R" }
    & icacls.exe $Path /inheritance:r /grant:r @grants | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls failed for $Path" }
}

# Runs SQL as a MySQL account without putting the password on the command line.
function Invoke-MySql {
    param([string]$MySqlBin, [string]$User, [string]$Password, [int]$Port = 3306, [string]$Sql, [string]$Database)
    $cnf = [System.IO.Path]::GetTempFileName()
    try {
        # Inside double quotes MySQL option files treat \ as an escape character.
        $escaped = $Password -replace '\\', '\\' -replace '"', '\"'
        [System.IO.File]::WriteAllText($cnf, "[client]`nuser=$User`npassword=`"$escaped`"`nhost=127.0.0.1`nport=$Port`n",
            (New-Object System.Text.UTF8Encoding($false)))
        # mysql.exe runs as the current user, who may not be elevated (Development mode): grant them read too,
        # otherwise the Administrators-only ACL makes the file unreadable from a non-admin shell.
        $currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        Protect-Path $cnf -ExtraAccount "*$currentSid"
        $mysqlArgs = @("--defaults-extra-file=$cnf", '--batch', '--skip-column-names', '--default-character-set=utf8mb4')
        if ($Database) { $mysqlArgs += $Database }
        $output = $Sql | & (Join-Path $MySqlBin 'mysql.exe') @mysqlArgs 2>&1
        if ($LASTEXITCODE -ne 0) { throw "MySQL command failed: $output" }
        return $output
    }
    finally { Remove-Item $cnf -Force -ErrorAction SilentlyContinue }
}

function Assert-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this script from PowerShell opened with "Run as administrator".'
    }
}
