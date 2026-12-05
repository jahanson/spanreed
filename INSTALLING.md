# Per-user installation

Use 64-bit PowerShell 7.4 or newer on Windows and GitHub CLI signed in with access to this private
repository. Nothing else is needed: the app is self-contained (.NET and the Windows App SDK ship inside it).

```powershell
gh auth status
gh release download --repo jahanson/spanreed --pattern Install-Spanreed.ps1 --dir $env:TEMP --clobber
Get-AuthenticodeSignature -LiteralPath (Join-Path $env:TEMP 'Install-Spanreed.ps1')
& (Join-Path $env:TEMP 'Install-Spanreed.ps1') -WhatIf
& (Join-Path $env:TEMP 'Install-Spanreed.ps1')
```

`gh release download` without a tag takes the latest release. Each release publishes its own installer,
and that installer installs exactly that release. To install an older version, download the installer
from that version's release (`gh release download v0.2.0 ...`). Releases before the installer existed
(0.1.0) are installed by unzipping the app zip by hand.

```powershell
& (Join-Path $env:TEMP 'Install-Spanreed.ps1') -InstallRoot 'V:\Apps\Spanreed' -NoShortcut
```

Defaults: the app goes to `%LOCALAPPDATA%\Programs\Spanreed\v<version>`, and `Spanreed.lnk` goes to the
current user's Start Menu Programs folder. `-InstallRoot` and `-ShortcutDirectory` override these (absolute
paths only); `-NoShortcut` skips the shortcut. `-WhatIf` reads release metadata only: it downloads nothing
and changes nothing. Spanreed keeps its own data in `%LOCALAPPDATA%\Spanreed`, which the installer never
touches.

## What the installer checks

1. Its own Authenticode signature: Valid, timestamped, publisher `Joseph Hanson`. Run from the repository
   source (unsigned, with placeholders), it refuses to start.
2. The app zip's SHA-256 against the value signed into the installer. That one signature therefore covers
   every file in the zip, including the unsigned JSON, resource and addon files.
3. Valid, timestamped `Joseph Hanson` signatures on `Spanreed.exe`, `Spanreed.dll` and `Spanreed.Core.dll`,
   and the release version in `Spanreed.dll`. It never runs the app to check.

There is no flag to skip a check. Any failure stops before anything is moved and keeps the downloads in the
`.install-*` staging folder under the install root for diagnosis.

## What it changes

Each version gets its own folder; an existing version folder is never overwritten (to reinstall, choose
another `-InstallRoot`). Earlier versions stay. A newer installer points `Spanreed.lnk` at the new version.
Installation does not start Spanreed, elevate, change PATH, add startup tasks, or touch a game folder:
installing the addon into WoW is the app's "Install addon" button. To uninstall, close Spanreed and delete
its version folders and the shortcut; delete `%LOCALAPPDATA%\Spanreed` too if you don't want the journal.
