# Run the bootstrap path against synthetic ZIPs under one disposable root. Only the network and
# Authenticode services are replaced. No payload is executed and both shortcut and PATH writes are disabled.
param([string]$Harness = (Join-Path $PSScriptRoot '../Spanreed.Tests/bin/Release/net10.0/Spanreed.Tests.dll'))

$ErrorActionPreference = 'Stop'
$Harness = (Resolve-Path -LiteralPath $Harness).Path
$source = [IO.File]::ReadAllText((Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Install-Spanreed.ps1')).Path)
$temp = [IO.Directory]::CreateTempSubdirectory('spanreed-installer-test-')
if ($temp.Parent.FullName -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) { throw 'Unexpected fixture path.' }
$zipPath = Join-Path $temp.FullName 'fixture.zip'
$scriptPath = Join-Path $temp.FullName 'Install-Spanreed.ps1'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$versionedDll = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'System.Runtime.dll'
$release = [Diagnostics.FileVersionInfo]::GetVersionInfo($versionedDll).ProductVersion.Split('+')[0]
$assetName = "spanreed-$release-win-x64.zip"
$files = [ordered]@{}
foreach ($name in 'Spanreed.exe', 'Spanreed.Core.dll', 'Spanreed.deps.json', 'Spanreed.runtimeconfig.json',
    'Spanreed.pri', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'System.Private.CoreLib.dll', 'Microsoft.ui.xaml.dll',
    'Microsoft.WinUI.dll', 'WinRT.Runtime.dll', 'Microsoft.WindowsAppRuntime.dll', 'locales/en US/extra.dll') {
    $files[$name] = $utf8.GetBytes("fixture $name")
}
$files['Spanreed.dll'] = [IO.File]::ReadAllBytes($versionedDll)
$files["assets/caf$([char]0xe9).dat"] = [byte[]]@()
$signature = [pscustomobject]@{ Status = 'Valid'; TimeStamperCertificate = 'fixture'; SignerCertificate = [pscustomobject]@{} }
$signature.SignerCertificate | Add-Member -MemberType ScriptMethod -Name GetNameInfo -Value { 'Joseph Hanson' }

function Invoke-FixtureInstaller([string]$Root) {
    # Test doubles live only in this function's scope and accept only this fixture's paths and URLs.
    $services = @{
        'Get-AuthenticodeSignature' = {
            param([string]$LiteralPath)
            if (-not $LiteralPath.StartsWith($temp.FullName + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
                -not [IO.File]::Exists($LiteralPath)) { throw "Unexpected signature request: $LiteralPath" }
            $signature
        }
        'Invoke-RestMethod'         = {
            param([string]$Uri, $Headers)
            if ($Uri -cne "https://api.github.com/repos/jahanson/spanreed/releases/tags/app-v$release" -or -not $Headers) { throw "Unexpected release URL: $Uri" }
            @{ draft = $false; assets = @(@{ name = $assetName; browser_download_url = 'https://spanreed.invalid/test.zip' }) }
        }
        'Invoke-WebRequest'         = {
            param([string]$Uri, [string]$OutFile)
            if ($Uri -cne 'https://spanreed.invalid/test.zip' -or -not $OutFile.StartsWith($Root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Unexpected download: $Uri to $OutFile"
            }
            [IO.File]::Copy($zipPath, $OutFile)
        }
    }
    foreach ($service in $services.GetEnumerator()) { Set-Item -LiteralPath ('Function:' + $service.Key) -Value $service.Value }
    & $scriptPath -InstallRoot $Root -ShortcutDirectory (Join-Path $temp.FullName 'shortcuts') -NoShortcut -NoPath
}

function Write-FixturePackage {
    $stream = [IO.File]::Create($zipPath)
    try {
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            foreach ($name in $files.Keys) {
                $entry = $zip.CreateEntry($name).Open()
                try { $entry.Write($files[$name], 0, $files[$name].Length) }
                finally { $entry.Dispose() }
            }
        }
        finally { $zip.Dispose() }
    }
    finally { $stream.Dispose() }
    $digest = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $stamped = $source.Replace('__SPANREED_VERSION__', $release).Replace('__SPANREED_ZIP_SHA256__', $digest)
    [IO.File]::WriteAllText($scriptPath, $stamped, $utf8)
    return $digest
}

function Assert-AppReadiness([string]$Folder, [int]$ExpectedExitCode) {
    $PSNativeCommandUseErrorActionPreference = $false
    & dotnet $Harness --check-installed-app $Folder
    if ($LASTEXITCODE -ne $ExpectedExitCode) {
        throw "The C# readiness check for $Folder returned $LASTEXITCODE, expected $ExpectedExitCode."
    }
}

function Assert-Refused([string]$Root, [string]$Reason) {
    try { $null = Invoke-FixtureInstaller -Root $Root }
    catch {
        if (-not $_.Exception.Message.Contains($Reason, [StringComparison]::Ordinal)) { throw }
        return
    }
    throw "Expected the installer to refuse this fixture: $Reason"
}

try {
    $zipHash = Write-FixturePackage
    $root = Join-Path $temp.FullName 'programs'
    $installed = Invoke-FixtureInstaller -Root $root
    $folder = Join-Path $root "v$release"
    $manifest = Join-Path $folder '.spanreed-package.sha256'
    # Derive every expected row from the original fixture bytes, independently of extraction.
    [string[]]$rows = foreach ($pair in $files.GetEnumerator()) {
        '{0}  {1}' -f [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([byte[]]$pair.Value)).ToLowerInvariant(), $pair.Key
    }
    [Array]::Sort($rows, [StringComparer]::Ordinal)
    $body = [string]::Join("`n", $rows) + "`n"
    $bodyHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($utf8.GetBytes($body))).ToLowerInvariant()
    $expected = "Spanreed-Inventory-v1`t$release`t$($files.Count)`t$zipHash`t$bodyHash`n$body"
    if ($installed.InstallDirectory -cne $folder -or -not [Linq.Enumerable]::SequenceEqual[byte]([IO.File]::ReadAllBytes($manifest), $utf8.GetBytes($expected)) -or
        -not [IO.File]::Exists((Join-Path $folder 'locales/en US/extra.dll'))) { throw 'The promoted app differs from the fixture inventory.' }
    Write-Output 'PASS bootstrap inventory covers the verified ZIP, including nested and empty files'

    Assert-AppReadiness -Folder $folder -ExpectedExitCode 0
    $conflict = Join-Path $folder 'locales/en US/extra.dll'
    $changed = $files['locales/en US/extra.dll'].Clone()
    $changed[0] = $changed[0] -bxor 1
    [IO.File]::WriteAllBytes($conflict, $changed)
    Assert-AppReadiness -Folder $folder -ExpectedExitCode 1
    [IO.File]::WriteAllBytes($conflict, $files['locales/en US/extra.dll'])
    $emptyAsset = Join-Path $folder "assets/caf$([char]0xe9).dat"
    [IO.File]::Delete($emptyAsset)
    Assert-AppReadiness -Folder $folder -ExpectedExitCode 1
    [IO.File]::WriteAllBytes($emptyAsset, [byte[]]@())
    Assert-AppReadiness -Folder $folder -ExpectedExitCode 0
    Write-Output 'PASS the desktop reader accepts the bootstrap and rejects changed or missing files'

    [IO.File]::Delete($manifest)
    [IO.File]::WriteAllText($conflict, 'existing conflict')
    Assert-Refused -Root $root -Reason 'Version already exists'
    if ([IO.File]::Exists($manifest) -or [IO.File]::ReadAllText($conflict) -cne 'existing conflict') { throw 'An existing folder was overwritten or given a new inventory.' }
    Write-Output 'PASS existing unverified folder and its conflicting bytes are preserved'

    $rejected = Join-Path $temp.FullName 'rejected'
    [IO.File]::AppendAllText($zipPath, 'changed after stamping')
    Assert-Refused -Root $rejected -Reason 'Checksum mismatch'
    $files['.spanreed-package.sha256'] = $utf8.GetBytes('reserved')
    $null = Write-FixturePackage
    Assert-Refused -Root $rejected -Reason 'Reserved or unsupported package entry'
    $files.Remove('.spanreed-package.sha256')
    $files.Remove('Microsoft.ui.xaml.dll')
    $null = Write-FixturePackage
    Assert-Refused -Root $rejected -Reason 'Missing or empty launch file'
    if (Test-Path -LiteralPath (Join-Path $rejected "v$release")) { throw 'A rejected package was promoted.' }
    Write-Output 'PASS checksum mismatch, reserved inventory and incomplete runtime all stop promotion'
}
finally { Remove-Item -LiteralPath $temp.FullName -Recurse -Force }
