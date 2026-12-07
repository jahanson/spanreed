# Changelog

All notable changes to the desktop app are recorded here; the addon has its own `addon/CHANGELOG.md`.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/). A release's GitHub notes are its section below, so each section
must state what was actually verified.

## [Unreleased]

## [0.3.1] - 2026-12-07

### Fixed

- Retrying a failed world catalog save now writes the pending observations to disk. Syncing and
  reinstalling the addon acknowledge only catalog generations the desktop has successfully saved.

### Verification

- A C# regression test blocks the catalog write for a new generation, reinstalls the addon, retries the
  unchanged game save and restarts the engine. It checks that the link acknowledges only saved generations,
  and that the vendor row and loot counts survive pruning and the restart. The reinstall, retry and restart
  checks failed on the code before the fix. Not yet run with the real game.

## [0.3.0] - 2026-12-06

### Added

- An Items page beside the live feed (Ctrl+F) searches every item the addon has seen by name, type or item
  ID ("2589" or "#2589"). Each item shows how many your characters and the warband bank have now and
  where, its details and sell price, the NPCs that dropped it and the vendors that sell it (from the world
  catalog), and a history of looted counts and count changes. "Only items I have" hides items nobody holds.
- The item database is kept in `items.json` beside the journal. It merges the addon's inventory snapshots
  (bags, equipped gear, bank and warband bank) and loot events. On first start it reads journal events in
  the background. Bags, gear and the bank need addon 0.3.0.

### Verification

- The C# harness covers reading the addon's inventory output, snapshot merging (a place's first scan is its
  baseline, newer scans record each change, older or repeated scans change nothing), the history limit,
  loot totals without double counting across restarts, the shared warband bank, details, search ranking,
  ID search, item sources, and filling a new database from the journal. Each check was confirmed to fail
  against a deliberately broken version of the code it tests.
- Regression tests cover retrying an item save before acknowledging loot, replaying interleaved journal
  entries, dating items consumed before logout, and retiring ambiguous holdings from the preview.
- The maintainer reported separate personal banks on Forever. A desktop sync test checks independent bank
  updates from two synthetic named account folders. Shared-bank grouping across Retail licenses still
  needs live verification.
- The Windows UI test in `tests/app/Test-ItemSearch.ps1` checks that search stays open when the database
  is locked and that Retry recovers the same query after a blocked journal replay. It also checks that
  clicking Sync now again after unlocking storage recovers loot from the journal and inventory from an
  unchanged game save. Other checks cover keyboard navigation, live vendor and scan-time updates, and
  a 1,000-item result count at minimum window width.
- The Windows UI test checks that rare and epic names retain at least 4.5:1 contrast against their
  rendered row backgrounds. On selected rows, rare measured 4.77:1 and epic measured 4.78:1.
- Checked on screen on Windows with a demo game folder and two saves of demo data: the item list and
  search, ID and no-match searches, the held-only filter, the details with history and sources after a live
  save, an item without details, quality colors, keyboard focus from the search box, and the minimum
  window size, including scrolling the details.

## [0.2.4] - 2026-12-06

### Changed

- The live feed collapses a run of more than five events of one kind for one character into a single
  summary row, which expands to every line when clicked. Gold changes show their count, net change and the
  balance before and after ("14 gold changes, net +3g 12s 4c"); loot shows item totals; quests, zones,
  deaths and UI reloads get their own summaries. Grouping is display-only: the journal and uploads still keep
  every event.
- Accepted and turned-in quests now show the quest ID beside the title in the live feed, including for
  previously recorded events that contain an ID.

### Verification

- CI passed on Ubuntu and Windows (C# tests, Lua addon test, format check, self-contained publish).
- The C# harness covers run grouping (a run of 5 stays separate, 6 collapse, a different character or
  addon source breaks a run), the gold, loot and reload summaries, run keys across the 500-event limit,
  and quest IDs.
- The grouped feed was checked on screen on Windows with a demo journal before the final change that lists
  an expanded run's events as their own rows: collapsed and expanded runs, toggling, and default and minimum
  window width. That final layout was not rechecked on screen.
