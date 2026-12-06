<#
.SYNOPSIS
Installs the Spanreed release this script was published with, for the current Windows user.
.DESCRIPTION
Every Spanreed app release (tag app-v<version>) publishes its own signed Install-Spanreed.ps1. Before
signing it, the release workflow writes that release's version and the SHA-256 of
spanreed-<version>-win-x64.zip into this script, so the script's Authenticode signature vouches for
every file in the zip. The source copy in the repository has no version or hash and refuses to run.

Runs in 64-bit PowerShell 7.4 or newer. Started from Windows PowerShell 5.1, it hands itself to pwsh
with the same arguments. Downloads from the public jahanson/spanreed releases over HTTPS; no sign-in is
needed. The app is self-contained, so no .NET or Windows App SDK install is needed. Each
version gets its own folder; earlier versions are kept and an existing version is never overwritten. The
spanreed command (InstallRoot\bin\spanreed.cmd) and the Start Menu shortcut point at the version just
installed. Installation never starts Spanreed, never elevates, and never touches a game folder: the app's
"Install addon" button does that, from the addon's own releases. After this, the app updates itself.
.PARAMETER InstallRoot
Application directory. Defaults to LocalApplicationData\Programs\Spanreed.
.PARAMETER ShortcutDirectory
Shortcut location. Defaults to the current user's Start Menu Programs folder.
.PARAMETER NoShortcut
Do not create or update the Spanreed Start Menu shortcut.
.PARAMETER NoPath
Do not add InstallRoot\bin, the folder holding the spanreed command, to the user PATH.
.EXAMPLE
Invoke-WebRequest https://github.com/jahanson/spanreed/releases/latest/download/Install-Spanreed.ps1 -OutFile "$env:TEMP\Install-Spanreed.ps1"
pwsh -NoProfile -File "$env:TEMP\Install-Spanreed.ps1" -WhatIf
.EXAMPLE
pwsh -NoProfile -File "$env:TEMP\Install-Spanreed.ps1" -InstallRoot V:\Apps\Spanreed -NoShortcut -NoPath
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$InstallRoot = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Spanreed'),
    [string]$ShortcutDirectory = [Environment]::GetFolderPath('Programs'),
    [switch]$NoShortcut,
    [switch]$NoPath
)

