# Addon changelog

All notable changes to the Spanreed addon are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/). An addon release's GitHub notes are its section below.

Until 0.1.2 the addon shipped inside each app release; those versions are in the app's `CHANGELOG.md`.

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