- This release changes only the app; the addon stays at 0.2.2.

## [0.2.3] - 2026-12-05

### Changed

- The app uses the Ruby Reed icon. `Spanreed.exe` embeds it in ten sizes, the window uses it, and the
  custom title bar shows it beside the name at the display's pixel density. The minimize, maximize and
  close buttons now match the dark title bar.

### Verification

- CI passed on Ubuntu and Windows (C# tests, Lua addon test, format check, self-contained publish).
- In a self-contained Windows x64 publish, all ten icon frames embedded in `Spanreed.exe` matched the
  approved ICO, and the title-bar images were in the output.
- This release changes only the app; the addon stays at 0.2.2.

## [0.2.2] - 2026-12-05

### Added

- The feed shows `/spanreed sync` as "Synced" and reloads from `/reload`, the Settings panel, or
  `C_UI.Reload()` as "Reloaded the UI", with the zone and gold. Reloads recorded by earlier addons
  still appear as a logout and login.

### Verification

- CI passed on Ubuntu and Windows, CodeQL found no new alerts, and the Codex and Copilot reviews had no
  findings. A C# test renders a synced reload as "Synced" with zone and gold (Stranglethorn Vale, 8g 87s
  71c) and a plain one as "Reloaded the UI".
- The new feed text has not been seen with real game events yet.

## [0.2.1] - 2026-12-05

### Fixed

- The feed and the character count showed "Name-" for WoW Forever characters, because addon 0.2.0 and
  earlier added a hyphen for a realm that Forever doesn't have. A trailing hyphen is now dropped when
  events are read; the journal keeps what the addon wrote.

### Verification

- CI passed on Ubuntu and Windows, CodeQL found no new alerts, and the Codex and Copilot reviews had no
  findings. New C# tests read a SavedVariables event and a journal line recorded as "Veriwind-" back as
  "Veriwind" with the raw value kept; both fail against the 0.2.0 readers.
- Not yet run on Windows against a real journal. This is the first release the 0.2.0 updater can install
  by itself, so it is also the updater's first real run.

## [0.2.0] - 2026-12-05

### Added

- Catalog sync. Each session writes its own catalog generation. The desktop client merges every saved
  generation once into `%LOCALAPPDATA%\Spanreed\catalog.json`. Counts add up, level ranges widen, and
  vendor items and trainer services accumulate across visits. The client acknowledges each merged
  generation through `Spanreed_Link`. The status line shows how many sessions were merged.
- Updates, checked by the app. The app and the addon now have their own versions and their own releases
  (`app-v<version>` and `addon-v<version>`). The app checks GitHub releases at start and every six hours,
  updates the addon in every install that has it, and installs a newer app beside the current one for
  the next start. The app zip must match the SHA-256 in the release's signed `Install-Spanreed.ps1`, so the
  publisher's signature covers every file in it. A failure in one product or game folder doesn't stop the
  others.

### Changed

- `Version.props` is now the app's version only. The addon's version is its TOC's `## Version:`, with its
  own changelog in `addon/CHANGELOG.md`.
- The installer reads its `app-v` release over plain HTTPS and no longer needs GitHub CLI or a sign-in.
- The app zip no longer bundles the addon. **Install addon** downloads and verifies the newest addon release.

### Verification

