<#
.SYNOPSIS
  P13 (INF-06): builds what one deployment needs, into one folder:
    <out>\app\            the published API (copy it to the server)
    <out>\efbundle.exe    the migrations, applied to the database BEFORE the new app starts

.EXAMPLE
  ./tools/deploy/build-release.ps1 -Output E:\release\2027-01-01
  E:\release\2027-01-01\efbundle.exe --connection "<production connection string>"

  The connection string is never written anywhere by this script. See Docs/DEPLOYMENT.md.
#>
param(
    [Parameter(Mandatory = $true)][string]$Output,
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
New-Item -ItemType Directory -Force $Output | Out-Null

Write-Host '1/3 Tests (unit)'
dotnet test (Join-Path $root 'tests\HrSystem.UnitTests') -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed; nothing was built.' }

Write-Host '2/3 Publish the API'
dotnet publish (Join-Path $root 'HrSystem.API\HrSystem.API.csproj') -c Release -r $Runtime --self-contained false -o (Join-Path $Output 'app') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

Write-Host '3/3 Migration bundle'
Push-Location (Join-Path $root 'HrSystem.Infrustructure')
try {
    dotnet ef migrations bundle --startup-project ..\HrSystem.API --project . -r $Runtime --self-contained --force --output (Join-Path $Output 'efbundle.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Migration bundle failed.' }
}
finally {
    Pop-Location
}

Write-Host "Done: $Output"
Write-Host 'Next: back up the database, run efbundle.exe --connection "...", copy app\ to the server, then GET /health.'