# Windows PowerShell 5.1 can start this script but not run it, so hand it to PowerShell 7 with the same
# arguments. The whole file must still parse in Windows PowerShell 5.1 (CI checks the hand-off).
if ($PSVersionTable.PSEdition -ne 'Core') {
    $pwsh = Get-Command pwsh -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $pwsh) {
        throw 'The Spanreed installer needs PowerShell 7.4 or newer. Install it with "winget install -e Microsoft.PowerShell", open a new terminal and run this again.'
    }
    if ([string]::IsNullOrEmpty($PSCommandPath)) { throw 'Run the downloaded Install-Spanreed.ps1 file directly.' }
    $forward = @('-NoLogo', '-NoProfile', '-File', $PSCommandPath)
    foreach ($bound in $PSBoundParameters.GetEnumerator()) {
        if ($bound.Value -is [System.Management.Automation.SwitchParameter]) {
            if ($bound.Value.IsPresent) { $forward += '-' + $bound.Key }
            continue
        }
        # Windows PowerShell quotes an argument that has spaces but leaves a trailing backslash to escape the
        # closing quote, so drop it.
        $text = [string]$bound.Value
        if ($text -match '\s') { $text = $text.TrimEnd('\') }
        $forward += '-' + $bound.Key
        $forward += $text
    }
    & $pwsh.Source @forward
    exit $LASTEXITCODE
}

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# The release workflow replaces these two values, then signs the script.
$releaseVersion = '__SPANREED_VERSION__'
$zipSha256 = '__SPANREED_ZIP_SHA256__'
$repository = 'jahanson/spanreed'
$expectedPublisher = 'Joseph Hanson'

$version = $PSVersionTable.PSVersion
if ($version.Major -lt 7 -or ($version.Major -eq 7 -and $version.Minor -lt 4) -or -not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw 'Run this installer in 64-bit PowerShell 7.4 or newer on Windows ("winget install -e Microsoft.PowerShell").'
}
if ($releaseVersion -cnotmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or $zipSha256 -cnotmatch '^[0-9a-f]{64}$') {
    throw 'This is the unsigned source copy. Download Install-Spanreed.ps1 from a Spanreed release and run that.'
}

foreach ($path in @($InstallRoot, $ShortcutDirectory)) {
    if ([string]::IsNullOrWhiteSpace($path) -or -not [IO.Path]::IsPathFullyQualified($path) -or $path.Contains('"') -or $path.Contains(';')) {
        throw 'Locations must be nonempty absolute filesystem paths without quotes or semicolons.'
    }
}
$InstallRoot = [IO.Path]::GetFullPath($InstallRoot).TrimEnd('\')
$ShortcutDirectory = [IO.Path]::GetFullPath($ShortcutDirectory)

function Assert-SignedByPublisher {
    param([string]$Path, [string]$Name)
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.TimeStamperCertificate) {
        throw "Invalid or untimestamped signature on ${Name}: $($signature.Status)"
    }
    $signer = $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
    if ($signer -cne $expectedPublisher) { throw "Unexpected publisher for ${Name}: $signer" }
}

# The ZIP authenticated by this installer's signature defines the paths and their expected bytes.
# Record them for the app's offline readiness check before the staged payload is promoted.
function Expand-VerifiedPackage {
    param([string]$Zip, [string]$Payload, [string]$Version, [string]$ExpectedHash)
    $inventoryName = '.spanreed-package.sha256'
    $hashes = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    $paths = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    $rows = [Collections.Generic.List[string]]::new()
    $stream = [IO.File]::OpenRead($Zip)
    try {
        $zipHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant()
        if ($zipHash -cne $ExpectedHash) { throw "Checksum mismatch: $Zip is not the file this installer was signed for." }
        $stream.Position = 0
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
        try {
            foreach ($entry in $archive.Entries) {
                $name = $entry.FullName
                $isDirectory = $name.EndsWith('/', [StringComparison]::Ordinal)
                if ($isDirectory) { $name = $name.Substring(0, $name.Length - 1) }
                $parts = $name.Split('/')
                $unixType = ($entry.ExternalAttributes -shr 16) -band 0xf000
                $expectedType = if ($isDirectory) { 0x4000 } else { 0x8000 }
                if ([string]::Equals($parts[0], $inventoryName, [StringComparison]::OrdinalIgnoreCase) -or ($entry.ExternalAttributes -band 0x400) -ne 0 -or
                    ($unixType -ne 0 -and $unixType -ne $expectedType)) { throw "Reserved or unsupported package entry: $name" }
                $prefix = ''
                for ($i = 0; $i -lt $parts.Length; $i++) {
                    $part = $parts[$i]
                    $device = $part.Split('.')[0].TrimEnd(' ')
                    if ($part.Length -eq 0 -or $part -match '[\p{Cc}<>:"\\|?*]|[. ]$' -or
                        $device -match '^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9\u00b9\u00b2\u00b3])$') {
                        throw "Invalid Windows package path: $name"
                    }
                    $prefix = if ($i -eq 0) { $part } else { "$prefix/$part" }
                    $folder = $isDirectory -or $i -lt $parts.Length - 1
                    $spelling = if ($folder) { "$prefix/" } else { $prefix }
                    if ($paths.ContainsKey($prefix) -and (-not $folder -or -not [string]::Equals($paths[$prefix], $spelling, [StringComparison]::Ordinal))) {
                        throw "Conflicting package paths: $name"
                    }
                    $paths[$prefix] = $spelling
                }
                if ($isDirectory) {
                    if ($entry.Length -ne 0) { throw "Package directory entry contains data: $name" }
                    continue
                }
                $inputStream = $entry.Open()
                try { $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($inputStream)).ToLowerInvariant() }
                finally { $inputStream.Dispose() }
                $hashes.Add($name, $digest)
                $rows.Add("$digest  $name")
            }
            [IO.Compression.ZipFileExtensions]::ExtractToDirectory($archive, $Payload)
        }
        finally { $archive.Dispose() }
    }
    finally { $stream.Dispose() }

    $verifiedFiles = 0
    foreach ($item in Get-ChildItem -LiteralPath $Payload -Force -Recurse) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Link in staged package: $($item.FullName)" }
        if ($item.PSIsContainer) { continue }
        $relative = [IO.Path]::GetRelativePath($Payload, $item.FullName).Replace('\', '/')
        if (-not $hashes.ContainsKey($relative) -or (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ine $hashes[$relative]) {
            throw "Staged package file differs from the verified ZIP: $relative"
        }
        $verifiedFiles++
    }
    if ($verifiedFiles -ne $rows.Count) { throw 'The staged package is missing files from the verified ZIP.' }
    foreach ($required in 'Spanreed.exe', 'Spanreed.dll', 'Spanreed.Core.dll', 'Spanreed.deps.json', 'Spanreed.runtimeconfig.json',
        'Spanreed.pri', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'System.Private.CoreLib.dll', 'Microsoft.ui.xaml.dll',
        'Microsoft.WinUI.dll', 'WinRT.Runtime.dll', 'Microsoft.WindowsAppRuntime.dll') {
        if (-not $hashes.ContainsKey($required) -or [IO.FileInfo]::new((Join-Path $Payload $required)).Length -le 0) {
            throw "Missing or empty launch file in the verified ZIP: $required"
        }
    }
    $rows.Sort([StringComparer]::Ordinal)
    $body = ($rows -join "`n") + "`n"
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $bodyHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($utf8.GetBytes($body))).ToLowerInvariant()
    $count = $rows.Count.ToString([CultureInfo]::InvariantCulture)
    return "Spanreed-Inventory-v1`t$Version`t$count`t$zipHash`t$bodyHash`n$body"
}

