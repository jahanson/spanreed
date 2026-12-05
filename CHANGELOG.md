# Changelog

All notable changes are recorded here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and versions follow [Semantic Versioning](https://semver.org/). A release's GitHub notes are its section below,
so each section must state what was actually verified.

## [Unreleased]

### Added

- API probe. The addon records which of 57 game APIs the client has, once per game build and on
  `/spanreed probe`, which also prints the result. The feed shows it as "Game API check".
- The addon records world catalog observations by ID within each session in `SpanreedDB.catalog`.
  - NPCs keep their name, level range, classification, type, reaction and services. Nearby sightings use
    0.5% map cells. During combat, changing targets records available NPC details and skips the range check.
  - Vendor inventories retain previously observed items across partial refreshes. Each item records price,
    stack size, current stock and the most copies observed.
  - Trainers accumulate services across filters, visits and delayed updates. The addon reads Forever and
    Classic Era trainer rows, recording rank, category, cost, level, skill requirements, taught items and
    the profession's next rank when available.
  - Loot is counted per NPC or object and opening action across client languages. Pickpocketing and killing
    the same NPC count separately, as do successive mining yields. Identifiable empty corpses count toward
    drop rates, and fishing uses the loot window's fishing flag.
  Players and player-controlled units are never recorded, and neither are the secret values the game
  returns when unit identity is restricted. Vendor rows come from `C_MerchantFrame.GetItemInfo`, as in
  Forever's UI.
- Catalog sync. Each session writes its own catalog generation. The desktop client merges every saved
  generation once into `%LOCALAPPDATA%\Spanreed\catalog.json`. Counts add up, level ranges widen, and
  vendor items and trainer services accumulate across visits. The client acknowledges each merged
  generation through `Spanreed_Link`. The status line shows how many sessions were merged.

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
