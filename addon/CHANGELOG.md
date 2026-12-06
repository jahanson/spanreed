# Addon changelog

All notable changes to the Spanreed addon are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/). An addon release's GitHub notes are its section below.

Until 0.1.2 the addon shipped inside each app release; those versions are in the app's `CHANGELOG.md`.

## [Unreleased]

## [0.3.0] - 2026-12-06

### Added

- The addon records what each character carries, for the app's item database (`SpanreedDB.inventory`):
  the bags (with the keyring and reagent bag), equipped gear, and the bags in the bag slots. It scans at
  login, at logout and whenever bags or gear change. Forever holdings use the character's full name,
  including the surname. At the bank, the addon records the character's bank tabs, the bags installed
  in their sockets, and the warband bank on clients where the game enables it. Opening a personal bank
  on Forever still records that character's items. A complete scan replaces the previous snapshot.
- Item details (name, quality, item level, required level, type and subtype, stack size, equip slot, icon,
  sell price and binding) are saved in `SpanreedDB.items` for every item seen in bags, gear or loot. When
  the game has not cached an item yet, the addon asks it to load the item and fills in the details when
  they arrive. The addon refreshes details on the first sighting in each session.

### Changed

- On WoW Forever, events name the character by given name and surname ("Veriwind Winterwind"), because
  only the pair is unique there. Until the game reports the surname, events keep the given name alone.
- Loot counts only when the loot message's sender GUID is the player's, or, without a GUID, when the
  full name matches, so an alt or group member who shares the given name is never credited.

### Verification

- The Lua 5.1 addon test covers bags, gear and bag slots, uncached items filled in later, the bank and
  warband bank only while the bank is open, rescans replacing old snapshots, and a warband bank the
  character cannot view. It also covers loot credited by the sender's GUID before the surname is known,
  and none by a given name alone. The bag, bank and item functions and events were checked against
  Forever's UI source (1.60.1.71309). Not yet run in the real game.

## [0.2.2] - 2026-12-05

### Changed

- `/spanreed sync` records one `reload` event with `sync = true`. `/reload`, direct calls to
  `C_UI.Reload()`, and reloads from the Settings panel record a plain `reload`. If the game rejects a sync
  and play continues, the next reload or logout keeps its own event. A fresh login is always recorded.

### Verification

- The Lua 5.1 addon test passed in CI, against a stubbed game API whose `ReloadUI` calls `C_UI.Reload` as
  Forever's does. It covers `/spanreed sync`, `/reload`, direct `C_UI.Reload()` calls, the Settings
  panel's reload, rejected and silently blocked syncs, a reload that never happened, and logouts after
  reloads. Against the 0.2.1 addon, 7 of these checks fail.
- Not yet run in the real game: that the hooks fire before `PLAYER_LOGOUT` there is inferred from
  Forever's UI source.

## [0.2.1] - 2026-12-05

### Fixed

- Characters were recorded as "Name-" on WoW Forever, which has no realms (its realm functions return an
  empty string). The addon now records the name alone when there is no realm, and keeps "Name-Realm"
  where there is one.

### Verification

- The Lua 5.1 addon test passed in CI. New checks with empty realm functions record "Veriwind" at login
  and on later events, and an empty normalized realm falls back to the realm name; all three fail against
  0.2.0. The "Name-Realm" case for other flavors is unchanged.
- The empty "Veriwind-" was seen in the real game on Forever 1.60.1. The fix has not run in the game yet.

## [0.2.0] - 2026-12-05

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

### Verification

- The Lua 5.1 addon test passed in CI, against a stubbed game API, for the probe, the catalog and the
  catalog acknowledgments from `Spanreed_Link`.
- Trainer and merchant reads were checked against Forever's own UI code (the `forever` branch of
  Gethe/wow-ui-source, 1.60.1.71309): trainer rows use the mainline shape, and vendor rows come from
  `C_MerchantFrame.GetItemInfo`.
- The addon has not run in the real game. This is its first release on its own (`addon-v0.2.0`); the app's
  updater installs it into game folders that already have the addon.
