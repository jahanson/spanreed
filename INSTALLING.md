# Per-user installation

You need 64-bit Windows and PowerShell 7.4 or newer. The app includes .NET and the Windows App SDK.

```powershell
winget install -e Microsoft.PowerShell   # if pwsh is missing
```

Check the tag on the [latest release](https://github.com/jahanson/spanreed/releases/latest) before running the command below.

- While Latest is `v0.1.2`, the command installs the legacy client. Its installer also needs GitHub CLI
  (`winget install -e GitHub.cli`) and a signed-in session (`gh auth login`). This client requires manual upgrades.
- Once Latest is an `app-v` release, the same command installs the self-updating client without GitHub CLI
  or sign-in. If you have 0.1.x, run it once to upgrade, using the same `-InstallRoot` if you customized it.

Run this from a PowerShell or Windows PowerShell prompt. Then open a new terminal and run `spanreed` or use
the Start Menu shortcut.

```powershell
Invoke-WebRequest https://github.com/jahanson/spanreed/releases/latest/download/Install-Spanreed.ps1 -OutFile "$env:TEMP\Install-Spanreed.ps1"; pwsh -NoProfile -File "$env:TEMP\Install-Spanreed.ps1"
```

The client from an `app-v` release checks for updates at startup and every six hours. It checks the app's and the addon's
releases, updates the addon in every game folder that has it, and installs a newer app beside the current one
(only when the release's signed installer names the zip's SHA-256). The new version starts the next time you open Spanreed, or
right away from the notice's "Restart now". The Start Menu shortcut keeps naming the folder the installer
created; that version hands off to the newest one. Turn off automatic checks under Updates in the app.
Before copying a cached addon into a game folder, Spanreed checks each file's SHA-256. If the cached
files have changed, it downloads and verifies the release again. If an addon update fails, the notice
identifies the problem. Other game folders and the desktop app can still update. After fixing the
affected folder, use **Check for updates** to retry.

To look before installing:

```powershell
Get-AuthenticodeSignature -LiteralPath "$env:TEMP\Install-Spanreed.ps1"
pwsh -NoProfile -File "$env:TEMP\Install-Spanreed.ps1" -WhatIf
```

From 0.1.2 on, the installer also works when started directly from Windows PowerShell 5.1
(`& "$env:TEMP\Install-Spanreed.ps1"`): it hands itself to `pwsh` with the same arguments, or says how to install
PowerShell 7 when `pwsh` is missing. The 0.1.1 installer needs the `pwsh -File` form.

`releases/latest` is always an app release (addon releases are never marked Latest). Each app release
publishes its own installer, and that installer installs exactly that release. To install an older version,
download the installer from that version's release
(`https://github.com/jahanson/spanreed/releases/download/app-v0.2.0/Install-Spanreed.ps1`). Releases before the installer existed
(0.1.0) are installed by unzipping the app zip by hand.

```powershell
pwsh -NoProfile -File "$env:TEMP\Install-Spanreed.ps1" -InstallRoot 'V:\Apps\Spanreed' -NoShortcut -NoPath
```

Defaults: the app goes to `%LOCALAPPDATA%\Programs\Spanreed\v<version>`, the `spanreed` command to
`%LOCALAPPDATA%\Programs\Spanreed\bin\spanreed.cmd`, and `Spanreed.lnk` to the current user's Start Menu
Programs folder. `-InstallRoot` and `-ShortcutDirectory` override these (absolute paths only); `-NoShortcut`
skips the shortcut and `-NoPath` leaves the user PATH alone. `-WhatIf` reads release metadata only: it
downloads nothing and changes nothing. Spanreed keeps its own data in `%LOCALAPPDATA%\Spanreed`, which the
installer never touches.

## What the installer checks

1. Its own Authenticode signature: Valid, timestamped, publisher `Joseph Hanson`. Run from the repository
   source (unsigned, with placeholders), it refuses to start.
2. The app zip's SHA-256 against the value signed into the installer. That one signature therefore covers
   every file in the zip, including the unsigned JSON and resource files.
3. Valid, timestamped `Joseph Hanson` signatures on `Spanreed.exe`, `Spanreed.dll` and `Spanreed.Core.dll`,
   and the release version in `Spanreed.dll`. It never runs the app to check.

The installer and desktop updater save a list of the verified package files and their SHA-256 hashes in
`.spanreed-package.sha256` inside the version folder. Before handing off or restarting, Spanreed checks the
candidate against that list. **Check for updates** can restore missing files, including in the current
version. If a file conflicts with the release, the notice identifies it and leaves it in place for recovery.

There is no flag to skip a check. Any failure stops before anything is moved and keeps the downloads in the
`.install-*` staging folder under the install root for diagnosis.

## What it changes

Each version gets its own folder; an existing version folder is never overwritten (to reinstall, choose
another `-InstallRoot`). Earlier versions stay. A newer installer points `Spanreed.lnk` and the `spanreed`
command at the new version.

The `spanreed` command is a small launcher, `<InstallRoot>\bin\spanreed.cmd`, that starts the installed version
and returns at once. The installer adds `<InstallRoot>\bin` to the user PATH the first time (never the app
folder, so the app's DLLs stay out of other programs' DLL search path). It edits the raw registry value, so the
PATH keeps its type and any `%VARIABLE%` entries, and it tells Explorer about the change; a terminal window that
was already open still needs to be reopened.

Installation does not start Spanreed, elevate, add startup tasks, or touch a game folder: installing the addon
into WoW is the app's "Install addon" button. To uninstall, close Spanreed, delete its version folders, the
`bin` folder and the shortcut, and remove `<InstallRoot>\bin` from the user PATH (Settings, System, About,
Advanced system settings, Environment Variables). Delete `%LOCALAPPDATA%\Spanreed` too if you don't want the
journal.
