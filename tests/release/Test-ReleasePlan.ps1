# Exercise the workflow's selector on local commits and tags. No remotes or release services are used.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$selector = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Get-ReleasePlan.ps1')).Path
$repo = [IO.Directory]::CreateTempSubdirectory('spanreed-release-')
$tempRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())
if ($repo.Parent.FullName -ne $tempRoot) { throw "Unexpected temporary repository path: $repo" }

function Assert-Plan([string]$Case, [string]$Before, [string]$AppVersion, [string]$AddonVersion) {
    $eventName = if ($Before) { 'push' } else { 'workflow_dispatch' }
    $plan = & $selector -EventName $eventName -Before $Before
    if ($plan.App.Publish -ne [bool]$AppVersion -or ($AppVersion -and $plan.App.Version -cne $AppVersion) -or
        $plan.Addon.Publish -ne [bool]$AddonVersion -or ($AddonVersion -and $plan.Addon.Version -cne $AddonVersion)) {
        throw "${Case}: expected selected versions app='$AppVersion', addon='$AddonVersion'; got $($plan | ConvertTo-Json -Depth 2 -Compress)."
    }
    Write-Output "PASS $Case"
}

function Assert-VersionRejected([string]$Before, [string]$Path, [string]$Version) {
    $eventName = if ($Before) { 'push' } else { 'workflow_dispatch' }
    $reason = $null
    try { $null = & $selector -EventName $eventName -Before $Before }
    catch { $reason = $_.Exception.Message }
    if (-not $reason -or -not $reason.Contains("$Path holds '$Version'")) {
        throw "Expected $eventName to reject '$Version' in $Path. Got '$reason'."
    }
    Write-Output "PASS $eventName rejects '$Version' in $Path"
}

Push-Location -LiteralPath $repo.FullName
try {
    git init -q
    git config user.name 'Release test'
    git config user.email 'release@example.invalid'
    git config commit.gpgsign false
    git config tag.gpgsign false
    $app = 'Version.props'
    $addon = 'addon/Spanreed/Spanreed.toc'
    Set-Content $app '<Project><PropertyGroup><Version>0.1.0</Version></PropertyGroup></Project>'
    git add .
    git commit -qm 'Initial app'
    $start = git rev-parse HEAD
    $null = New-Item -ItemType Directory 'addon/Spanreed'
    Set-Content $addon '## Version: 0.1.0'
    git add .
    git commit -qm 'Add a product'
    $bothPresent = git rev-parse HEAD
    Assert-Plan -Case 'new version source' -Before $start -AddonVersion '0.1.0'
    Assert-Plan -Case 'new main branch' -Before ('0' * 40) -AppVersion '0.1.0' -AddonVersion '0.1.0'

    Set-Content $app '<Project><PropertyGroup><Version>0.2.0</Version></PropertyGroup></Project>'
    git commit -qam 'Bump app'
    $appBump = git rev-parse HEAD
    Add-Content $addon '## Notes: Metadata update'
    git commit -qam 'Update addon metadata'
    $metadata = git rev-parse HEAD
    Assert-Plan -Case 'app bump in an earlier commit of the push' -Before $bothPresent -AppVersion '0.2.0'
    Assert-Plan -Case 'TOC edits without a version bump' -Before $appBump
    Set-Content $addon '## Version: 0.3.0'
    git commit -qam 'Bump addon'
    Assert-Plan -Case 'addon push leaves an unrelated untagged app pending' -Before $metadata -AddonVersion '0.3.0'
    Assert-Plan -Case 'both versions changed across the push' -Before $bothPresent -AppVersion '0.2.0' -AddonVersion '0.3.0'
    Assert-Plan -Case 'manual dispatch retries untagged versions' -AppVersion '0.2.0' -AddonVersion '0.3.0'
    git tag app-v0.2.0
    Assert-Plan -Case 'split tag skips only its product' -Before $bothPresent -AddonVersion '0.3.0'
    git tag v0.3.0
    Assert-Plan -Case 'legacy tag also prevents publication'

    Set-Content $app '<Project><PropertyGroup><Version>0.4.0</Version></PropertyGroup></Project>'
    Set-Content $addon '## Version: 0.4.0'
    git commit -qam 'Both products reach the same release version'
    git tag app-v0.4.0
    Assert-Plan -Case 'app tag leaves the same addon version eligible' -AddonVersion '0.4.0'
    git tag addon-v0.4.0
    Assert-Plan -Case 'an addon tag prevents a duplicate addon release'

    $beforePrerelease = git rev-parse HEAD
    Set-Content $app '<Project><PropertyGroup><Version>0.5.0-01alpha.rc.0</Version></PropertyGroup></Project>'
    Set-Content $addon '## Version: 0.5.0-alpha-01.10'
    git commit -qam 'Canonical prerelease identifiers'
    Assert-Plan -Case 'numeric and alphanumeric prerelease identifiers' -Before $beforePrerelease -AppVersion '0.5.0-01alpha.rc.0' -AddonVersion '0.5.0-alpha-01.10'
    $validPrerelease = git rev-parse HEAD

    Set-Content $addon '## Version: 0.5.0-rc.01.2'
    git commit -qam 'Invalid addon numeric prerelease'
    Assert-VersionRejected -Before $validPrerelease -Path $addon -Version '0.5.0-rc.01.2'

    Set-Content $addon '## Version: 0.5.0-alpha-01.10'
    Set-Content $app '<Project><PropertyGroup><Version>0.5.0-00</Version></PropertyGroup></Project>'
    git commit -qam 'Invalid app numeric prerelease'
    Assert-VersionRejected -Path $app -Version '0.5.0-00'
}
finally {
    Pop-Location
    Remove-Item -LiteralPath $repo.FullName -Recurse -Force
}
