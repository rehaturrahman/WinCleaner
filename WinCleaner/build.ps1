# Run on Windows with the .NET 10 SDK installed:  powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
dotnet run --project tests\Tests.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed' }
dotnet publish src\App\App.csproj -c Release -o dist
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
Get-FileHash dist\WinCleaner.exe -Algorithm SHA256 | Format-List
