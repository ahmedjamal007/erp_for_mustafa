<#
.SYNOPSIS
  Builds release packages into .\artifacts:
    artifacts\api      - copy to the Main Computer, then run deploy\main-computer\install-api.ps1
    artifacts\desktop  - copy to each client PC (no .NET installation needed: self-contained)
#>
[CmdletBinding()]
param([string]$Runtime = 'win-x64')
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
$out = Join-Path $root 'artifacts'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue

dotnet test --solution "$root\MedicalTrading.slnx" -c Release
if ($LASTEXITCODE -ne 0) { throw 'Tests failed: nothing was published.' }

dotnet publish "$root\src\MedicalTrading.Api" -c Release -r $Runtime --self-contained true -o "$out\api"
if ($LASTEXITCODE -ne 0) { throw 'API publish failed.' }
dotnet publish "$root\src\MedicalTrading.Desktop" -c Release -r $Runtime --self-contained true -p:PublishSingleFile=true -o "$out\desktop"
if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }

Write-Host "Packages ready in $out" -ForegroundColor Green
