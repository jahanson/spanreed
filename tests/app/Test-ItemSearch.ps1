# Run in a clean Windows Sandbox or VM with no WoW installation.
# powershell.exe -STA -File Test-ItemSearch.ps1 -AppPath C:\apps\Spanreed\Spanreed.exe
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $AppPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
# UI Automation reports physical screen coordinates, including on scaled monitors.
if (-not ('ItemTestDpi' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ItemTestDpi {
    [DllImport("user32.dll")]
    public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
'@
}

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
    param([Windows.Automation.AutomationProperty] $Property, [string] $Value, $Within = $window)
    $condition = [Windows.Automation.PropertyCondition]::new($Property, $Value)
    $Within.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Get-DemoWindow {
    param([Diagnostics.Process] $Process)
    Wait-ForValue "the $($Process.ProcessName) window" {
        $Process.Refresh()
        if ($Process.MainWindowHandle -ne [IntPtr]::Zero) {
            [Windows.Automation.AutomationElement]::FromHandle($Process.MainWindowHandle)
        }
    }
}

function Close-DemoWindow {
    param([Diagnostics.Process] $Process)
    if ($Process -and -not $Process.HasExited) {
        $null = $Process.CloseMainWindow()
        if (-not $Process.WaitForExit(5000)) {
            $Process.Kill()
            $Process.WaitForExit()
        }
    }
}

function Test-ManualSyncRecovery {
    param([string] $DataRoot)
    $previousRoot = $env:SPANREED_HOME
    $env:SPANREED_HOME = $DataRoot
    $database = Join-Path $DataRoot 'items.json'
    $lock = $null
    $replayLock = $null
    $process = $null
    try {
        $lock = [IO.File]::Open($database, 'Open', 'Read', 'None')
        $replayLock = [IO.File]::Open("$database.tmp", 'Create', 'ReadWrite', 'None')
        $process = Start-Process -FilePath $app.FullName -ArgumentList '--no-handoff' -PassThru
        $window = Get-DemoWindow $process
        $null = Wait-ForValue 'the initial database load to fail' { Find-Element $name "Couldn't watch the game folder" }
        $button = Find-Element -Property $id -Value 'SyncButton' -Within $window
        $invoke = $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
        $invoke.Invoke()
        $null = Wait-ForValue 'the manual sync warning and an enabled Sync now button' {
            (Find-Element $name "Couldn't sync") -and $button.Current.IsEnabled -and
            (Find-Element $id 'Message').Current.Name -like '*Sync now*'
        }

        # Remove the placeholder to start journal replay. Its write stays blocked until the next retry.
        $lock.Dispose()
        Remove-Item -LiteralPath $database
        $invoke.Invoke()
        $null = Wait-ForValue 'the manual sync warning for the blocked journal replay' {
            (Find-Element $name "Couldn't sync") -and $button.Current.IsEnabled -and
            (Find-Element $id 'Message').Current.Name -like '*items.json.tmp*'
        }
        # Only release the write lock. Neither the watcher nor an Items query has triggered a load.
        $replayLock.Dispose()
        $invoke.Invoke()
        $null = Wait-ForValue 'the successful manual retry to dismiss its warning' {
            $button.Current.IsEnabled -and -not (Find-Element $name "Couldn't sync") -and [IO.File]::Exists($database)
        }
        $saved = [IO.File]::ReadAllText($database) | ConvertFrom-Json
        if ($saved.items.'42'.looted -ne 7 -or $saved.holders.'_forever_|Rin'.places.bags.items.'40' -ne 1) {
            throw 'Manual retry must recover seven Jade from the journal and one held Amber from the unchanged inventory.'
        }
        (Find-Element $id 'ItemsTab').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $null = Wait-ForValue 'both recovered items to appear with their inventory counts' {
            (Find-Element $name 'Amber, #40, 1 held') -and (Find-Element $name 'Jade, #42, 2 held')
        }
        Write-Output 'Passed locked manual sync and Sync now recovery from the journal and unchanged game save.'
    }
    finally {
        if ($lock) { $lock.Dispose() }
        if ($replayLock) { $replayLock.Dispose() }
        Close-DemoWindow $process
        $env:SPANREED_HOME = $previousRoot
    }
}

function Write-DemoSave {
    param([long] $BagTime, [string] $Catalog, [int] $ExtraItemCount = 0)
    $extraItems = for ($i = 0; $i -lt $ExtraItemCount; $i++) {
        '[{0}] = {{ name = "Demo item {0}", full = true }},' -f (10000 + $i)
    }
    $data = @"
SpanreedDB = {
    ["id"] = "search-ui",
    ["items"] = { [40] = { ["name"] = "Amber", ["quality"] = 3, ["full"] = true }, [42] = { ["name"] = "Jade", ["quality"] = 4, ["full"] = true }, $($extraItems -join ' ') },
    ["inventory"] = { ["Rin"] = { ["bags"] = { ["t"] = $BagTime, ["items"] = { [40] = 1, [42] = 2 } } } },
    ["catalog"] = { ["v"] = 1, ["gens"] = { $Catalog } },
}
"@
    [IO.File]::WriteAllText($savedVariables, $data)
}

function Test-SearchNavigation {
    param([string] $Text, [string] $Key)
    $null = $shell.AppActivate($process.Id)
    $search.SetFocus()
    $null = Wait-ForValue 'keyboard focus in Items search' { $search.Current.HasKeyboardFocus }
    [Windows.Forms.Clipboard]::SetText($Text)
    # Paste and navigate in one keyboard sequence, before the 180 ms debounce fires.
    $shell.SendKeys("^a^v{$Key}")
    $null = Wait-ForValue "focus on the $Text result after $Key" {
        $focused = [Windows.Automation.AutomationElement]::FocusedElement
        $focused.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem -and
        $focused.Current.Name -like "$Text,*" -and
        $focused.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected
    }
}

function Get-RelativeLuminance {
    param([Drawing.Color] $Color)
    $red, $green, $blue = foreach ($byte in $Color.R, $Color.G, $Color.B) {
        $s = $byte / 255.0
        if ($s -le 0.04045) { $s / 12.92 }
        else { [Math]::Pow(($s + 0.055) / 1.055, 2.4) }
    }
    0.2126 * $red + 0.7152 * $green + 0.0722 * $blue
}

function Test-ItemContrast {
    param([string] $ItemName)
    $label = Find-Element -Property $name -Value $ItemName -Within (Find-Element $id 'ItemList')
    $text = $label.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern).DocumentRange
    $foreground = [Drawing.ColorTranslator]::FromWin32($text.GetAttributeValue([Windows.Automation.TextPattern]::ForegroundColorAttribute))

    # TextPattern does not expose the composited row background. Sample the empty right end of the
    # short fixture name's TextBlock once the selection animation has settled.
    Start-Sleep -Milliseconds 350
    $dpi = [ItemTestDpi]::SetThreadDpiAwarenessContext([IntPtr]::new(-4))
    $pixel = [Drawing.Bitmap]::new(1, 1)
    $graphics = [Drawing.Graphics]::FromImage($pixel)
    try {
        $bounds = $label.Current.BoundingRectangle
        $graphics.CopyFromScreen([int]($bounds.Right - 5), [int]($bounds.Top + $bounds.Height / 2), 0, 0, $pixel.Size)
        $background = $pixel.GetPixel(0, 0)
    }
    finally {
        $graphics.Dispose()
        $pixel.Dispose()
        $null = [ItemTestDpi]::SetThreadDpiAwarenessContext($dpi)
    }
    $front = Get-RelativeLuminance $foreground
    $back = Get-RelativeLuminance $background
    $ratio = ([Math]::Max($front, $back) + 0.05) / ([Math]::Min($front, $back) + 0.05)
    if ($ratio -lt 4.5) { throw "$ItemName has $($ratio.ToString('F2')):1 text contrast on its row. Expected at least 4.5:1." }
}

$app = Get-Item -LiteralPath $AppPath
$id = [Windows.Automation.AutomationElement]::AutomationIdProperty
$name = [Windows.Automation.AutomationElement]::NameProperty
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
    $journal = New-Item -ItemType Directory -Path (Join-Path $demoHome 'journal')
    $loot = @{
        source = 'old-ui'
        flavor = '_forever_'
        event  = @{ seq = 1; t = $firstScan.ToUnixTimeSeconds(); k = 'loot'; c = 'Rin'; item = 42; name = 'Jade'; count = 7 }
    } | ConvertTo-Json -Depth 3 -Compress
    [IO.File]::WriteAllText((Join-Path $journal.FullName "events-$($firstScan.ToString('yyyy-MM-dd')).jsonl"), $loot)
    # Run manual and search recovery in separate app instances so neither can warm the other's item cache.
    $manualHome = Join-Path $fixture 'manual-state'
    Copy-Item -LiteralPath $demoHome -Destination $manualHome -Recurse
    Test-ManualSyncRecovery $manualHome
    $itemsLock = [IO.File]::Open($itemsPath, 'Open', 'Read', 'None')
    $storageLock = [IO.File]::Open((Join-Path $demoHome 'items.json.tmp'), 'Create', 'ReadWrite', 'None')
    $process = Start-Process -FilePath $app.FullName -ArgumentList '--no-handoff' -PassThru
    $window = Get-DemoWindow $process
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
    Test-ItemContrast 'Amber'
    Test-ItemContrast 'Jade'
    Test-SearchNavigation 'Jade' 'ENTER'
    Test-ItemContrast 'Jade'
    Test-SearchNavigation 'Amber' 'DOWN'
    Test-ItemContrast 'Amber'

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
    Write-Output 'Passed item color contrast, immediate Enter and Down, catalog-only refresh, unchanged inventory refresh, and minimum-width result count.'
}
finally {
    if ($itemsLock) { $itemsLock.Dispose() }
    if ($storageLock) { $storageLock.Dispose() }
    Close-DemoWindow $process
    $env:SPANREED_HOME = $previousDataRoot
    $resolvedFixture = (Resolve-Path -LiteralPath $fixture).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolvedFixture) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolvedFixture) -match '^spanreed-search-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolvedFixture -Recurse -Force
    }
}
