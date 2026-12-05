# Runs the core tests, then publishes Spanreed.exe (self-contained, win-x64).
# Usage: .\build.ps1 [-SkipTests] [-Out artifacts\Spanreed]
param([switch]$SkipTests, [string]$Out = "artifacts\Spanreed")
$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    if (-not $SkipTests) {
        dotnet run --project tests\Spanreed.Tests -c Release; if ($LASTEXITCODE) { throw "core tests failed" }
        if (Get-Command lua5.1 -ErrorAction SilentlyContinue) {
            lua5.1 tests\addon\addon_test.lua $PSScriptRoot; if ($LASTEXITCODE) { throw "addon tests failed" }
        }
    }
    dotnet publish src\Spanreed.App -c Release -r win-x64 -p:Platform=x64 -o $Out; if ($LASTEXITCODE) { throw "publish failed" }
    Get-Item (Join-Path $Out "Spanreed.exe") | Select-Object FullName, Length
} finally { Pop-Location }
