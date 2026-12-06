# Run in a clean Windows Sandbox or VM with no WoW installation.
# powershell.exe -STA -File Test-ItemSearch.ps1 -AppPath C:\apps\Spanreed\Spanreed.exe
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $AppPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms

function Wait-ForValue {
    param([string] $Description, [scriptblock] $Read)
    $limit = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if ($process -and $process.HasExited) { throw "Spanreed exited with code $($process.ExitCode) while waiting for $Description." }
        try {
            $value = & $Read
            if ($value) { return $value }
        }
        catch [Windows.Automation.ElementNotAvailableException] {
            Write-Verbose "A control was replaced while waiting for $Description. Retrying."
        }
        Start-Sleep -Milliseconds 50
    } while ([DateTime]::UtcNow -lt $limit)
    throw "Timed out waiting for $Description"
}

function Find-Element {
    param([Windows.Automation.AutomationProperty] $Property, [string] $Value)
    $condition = [Windows.Automation.PropertyCondition]::new($Property, $Value)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Write-DemoSave {
    param([long] $BagTime, [string] $Catalog, [int] $ExtraItemCount = 0)
    $extraItems = for ($i = 0; $i -lt $ExtraItemCount; $i++) {
        '[{0}] = {{ name = "Demo item {0}", full = true }},' -f (10000 + $i)
    }
    $data = @"
SpanreedDB = {
    ["id"] = "search-ui",
    ["items"] = { [40] = { ["name"] = "Amber", ["full"] = true }, [42] = { ["name"] = "Jade", ["full"] = true }, $($extraItems -join ' ') },
    ["inventory"] = { ["Rin"] = { ["bags"] = { ["t"] = $BagTime, ["items"] = { [40] = 1, [42] = 2 } } } },
    ["catalog"] = { ["v"] = 1, ["gens"] = { $Catalog } },
}
"@
    [IO.File]::WriteAllText($savedVariables, $data)
}

function Test-SearchNavigation {
    param([string] $Text, [string] $Key)
    $search.SetFocus()
    $shell.SendKeys('^a')
    [Windows.Forms.Clipboard]::SetText($Text)
    # Paste and navigate in one keyboard sequence, before the 180 ms debounce fires.
    $shell.SendKeys("^v{$Key}")
    $null = Wait-ForValue "focus on the $Text result after $Key" {
        $focused = [Windows.Automation.AutomationElement]::FocusedElement
        $focused.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem -and
        $focused.Current.Name -like "$Text,*" -and
        $focused.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
    }
}

$app = Get-Item -LiteralPath $AppPath
$fixture = Join-Path ([IO.Path]::GetTempPath()) ("spanreed-search-" + [Guid]::NewGuid().ToString('N'))
$demoGame = Join-Path $fixture 'World of Warcraft'
$savedDirectory = Join-Path $demoGame '_forever_\WTF\Account\DEMO\SavedVariables'
$savedVariables = Join-Path $savedDirectory 'Spanreed.lua'
$demoHome = Join-Path $fixture 'state'
$null = New-Item -ItemType Directory -Path $savedDirectory, $demoHome
$previousDataRoot = $env:SPANREED_HOME
$process = $null
$itemsLock = $null
$storageLock = $null
try {
    $env:SPANREED_HOME = $demoHome
    $settings = @{ ExtraRoots = @($demoGame); AutoUpdate = $false } | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path $demoHome 'settings.json'), $settings)
    [DateTimeOffset] $firstScan = [DateTime]::Today.AddHours(12)
    Write-DemoSave $firstScan.ToUnixTimeSeconds() ''
    # An unavailable database must leave the app usable. Once removed, rebuilding from the journal
    # must also be retryable if the temporary file cannot be written.
    $itemsPath = Join-Path $demoHome 'items.json'
    [IO.File]::WriteAllText($itemsPath, '{}')
    $itemsLock = [IO.File]::Open($itemsPath, 'Open', 'Read', 'None')
    $journal = New-Item -ItemType Directory -Path (Join-Path $demoHome 'journal')
    $loot = @{
        source = 'old-ui'
        flavor = '_forever_'
        event  = @{ seq = 1; t = $firstScan.ToUnixTimeSeconds(); k = 'loot'; c = 'Rin'; item = 42; name = 'Jade' }
    } | ConvertTo-Json -Depth 3 -Compress
    [IO.File]::WriteAllText((Join-Path $journal.FullName "events-$($firstScan.ToString('yyyy-MM-dd')).jsonl"), $loot)
    $storageLock = [IO.File]::Open((Join-Path $demoHome 'items.json.tmp'), 'Create', 'ReadWrite', 'None')
    $process = Start-Process -FilePath $app.FullName -ArgumentList '--no-handoff' -PassThru
    $window = Wait-ForValue 'the app window' {
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
        }
    }
    $id = [Windows.Automation.AutomationElement]::AutomationIdProperty
    $name = [Windows.Automation.AutomationElement]::NameProperty
    $shell = New-Object -ComObject WScript.Shell
    $tab = Wait-ForValue 'Items tab' { Find-Element $id 'ItemsTab' }
    $null = Wait-ForValue 'the initial database load to fail' { Find-Element $name "Couldn't watch the game folder" }
    $tab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $null = $shell.AppActivate($process.Id)
    $search = Wait-ForValue 'Items search' { Find-Element $id 'ItemSearchBox' }
    $inputValue = $search.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $inputValue.SetValue('Amber')
    $null = Wait-ForValue 'the item storage warning' { Find-Element $name "Couldn't search items" }
    (Find-Element $id 'CloseButton').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $null = Wait-ForValue 'the warning to close' { -not (Find-Element $name "Couldn't search items") }
    $itemsLock.Dispose()
    $itemsLock = $null
    Remove-Item -LiteralPath $itemsPath
    $inputValue.SetValue('Jade')
    $null = Wait-ForValue 'the debounced search to report the storage failure' { Find-Element $name "Couldn't search items" }
    $retry = Wait-ForValue 'the storage retry button' { Find-Element $name 'Retry' }
    $storageLock.Dispose()
    $retry.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $null = Wait-ForValue 'the same search to recover Jade from the journal' {
        ($inputValue.Current.Value -eq 'Jade') -and (Find-Element $name 'Jade, #42, 0 held')
    }
    Write-Output 'Passed locked database read, blocked journal replay, and search recovery with Retry.'
    $inputValue.SetValue('')
    Write-DemoSave $firstScan.ToUnixTimeSeconds() ''
    $null = Wait-ForValue 'both demo items' { Find-Element $name '2 items, recent first' }
    Test-SearchNavigation 'Jade' 'ENTER'
    Test-SearchNavigation 'Amber' 'DOWN'

    # Learn a seller without changing any item. The selected item must gain a source without reselecting it.
    $catalog = '{ ["npc"] = { [12] = { ["name"] = "Demo Seller" } }, ["vendor"] = { [12] = { ["items"] = { [40] = { ["price"] = 7 } } } } }'
    Write-DemoSave $firstScan.ToUnixTimeSeconds() $catalog
    $null = Wait-ForValue 'the newly learned seller in the visible details' { Find-Element $name 'Demo Seller' }

    # An unchanged bag scan still changes the location's displayed scan time.
    $nextScan = $firstScan.AddMinutes(1)
    Write-DemoSave $nextScan.ToUnixTimeSeconds() $catalog
    $scanLabel = "Bags $([char]0xB7) scanned " + $nextScan.ToString('HH:mm')
    $null = Wait-ForValue 'the newer bag scan time in the visible details' { Find-Element $name $scanLabel }
    # Check the full count and the filter at the minimum supported window size.
    $window.GetCurrentPattern([Windows.Automation.TransformPattern]::Pattern).Resize(940, 600)
    $search.SetFocus()
    $shell.SendKeys('^a{BACKSPACE}')
    Write-DemoSave $nextScan.ToUnixTimeSeconds() $catalog -ExtraItemCount 998
    $count = Wait-ForValue 'the capped results count' { Find-Element $name '200 of 1,000, recent first' }
    $filter = Find-Element $id 'HeldOnlyBox'
    $countBounds = $count.Current.BoundingRectangle
    $filterBounds = $filter.Current.BoundingRectangle
    if ($countBounds.IsEmpty -or $filterBounds.IsEmpty -or $countBounds.IntersectsWith($filterBounds)) {
        throw "Result count ($countBounds) and held-only filter ($filterBounds) must be visible and separate."
    }
    Write-Output 'Passed immediate Enter and Down, catalog-only refresh, unchanged inventory refresh, and minimum-width result count.'
}
finally {
    if ($itemsLock) { $itemsLock.Dispose() }
    if ($storageLock) { $storageLock.Dispose() }
    if ($process -and -not $process.HasExited) {
        $null = $process.CloseMainWindow()
        if (-not $process.WaitForExit(5000)) {
            $process.Kill()
            $process.WaitForExit()
        }
    }
    $env:SPANREED_HOME = $previousDataRoot
    $resolvedFixture = (Resolve-Path -LiteralPath $fixture).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolvedFixture) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolvedFixture) -match '^spanreed-search-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolvedFixture -Recurse -Force
    }
}
