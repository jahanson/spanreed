#Requires -Version 7.4
<#
.SYNOPSIS
Installs the Spanreed release this script was published with, for the current Windows user.
.DESCRIPTION
Every Spanreed release publishes its own signed Install-Spanreed.ps1. Before signing it, the release
workflow writes that release's version and the SHA-256 of spanreed-<version>-win-x64.zip into this
script, so the script's Authenticode signature vouches for every file in the zip. The source copy in
the repository has no version or hash and refuses to run.

Requires GitHub CLI signed in with access to jahanson/spanreed while the repository is private. The app
is self-contained, so no .NET or Windows App SDK install is needed. Each version gets its own folder;
earlier versions are kept and an existing version is never overwritten. Installation never starts
Spanreed, never elevates, and never touches a game folder: the app's "Install addon" button does that.
.PARAMETER InstallRoot
Application directory. Defaults to LocalApplicationData\Programs\Spanreed.
.PARAMETER ShortcutDirectory
Shortcut location. Defaults to the current user's Start Menu Programs folder.
.PARAMETER NoShortcut
Do not create or update the Spanreed Start Menu shortcut.
.EXAMPLE
gh release download --repo jahanson/spanreed --pattern Install-Spanreed.ps1 --dir $env:TEMP --clobber
& (Join-Path $env:TEMP 'Install-Spanreed.ps1') -WhatIf
.EXAMPLE
& (Join-Path $env:TEMP 'Install-Spanreed.ps1') -InstallRoot V:\Apps\Spanreed -NoShortcut
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$InstallRoot = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Spanreed'),
    [string]$ShortcutDirectory = [Environment]::GetFolderPath('Programs'),
    [switch]$NoShortcut
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# The release workflow replaces these two values, then signs the script.
$releaseVersion = '__SPANREED_VERSION__'
$zipSha256 = '__SPANREED_ZIP_SHA256__'
$repository = 'jahanson/spanreed'
$expectedPublisher = 'Joseph Hanson'

if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw 'Run this installer in 64-bit PowerShell 7.4 or newer on Windows.'
}
if ($releaseVersion -cnotmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or $zipSha256 -cnotmatch '^[0-9a-f]{64}$') {
    throw 'This is the unsigned source copy. Download Install-Spanreed.ps1 from a Spanreed release and run that.'
}

function Assert-SignedByPublisher {
    param([string]$Path, [string]$Name)
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.TimeStamperCertificate) {
        throw "Invalid or untimestamped signature on ${Name}: $($signature.Status)"
    }
    $signer = $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
    if ($signer -cne $expectedPublisher) { throw "Unexpected publisher for ${Name}: $signer" }
}

# The zip hash above is only trustworthy while this file's own signature is intact.
if ([string]::IsNullOrEmpty($PSCommandPath)) { throw 'Run the downloaded Install-Spanreed.ps1 file directly.' }
Assert-SignedByPublisher -Path $PSCommandPath -Name 'Install-Spanreed.ps1'
$null = Get-Command gh -CommandType Application -ErrorAction Stop

foreach ($path in @($InstallRoot, $ShortcutDirectory)) {
    if ([string]::IsNullOrWhiteSpace($path) -or -not [IO.Path]::IsPathFullyQualified($path) -or $path.Contains('"')) {
        throw 'Locations must be nonempty absolute filesystem paths without quotes.'
    }
}
$InstallRoot = [IO.Path]::GetFullPath($InstallRoot).TrimEnd('\')
$ShortcutDirectory = [IO.Path]::GetFullPath($ShortcutDirectory)

$tag = "v$releaseVersion"
$assetName = "spanreed-$releaseVersion-win-x64.zip"
$json = & gh api "repos/$repository/releases/tags/$tag"
if ($LASTEXITCODE -ne 0) { throw "Could not read release $tag. Check gh auth status and access to $repository." }
$release = $json | ConvertFrom-Json
if ($release.draft) { throw "Release $tag is still a draft." }
if (@($release.assets | Where-Object name -CEQ $assetName).Count -ne 1) { throw "Missing or ambiguous asset: $assetName" }

$destination = Join-Path $InstallRoot $tag
if (Test-Path -LiteralPath $destination) {
    throw "Version already exists: $destination. Choose another -InstallRoot to reinstall; existing files are never overwritten."
}
if (-not $PSCmdlet.ShouldProcess($destination, "Install Spanreed $releaseVersion and configure the current-user shortcut (enabled: $(-not $NoShortcut))")) {
    return
}

# Stage on the destination volume so the final step is one rename. Failures keep the staging folder.
$null = New-Item -ItemType Directory -Path $InstallRoot -Force
$stage = Join-Path $InstallRoot ('.install-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $stage
try {
    & gh release download $tag --repo $repository --pattern $assetName --dir $stage
    if ($LASTEXITCODE -ne 0) { throw 'Release download failed.' }
    $zip = Join-Path $stage $assetName
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine $zipSha256) {
        throw "Checksum mismatch: $assetName is not the file this installer was signed for."
    }
    $payload = Join-Path $stage 'payload'
    Expand-Archive -LiteralPath $zip -DestinationPath $payload
    # The zip hash already covers every file; these checks catch a release built or signed wrongly.
    foreach ($name in @('Spanreed.exe', 'Spanreed.dll', 'Spanreed.Core.dll')) {
        Assert-SignedByPublisher -Path (Join-Path $payload $name) -Name $name
    }
    $reported = (Get-Item -LiteralPath (Join-Path $payload 'Spanreed.dll')).VersionInfo.ProductVersion
    if ($null -eq $reported -or $reported.Split('+')[0] -cne $releaseVersion) {
        throw "Spanreed.dll reports version '$reported', expected $releaseVersion."
    }
    if (-not (Test-Path -LiteralPath (Join-Path $payload 'addon\Spanreed\Spanreed.toc'))) { throw 'The bundled addon is missing.' }
    $rootPrefix = $InstallRoot + '\'
    if (-not $payload.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase) -or
        -not $destination.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Installation paths escaped InstallRoot.'
    }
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
    Remove-Item -LiteralPath $stage -Recurse -Force
    [pscustomobject]@{ Version = $releaseVersion; InstallDirectory = $destination; Shortcut = $shortcutPath }
}
catch {
    Write-Warning "Installation did not complete. Download and validation evidence remains in $stage. Earlier versions were kept."
    throw
}
