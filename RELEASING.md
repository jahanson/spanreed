# Versioning and releases

The app and the addon are versioned and released separately:

| Product | Version source | Changelog | Tag | Assets |
|---|---|---|---|---|
| App | `Version.props` (app, core and tests) | `CHANGELOG.md` | `app-v<version>` | app zip, signed installer, `SHA256SUMS.txt` |
| Addon | `addon/Spanreed/Spanreed.toc` `## Version:` | `addon/CHANGELOG.md` | `addon-v<version>` | addon zip, `SHA256SUMS.txt` |

Versions are canonical `major.minor.patch`, optionally with a SemVer prerelease such as `0.2.0-rc.1`. No
floating or rewritten tags. Releases before the split (`v0.1.0` to `v0.1.2`) carried both products under one
`v<version>` tag; the workflow and the app's updater treat such a tag as released for either. Before 1.0,
minor releases may change the event format; patches are fixes.

The app checks both kinds of release (anonymously; the repository is public) at start and every six hours.
It updates the addon in every install that already has it, and installs a newer app beside the running one.
Only app releases are marked Latest, so `releases/latest/download/Install-Spanreed.ps1` always finds the
installer.

## Preparing a release

1. For the app, change `Version.props` and add its `## [version]` section to `CHANGELOG.md`. For the addon,
   change the TOC's `## Version:` and add its section to `addon/CHANGELOG.md`. Each section must describe
   what was actually verified. One PR may release either or both.
2. Open a PR and let CI pass.
3. Only after publication is authorized, merge it into `main`.

On a push to `main`, the workflow compares the version values before the first pushed commit and after the
last. Changing only the addon's interface number or notes leaves its release untouched. An app-only bump
can publish only the app, even if an earlier addon release failed. The same rule applies to an addon-only bump.
The workflow creates each tag on the tested commit when it publishes the release.

To retry a failed release, fix the cause on `main` and run the Release workflow from `main`
(`workflow_dispatch`). A manual dispatch considers both versions and skips any with an existing product or
legacy tag.

## Workflow

`.github/workflows/release.yml` runs four jobs:

1. **version** (Ubuntu) selects the products eligible for this event. For each selected version without
   a release tag, it validates the version and reads its changelog section for the release notes.
2. **windows** (app only, `release` environment, OIDC): locked restore, C# tests, self-contained win-x64
   publish, then Azure Artifact Signing of `Spanreed.exe`, `Spanreed.dll` and `Spanreed.Core.dll` (SHA-256,
   RFC 3161 timestamp). It requires valid timestamped signatures from the expected publisher and the source
   version in `Spanreed.dll`, then zips the app, stamps the installer with the version and app zip hash, signs
   it the same way and checks it. See [SIGNING.md](SIGNING.md).
3. **publish** (app only, Ubuntu, `contents: write`): writes `SHA256SUMS.txt` after signing, creates a draft
   `app-v<version>` release with the assets and then publishes it, which creates the tag. A prerelease
   version is marked prerelease and does not become Latest.
4. **addon** (addon only, Ubuntu, `contents: write`): runs the Lua addon test, zips the `Spanreed` folder,
   writes `SHA256SUMS.txt`, and publishes `addon-v<version>`, never as Latest.

Assets:

- `spanreed-<version>-win-x64.zip`: the self-contained app folder (no .NET or Windows App SDK install needed).
  Unzip anywhere and run `Spanreed.exe`. It no longer carries the addon: "Install addon" downloads the newest
  addon release.
- `Install-Spanreed.ps1`: the signed installer for this app release (see [INSTALLING.md](INSTALLING.md)). The
  workflow writes the version and the app zip's SHA-256 into it before signing, so its signature covers the zip.
  The app's updater relies on this too: it installs an app zip only if this signed file names its hash.
- `spanreed-addon-<version>.zip`: the `Spanreed` addon folder alone, for `Interface\AddOns`. The addon can't
  carry an Authenticode signature; the app checks its SHA-256 against the digest GitHub reports for the asset.
- `SHA256SUMS.txt`: SHA-256 of that release's other assets.

The workflow never overwrites a release or asset. If it fails after creating a draft, inspect the draft and
the run's artifacts, then finish or delete only that draft before rerunning from `main`. Never move a tag.

CI (`ci.yml`) runs on pull requests and on `main`: the Lua addon test and both version checks on Ubuntu, and the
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
