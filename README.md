# Spanreed

<img align="right" src="docs/branding/ruby-reed.svg" width="88" height="88" alt="Ruby Reed, a ruby-tipped gold pen">

A WoW Forever addon plus a WinUI 3 desktop client that syncs what you did in game, the same way
Wowhead, Raider.IO and WeakAuras Companion do it: the addon writes SavedVariables, the client reads
them the moment WoW saves, and writes a small generated addon back to acknowledge what it kept.

```
WoW Forever ──(/reload, logout)──▶ WTF\Account\NAME\SavedVariables\Spanreed.lua
                                         │  FileSystemWatcher, 350 ms debounce
                                         ▼
                               Spanreed.exe ──▶ %LOCALAPPDATA%\Spanreed\journal\events-YYYY-MM-DD.jsonl
                                         │      %LOCALAPPDATA%\Spanreed\catalog.json (world catalog)
                                         │      %LOCALAPPDATA%\Spanreed\items.json (item database)
                                         │      (optional) POST application/x-ndjson to your endpoint
                                         ▼
          Interface\AddOns\Spanreed_Link\Link.lua  (ack: highest event kept,
                                                    catalog: highest generation merged) ──▶ addon prunes at next load
```

## Pieces

| Path | What it is |
| --- | --- |
| `addon/Spanreed` | The addon. Records login, logout, UI reloads (`/spanreed sync` as a sync), gold changes, zone, level, quests, own loot and deaths into `SpanreedDB`, snapshots each character's bags, gear and bank and the warband bank with item details, and keeps a world catalog of NPCs, vendors, trainers and loot by source, one generation per session. `/spanreed sync` reloads the UI so the client gets the events now. |
| `src/Spanreed.Core` | No UI, AOT-compatible. Finds installs through Battle.net's `product.db` (WowUp's method) with the registry as fallback, parses SavedVariables from UTF-8 spans, journals EDDN-style envelopes, writes `Spanreed_Link`. |
| `src/Spanreed.App` | WinUI 3 (Windows App SDK 2.7.0), unpackaged, self-contained. Status, live feed, a searchable Items page, one-click addon install, and updates for itself and the addon from GitHub releases. |
| `tests/Spanreed.Tests` | Plain harness: `dotnet run --project tests/Spanreed.Tests`. |
| `tests/addon/addon_test.lua` | Runs the addon under Lua 5.1 with a stubbed WoW API and writes the SavedVariables fixture the C# tests parse. |

## Rules the design follows

- Addons can't reach the network, and WoW writes SavedVariables only at /reload, logout or disconnect.
- The ack lives in a separate generated addon, never in `Spanreed.lua`, because WoW overwrites that file at logout.
- With an endpoint set, the ack is what the server accepted, so nothing is deleted before delivery.
- The world catalog is a delta per session. A saved generation never changes, so the client merges each one
  once into `catalog.json`, which keeps its own watermark per addon install. Generation numbers only grow.
- Inventories are snapshots, not deltas: each place (bags, bank, equipped, warband bank) is replaced by its
  newest scan, and `items.json` records the difference as history. The bank can only be read while it is
  open, so its snapshot is as old as the last bank visit. Loot totals come from events, with their own
  watermark in `items.json`; a new `items.json` starts from the journal's loot.
- Personal banks are tracked per character. On clients with a shared warband bank, the app groups bank
  snapshots by game flavor and the part of the account folder name before `#`, using the whole name for
  legacy folders. For multiple WoW licenses this can count one bank twice or replace one bank's snapshot
  with another's. The folder rule still needs validation against shared banks on a live Retail install.
- WoW Forever runs the mainline UI family (the `forever` branch of Gethe/wow-ui-source), not Classic Era's:
  read API shapes there, and treat secret values as unknown.
- TOCs get the install's own interface number from `product.db` (WoW Forever 1.60.1 is 16001).
- A brand-new addon folder needs a full game restart; after that, `/reload` is enough.
- The app and the addon have separate versions and releases (`app-v*`, `addon-v*`); see RELEASING.md.

## Build

```powershell
.\build.ps1            # tests, then publish to artifacts\Spanreed
artifacts\Spanreed\Spanreed.exe
```

Set `SPANREED_HOME` to keep state and the journal somewhere other than `%LOCALAPPDATA%\Spanreed`.
