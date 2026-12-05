# AGENTS.md

Spanreed is a WoW Forever addon plus a Windows desktop client that syncs the addon's SavedVariables after
play. Read README.md for the design. This file holds the rules for working in the repository.

## Commands

The SDK is pinned exactly in `global.json` (`rollForward: disable`). The projects target .NET 10, so running
the test harness also needs the .NET 10 runtime. From the repository root:

```sh
dotnet restore Spanreed.slnx --locked-mode
dotnet build tests/Spanreed.Tests -c Release --no-restore
dotnet run --project tests/Spanreed.Tests -c Release --no-build
lua5.1 tests/addon/addon_test.lua .
dotnet publish src/Spanreed.App -c Release -r win-x64 -p:Platform=x64 --no-restore -o artifacts/publish
```

`build.ps1` runs the tests and the publish in one step on Windows.

- Warnings fail the build (`TreatWarningsAsErrors`). CI also runs `dotnet format --verify-no-changes`.
- Both test projects are plain harnesses, not xUnit: `tests/Spanreed.Tests` (C#) and `tests/addon` (Lua 5.1
  with a stubbed WoW API). A failure throws and names the scenario.
- Tautological tests are prohibited. Derive expected results from the contract or independent fixture data.
  Choose inputs for which the regression being tested gives a different observable result.
- The WinUI app builds only for a platform (`-r win-x64 -p:Platform=x64` or ARM64), never AnyCPU.

## Versions and dependencies

- The app and the addon are versioned and released separately. `Version.props` is the app's version (app,
  core and tests; `CHANGELOG.md`). `addon/Spanreed/Spanreed.toc`'s `## Version:` is the addon's
  (`addon/CHANGELOG.md`). See RELEASING.md.
- Restores are locked (`packages.lock.json` per project; `RestoreLockedMode` when `CI=true`). Bumping the SDK
  or a package means refreshing every lock file in the same change, on Windows.
- `NuGet.Config` clears other sources and maps every package ID to nuget.org. A new package needs a mapping
  entry. Prefer in-box APIs: each dependency widens the supply chain.
- Spanreed.Core stays trimming and Native AOT compatible: source-generated JSON, `[GeneratedRegex]`, no
  reflection over types (reading assembly attributes, as `SpanreedVersion` does, is fine), ordinal string
  comparison (`InvariantGlobalization` is on).
- Never hard-code the product version in code or tests; use `SpanreedVersion.Value`.
- Third-party GitHub Actions are pinned to full commit SHAs; keep them pinned and keep both workflows aligned.

## Safety

- Never install the addon into, or write to, a real game folder (`_forever_`, `_classic_era_`, `_retail_`)
  during tests or demos. Use a demo game folder. Never attach to or touch a running WoW process.
- SavedVariables and WTF folders from a real account are personal data: keep them out of git (see
  `.gitignore`) and out of test fixtures.
- No version bumps, releases, signing or release-workflow changes without an explicit publication request
  from the maintainer. Merging a `Version.props` change into `main` publishes a signed app release, and
  merging a change to the addon TOC's `## Version:` publishes an addon release (see RELEASING.md and
  SIGNING.md); never push `app-v*`, `addon-v*` or `v*` tags by hand.
- `scripts/Install-Spanreed.ps1` is the unsigned installer source. Keep it ASCII-only and clean under
  PSScriptAnalyzer's default rules and `CodeFormatting` (CI checks both). Its two `__SPANREED_*__`
  placeholders must each appear exactly once: the release workflow stamps them and signs the result. It must
  still parse in Windows PowerShell 5.1, which hands it to `pwsh` (CI's Windows job checks the hand-off).
- Work on a branch and open a pull request; don't push to `main` directly.
- Use US English in code, docs and commit messages.
