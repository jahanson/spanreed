# Run from the checked-out repository root. A push selects products by version value across
# the whole push. A manual dispatch explicitly retries all current versions without a tag.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('push', 'workflow_dispatch')]
    [string]$EventName,
    [string]$Before
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$appPath = 'Version.props'
$addonPath = 'addon/Spanreed/Spanreed.toc'
$changedPaths = @($appPath, $addonPath)
$previousPaths = @()
if ($EventName -eq 'push') {
    if ($Before -cnotmatch '^[0-9a-f]{40}$') { throw 'A push requires its before commit SHA.' }
    if ($Before -ne ('0' * 40)) {
        $changedPaths = @(git diff --no-renames --name-only $Before HEAD -- $appPath $addonPath)
        $previousPaths = @(git ls-tree -r --name-only $Before -- $appPath $addonPath)
    }
}

function Get-ProductPlan([string]$Path, [string]$Prefix, [scriptblock]$ReadVersion) {
    if ($Path -cnotin $changedPaths) { return [pscustomobject]@{ Version = ''; Publish = $false } }
    [string]$version = & $ReadVersion (Get-Content -Raw -LiteralPath $Path)
    if ($Path -cin $previousPaths) {
        $previous = (git show "${Before}:$Path") -join "`n"
        if ($version -ceq (& $ReadVersion $previous)) { return [pscustomobject]@{ Version = $version; Publish = $false } }
    }
    # A purely numeric prerelease identifier can start with zero only if it is exactly "0".
    $identifier = '(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)'
    if ($version -cnotmatch "^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-$identifier(?:\.$identifier)*)?$") {
        throw "$Path holds '$version', which is not major.minor.patch[-prerelease]."
    }
    # Released versions before the split use the same tag for both products.
    $tags = @(git tag --list "$Prefix$version" "v$version")
    [pscustomobject]@{ Version = $version; Publish = $tags.Count -eq 0 }
}

$app = Get-ProductPlan -Path $appPath -Prefix 'app-v' -ReadVersion { param($text) ([xml]$text).Project.PropertyGroup.Version }
$addon = Get-ProductPlan -Path $addonPath -Prefix 'addon-v' -ReadVersion { param($text) [regex]::Match($text, '(?m)^## Version:[ \t]*(\S+)').Groups[1].Value }
[pscustomobject]@{ App = $app; Addon = $addon }