- CI passed on Ubuntu (Lua addon test, installer lint, version check) and Windows (locked restore, format
  check, C# tests, self-contained publish, Windows PowerShell 5.1 hand-off). The C# tests cover the updater:
  release listing and prerelease handling, checksums and the signed-installer hash, Authenticode checks on
  Windows, side-by-side installs and hand-off, package receipts, bounded archive extraction, path safety,
  and mixed outcomes where an addon failure leaves a valid app update installable.
- CodeQL (actions and C#) found no new alerts in the update changes.
- In Windows Sandbox, with a loopback fixture serving the signed v0.1.2 release to a build of this code
  labeled 0.1.1, two addon failures (a bad checksum and an unwritable AddOns folder) were each named in the
  warning while the desktop update still installed. **Restart now** handed off to v0.1.2, whose executable
  and DLL hashes matched the published zip. Later commits added install-lock rechecks, extraction limits
  and manifest size limits, which CI covers.
- This is the first `app-v` and `addon-v` release, so the updater has not yet run against real split
  releases. 0.1.x clients have no updater: install this version once with the installer. The catalog and
  its sync have not run in the real game.

## [0.1.2] - 2026-12-05

### Added

- `spanreed` command. The installer writes a launcher, `<InstallRoot>\bin\spanreed.cmd`, that starts the version
  it installed, and adds that `bin` folder to the user PATH once (`-NoPath` skips it). The PATH edit keeps the
  value's registry type and `%VARIABLE%` entries; the app folder itself never goes on PATH.

### Fixed

- Starting the installer from Windows PowerShell 5.1 failed on its `#Requires -Version 7.4` line. It now hands
  itself to `pwsh` with the same arguments, or says how to install PowerShell 7 when `pwsh` is missing. The
  documented install command runs it with `pwsh -NoProfile -File`, which works from either shell.

### Verification

- CI passed on Ubuntu (Lua addon test, installer lint with PSScriptAnalyzer 1.25.0, version check) and Windows
  (locked restore, format check, C# tests, self-contained publish). A new Windows check starts the installer
  from Windows PowerShell 5.1 and confirms it hands itself to `pwsh` with its arguments intact: the source
  copy, a relative `-InstallRoot`, and a spaced path with a trailing backslash plus every switch.
- The 0.1.1 installer was run on Windows with `pwsh -File` and installed to the default location with the
  Start Menu shortcut. The `spanreed` launcher and the PATH change are new here and first run when this
  release is installed. The addon has still not run in the real game.

## [0.1.1] - 2026-12-05

### Added

- Signed per-user installer, `Install-Spanreed.ps1`, published with each release. The release workflow
  stamps it with the version and the app zip's SHA-256 before signing, so its signature covers every file.
- Releases now publish when a `Version.props` change merges into `main`; the workflow creates the tag.

### Fixed

- The journal envelope's `softwareVersion` and the generated `Spanreed_Link` TOC were hard-coded to 0.1.0.
  Both now come from `Version.props` through `SpanreedVersion`, and the C# harness checks it.

### Verification

- CI passed on Ubuntu (Lua addon test, installer lint with PSScriptAnalyzer 1.25.0, version check) and Windows
  (locked restore, format check, C# tests, self-contained publish).
- The installer's stamping step was tested locally; this release is the first to sign and publish it, and
  the first published by merging a version bump. The addon has still not run in the real game.

## [0.1.0] - 2026-12-04

First walking skeleton.

### Added

- `Spanreed` addon for WoW Forever (TOC Interface 16001): records login, logout, money, zone, level, quest,
  own-loot and death events into the `SpanreedDB` SavedVariables; `/spanreed sync` reloads the UI to save.
- Spanreed.Core: Battle.net `product.db` install discovery with a registry fallback, a span-based
  SavedVariables parser, a JSONL journal with an EDDN-style envelope, and an optional NDJSON upload endpoint.
- `Spanreed_Link` generated addon that acknowledges the highest kept event, so the addon prunes it at next load.
- Spanreed desktop app (WinUI 3, Windows App SDK 2.7.0, unpackaged, self-contained): install cards, addon
  install, live file watcher, event feed.

### Verification

- Addon test (Lua 5.1, stubbed WoW API) and the C# harness pass on Linux and on Windows (kaladin).
- The app was built and run on Windows against a demo game folder: the addon install stamped Interface 16001
  and the live watcher showed a new event in about 2 seconds. The addon has not yet run in the real game.
- GitHub CI passed on Ubuntu (Lua addon test, version check) and Windows (locked restore, format check,
  C# tests, self-contained publish).
- This is the first signed release, so it is also the first end-to-end test of the signing workflow.