# The zip hash above is only trustworthy while this file's own signature is intact.
if ([string]::IsNullOrEmpty($PSCommandPath)) { throw 'Run the downloaded Install-Spanreed.ps1 file directly.' }
Assert-SignedByPublisher -Path $PSCommandPath -Name 'Install-Spanreed.ps1'

$tag = "app-v$releaseVersion"
$assetName = "spanreed-$releaseVersion-win-x64.zip"
$headers = @{ Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28' }
try {
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/tags/$tag" -Headers $headers
}
catch {
    throw "Could not read release $tag from ${repository}: $($_.Exception.Message)"
}
if ($release.draft) { throw "Release $tag is still a draft." }
$assets = @($release.assets | Where-Object name -CEQ $assetName)
if ($assets.Count -ne 1) { throw "Missing or ambiguous asset: $assetName" }

# Version folders are v<version>, as before the app and addon were released separately, so the app's own
# updater finds every version side by side.
$folderName = "v$releaseVersion"
$destination = Join-Path $InstallRoot $folderName
$binDirectory = Join-Path $InstallRoot 'bin'
if (Test-Path -LiteralPath $destination) {
    throw "Version already exists: $destination. Choose another -InstallRoot to reinstall; existing files are never overwritten."
}
if (-not $PSCmdlet.ShouldProcess($destination, "Install Spanreed $releaseVersion and point the spanreed command at it (Start Menu shortcut: $(-not $NoShortcut); add $binDirectory to the user PATH: $(-not $NoPath))")) {
    return
}

# Stage on the destination volume so the final step is one rename. Failures keep the staging folder.
$null = New-Item -ItemType Directory -Path $InstallRoot -Force
$stage = Join-Path $InstallRoot ('.install-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $stage
try {
    $zip = Join-Path $stage $assetName
    Invoke-WebRequest -Uri $assets[0].browser_download_url -OutFile $zip
    $payload = Join-Path $stage 'payload'
    $inventory = Expand-VerifiedPackage -Zip $zip -Payload $payload -Version $releaseVersion -ExpectedHash $zipSha256
    # The zip hash already covers every file; these checks catch a release built or signed wrongly.
    foreach ($name in @('Spanreed.exe', 'Spanreed.dll', 'Spanreed.Core.dll')) {
        Assert-SignedByPublisher -Path (Join-Path $payload $name) -Name $name
    }
    $reported = (Get-Item -LiteralPath (Join-Path $payload 'Spanreed.dll')).VersionInfo.ProductVersion
    if ($null -eq $reported -or $reported.Split('+')[0] -cne $releaseVersion) {
        throw "Spanreed.dll reports version '$reported', expected $releaseVersion."
    }
    $rootPrefix = $InstallRoot + '\'
    if (-not $payload.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase) -or
        -not $destination.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Installation paths escaped InstallRoot.'
    }
    $receipt = [Text.UTF8Encoding]::new($false, $true).GetBytes($inventory)
    if ($receipt.Length -gt 8MB) { throw 'App package inventory exceeds the desktop reader limit.' }
    $outputStream = [IO.File]::Open((Join-Path $payload '.spanreed-package.sha256'), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $outputStream.Write($receipt, 0, $receipt.Length) }
    finally { $outputStream.Dispose() }
    [IO.Directory]::Move($payload, $destination)
    $shortcutPath = $null
    if (-not $NoShortcut) {
        $null = New-Item -ItemType Directory -Path $ShortcutDirectory -Force
        $shortcutPath = Join-Path $ShortcutDirectory 'Spanreed.lnk'
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($shortcutPath)
        $shortcut.TargetPath = Join-Path $destination 'Spanreed.exe'
        $shortcut.WorkingDirectory = $destination
        $shortcut.Description = 'Spanreed: syncs your WoW Forever play sessions'
        $shortcut.Save()
    }

    # The spanreed command is a launcher in InstallRoot\bin. Only that folder goes on PATH, so the app's own
    # DLLs never join other programs' DLL search path. It finds the app relative to itself (%~dp0), so a
    # non-ASCII profile path never has to pass through the batch file's code page; start returns at once.
    $null = New-Item -ItemType Directory -Path $binDirectory -Force
    $commandPath = Join-Path $binDirectory 'spanreed.cmd'
    $launcher = @(
        '@echo off'
        "rem Written by Install-Spanreed.ps1 for Spanreed $releaseVersion. Starts that version and returns."
        "start `"`" /D `"%~dp0..\$folderName`" `"%~dp0..\$folderName\Spanreed.exe`" %*"
    ) -join "`r`n"
    $pending = Join-Path $binDirectory ('.spanreed-' + [guid]::NewGuid().ToString('N') + '.tmp')
    [IO.File]::WriteAllText($pending, $launcher + "`r`n", [Text.Encoding]::ASCII)
    Move-Item -LiteralPath $pending -Destination $commandPath -Force

    $pathUpdated = $false
    if (-not $NoPath) {
        $isBinEntry = {
            $entry = [Environment]::ExpandEnvironmentVariables($_)
            [IO.Path]::IsPathFullyQualified($entry) -and
            [string]::Equals([IO.Path]::GetFullPath($entry).TrimEnd('\'), $binDirectory, [StringComparison]::OrdinalIgnoreCase)
        }
        # Read and write the raw registry value so %VARIABLE% entries and their REG_EXPAND_SZ type survive.
        $environmentKey = Get-Item -LiteralPath 'HKCU:\Environment'
        $current = "$($environmentKey.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames))"
        $kind = if ($null -ne $environmentKey.GetValue('Path')) { $environmentKey.GetValueKind('Path') } else { [Microsoft.Win32.RegistryValueKind]::ExpandString }
        if (@($current.Split(';', [StringSplitOptions]::RemoveEmptyEntries).Where($isBinEntry)).Count -eq 0) {
            $updated = (@($current.Split(';', [StringSplitOptions]::RemoveEmptyEntries)) + $binDirectory) -join ';'
            Set-ItemProperty -LiteralPath 'HKCU:\Environment' -Name Path -Value $updated -Type $kind
            # Tell Explorer and new terminals that the environment changed.
            if (-not ('Spanreed.Installer.Environment' -as [type])) {
                Add-Type -Namespace Spanreed.Installer -Name Environment -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);
'@
            }
            # HWND_BROADCAST, WM_SETTINGCHANGE, SMTO_ABORTIFHUNG, 5 s per window.
            $broadcastResult = [UIntPtr]::Zero
            $null = [Spanreed.Installer.Environment]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$broadcastResult)
            $pathUpdated = $true
        }
        # Make the command available in this session too (effective when the script runs in the caller's scope).
        if (@($env:Path.Split(';', [StringSplitOptions]::RemoveEmptyEntries).Where($isBinEntry)).Count -eq 0) {
            $env:Path = (@($env:Path.Split(';', [StringSplitOptions]::RemoveEmptyEntries)) + $binDirectory) -join ';'
        }
    }

    Remove-Item -LiteralPath $stage -Recurse -Force
    [pscustomobject]@{
        Version          = $releaseVersion
        InstallDirectory = $destination
        Command          = $commandPath
        UserPathUpdated  = $pathUpdated
        Shortcut         = $shortcutPath
    }
    if ($pathUpdated) {
        Write-Information -MessageData "Added $binDirectory to your user PATH. Open a new terminal window, then run: spanreed" -InformationAction Continue
    }
}
catch {
    Write-Warning "Installation did not complete. Download and validation evidence remains in $stage. Earlier versions were kept."
    throw
}
