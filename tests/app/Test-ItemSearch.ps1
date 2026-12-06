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
    param([long] $BagTime, [string] $Catalog)
    $data = @"
SpanreedDB = {
    ["id"] = "search-ui",
    ["items"] = { [40] = { ["name"] = "Amber", ["full"] = true }, [42] = { ["name"] = "Jade", ["full"] = true } },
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
try {
    $env:SPANREED_HOME = $demoHome
    $settings = @{ ExtraRoots = @($demoGame); AutoUpdate = $false } | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path $demoHome 'settings.json'), $settings)
    [DateTimeOffset] $firstScan = [DateTime]::Today.AddHours(12)
    Write-DemoSave $firstScan.ToUnixTimeSeconds() ''
    # Hold items.json open with no sharing, so loading the item database fails until it is released.
    $itemsPath = Join-Path $demoHome 'items.json'
    [IO.File]::WriteAllText($itemsPath, '{}')
    $itemsLock = [IO.File]::Open($itemsPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
    $process = Start-Process -FilePath $app.FullName -ArgumentList '--no-handoff' -PassThru
    $window = Wait-ForValue 'the app window' {
        $process.Refresh()
        if ($process.HasExited) { throw "Spanreed exited with code $($process.ExitCode)" }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
        }
    }
    $id = [Windows.Automation.AutomationElement]::AutomationIdProperty
    $name = [Windows.Automation.AutomationElement]::NameProperty
    $shell = New-Object -ComObject WScript.Shell
    $tab = Wait-ForValue 'Items tab' { Find-Element $id 'ItemsTab' }
    $tab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $null = $shell.AppActivate($process.Id)
    $search = Wait-ForValue 'Items search' { Find-Element $id 'ItemSearchBox' }

    # A debounced search that can't load the item database reports it and keeps the app running.
    $search.SetFocus()
    $shell.SendKeys('Jade')
    $null = Wait-ForValue 'the item database notice' { Find-Element $name "Couldn't open the item database" }
    Start-Sleep -Milliseconds 500
    $process.Refresh()
    if ($process.HasExited) { throw "Spanreed exited with code $($process.ExitCode) after a failed item search" }
    # Once the file is free, the next game save loads the database and the search runs again.
    $itemsLock.Dispose()
    $itemsLock = $null
    $search.SetFocus()
    $shell.SendKeys('{ESC}')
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
    Write-Output 'Passed a locked item database, immediate Enter and Down, catalog-only refresh, and unchanged inventory refresh.'
}
finally {
    if ($itemsLock) { $itemsLock.Dispose() }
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
