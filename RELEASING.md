# Versioning and releases

`Version.props` is the single version source for the app, core and tests; the addon TOC's `## Version:`
must equal it. Versions are canonical `major.minor.patch`, optionally with a SemVer prerelease such as
`0.2.0-rc.1`. Tags are exactly `v` plus that value. No floating or rewritten tags. Before 1.0, minor releases
may change the event format; patches are fixes.

## Preparing a release

1. Change `Version.props` and `addon/Spanreed/Spanreed.toc` together, and add the matching `## [version]`
   section to CHANGELOG.md. The section must describe what was actually verified.
2. Open a PR and let CI pass.
3. Only after publication is authorized, merge it into `main`.

Merging a `Version.props` change into `main` is the publication trigger: nobody pushes a tag. The workflow
creates the `v<version>` tag on the tested commit when it publishes the signed release. A version that
already has a tag is skipped, so re-running the workflow cannot release it twice. To retry a failed release,
fix the cause on `main` and run the Release workflow from `main` (`workflow_dispatch`).

## Workflow

`.github/workflows/release.yml` runs three jobs:

1. **version** (Ubuntu): the run is on `main`; `Version.props` is valid SemVer and has no `v<version>` tag yet;
   the TOC matches; CHANGELOG.md has a section for the version, which becomes the release notes.
2. **windows** (`release` environment, OIDC): locked restore, C# tests, self-contained win-x64 publish, then
   Azure Artifact Signing of `Spanreed.exe`, `Spanreed.dll` and `Spanreed.Core.dll` (SHA-256, RFC 3161
   timestamp). It requires valid timestamped signatures from the expected publisher and the source version
   in `Spanreed.dll`, then zips the app and the addon, stamps the installer with the version and app zip
   hash, signs it the same way and checks it. See [SIGNING.md](SIGNING.md).
3. **publish** (Ubuntu, the only job with `contents: write`): writes `SHA256SUMS.txt` after signing, creates a
   draft release with all assets and then publishes it, which creates the tag. A prerelease version is marked prerelease and does
   not become Latest.

Assets:

- `spanreed-<version>-win-x64.zip`: the self-contained app folder (no .NET or Windows App SDK install needed).
  Unzip anywhere and run `Spanreed.exe`. It also carries the addon for its "Install addon" button.
- `spanreed-addon-<version>.zip`: the `Spanreed` addon folder alone, for `Interface\AddOns`.
- `Install-Spanreed.ps1`: the signed installer for this release (see [INSTALLING.md](INSTALLING.md)). The
  workflow writes the version and the app zip's SHA-256 into it before signing, so its signature covers the zip.
- `SHA256SUMS.txt`: SHA-256 of the zips and the installer.

The workflow never overwrites a release or asset. If it fails after creating a draft, inspect the draft and
the run's artifacts, then finish or delete only that draft before rerunning from `main`. Never move a tag.

CI (`ci.yml`) runs on pull requests and on `main`: the Lua addon test and version check on Ubuntu, and the
locked restore, format check, C# tests and an unsigned publish on Windows. It has no signing identity.

## Action pins

Pins match nahel-forge/wowlive and jahanson/zygor-guides as of 2026-12-05:

| Action | Release | Commit |
|---|---|---|
| actions/checkout | v7.0.1 | 3d3c42e5aac5ba805825da76410c181273ba90b1 |
| actions/setup-dotnet | v6.1.0 | 0f4a354dd5547a28c70b7853dbd95d5b67886e73 |
| actions/upload-artifact | v7.0.2 | cf430e030ddbb5b0abf93d22962f4752f3646cd9 |
| actions/download-artifact | v8.0.2 | 9000827ccba6bdab643e8b6fd33ac0654aef8333 |
| azure/login | v3.1.0 | a641126d1b8aa4d1fa005f4f92df94a3a4c4c906 |
| azure/artifact-signing-action | v2.0.0 | c7ab2a863ab5f9a846ddb8265964877ef296ee82 |

When updating, check each action's latest release and resolve its commit; don't copy a remembered tag.
