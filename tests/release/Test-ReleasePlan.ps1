# Exercise the workflow's selector on local commits and tags. No remotes or release services are used.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$selector = (Resolve-Path (Join-Path $PSScriptRoot '../../scripts/Get-ReleasePlan.ps1')).Path
$repo = [IO.Directory]::CreateTempSubdirectory('spanreed-release-')
$tempRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())
if ($repo.Parent.FullName -ne $tempRoot) { throw "Unexpected temporary repository path: $repo" }

function Assert-Plan([string]$Case, [string]$Before, [switch]$App, [switch]$Addon) {
    $eventName = if ($Before) { 'push' } else { 'workflow_dispatch' }
    $plan = & $selector -EventName $eventName -Before $Before
    if ($plan.App.Publish -ne $App -or $plan.Addon.Publish -ne $Addon) {
        throw "${Case}: expected app=$App, addon=$Addon; got app=$($plan.App.Publish), addon=$($plan.Addon.Publish)."
    }
    Write-Output "PASS $Case"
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
    Assert-Plan -Case 'new version source' -Before $start -Addon
    Assert-Plan -Case 'new main branch' -Before ('0' * 40) -App -Addon

    Set-Content $app '<Project><PropertyGroup><Version>0.2.0</Version></PropertyGroup></Project>'
    git commit -qam 'Bump app'
    $appBump = git rev-parse HEAD
    Add-Content $addon '## Notes: Metadata update'
    git commit -qam 'Update addon metadata'
    $metadata = git rev-parse HEAD
    Assert-Plan -Case 'app bump in an earlier commit of the push' -Before $bothPresent -App
    Assert-Plan -Case 'TOC edits without a version bump' -Before $appBump
    Set-Content $addon '## Version: 0.3.0'
    git commit -qam 'Bump addon'
    Assert-Plan -Case 'addon push leaves an unrelated untagged app pending' -Before $metadata -Addon
    Assert-Plan -Case 'both versions changed across the push' -Before $bothPresent -App -Addon
    Assert-Plan -Case 'manual dispatch retries untagged versions' -App -Addon
    git tag app-v0.2.0
    Assert-Plan -Case 'split tag skips only its product' -Before $bothPresent -Addon
    git tag v0.3.0
    Assert-Plan -Case 'legacy tag also prevents publication'
}
finally {
    Pop-Location
    Remove-Item -LiteralPath $repo.FullName -Recurse -Force
}
