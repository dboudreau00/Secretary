param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

dotnet build Secretary.slnx -c Release
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

if (-not $SkipTests) {
  dotnet test tests\Secretary.Tests -c Release --no-build
  if ($LASTEXITCODE -ne 0) { throw 'tests failed' }
}

New-Item -ItemType Directory -Force dist | Out-Null
Copy-Item src\Secretary\bin\Release\net48\Secretary.exe dist\Secretary.exe -Force
Get-Item dist\Secretary.exe | Select-Object Name, Length, LastWriteTime
