# Release signing

Release builds reuse the `hsn.dev` Azure Artifact Signing setup already used by jahanson/hub,
nahel-forge/wowlive and jahanson/zygor-guides. Pull request CI is unsigned and has no signing identity.

## Account and identity

| Setting | Value |
|---|---|
| Subscription | hsn.dev |
| Resource group | hsndev |
| Signing account | hanson-sign |
| Certificate profile | HansonPublicTrust |
| Endpoint | https://scus.codesigning.azure.net/ |
| Expected certificate publisher | Joseph Hanson |
| User-assigned managed identity | link-router-github-signing (existing) |
| Role | Artifact Signing Certificate Profile Signer, scoped only to HansonPublicTrust (existing) |
| GitHub environment | release, restricted to the main branch |

Authentication is OIDC through azure/login. No client secret or signing key is stored in GitHub. The
identity's existing role is reused. This repository needs its own federated credential on that identity,
named `github-jahanson-spanreed-release`:

```text
issuer:   https://token.actions.githubusercontent.com
audience: api://AzureADTokenExchange
subject:  repo:jahanson@1548511/spanreed@1484284088:environment:release
```

The subject is the prefix this repository's OIDC settings return
(`gh api repos/jahanson/spanreed/actions/oidc/customization/sub`) plus `:environment:release`. Don't
substitute an older name-only subject format.

Variables under the GitHub `release` environment (identifiers, not credentials): `AZURE_CLIENT_ID`,
`AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_SIGNING_ENDPOINT`, `AZURE_SIGNING_ACCOUNT`,
`AZURE_SIGNING_PROFILE` and `AZURE_SIGNING_PUBLISHER`. The environment's deployment policy rejects every
branch but `main` and all PR jobs; the workflow also refuses any ref but `main`.

## What gets signed

Only Spanreed's own binaries in the self-contained publish folder: `Spanreed.exe`, `Spanreed.dll` and
`Spanreed.Core.dll`, with SHA-256 and Microsoft's RFC 3161 timestamp service. The .NET and Windows App SDK
files beside them are already Microsoft-signed. The addon is Lua source and is not signed.

The installer, `Install-Spanreed.ps1`, is signed in the same job after the zips exist. Its source in
`scripts/` holds placeholders and refuses to run; the workflow replaces them with the version and the app
zip's SHA-256, then signs the result. The installer checks its own signature and then the zip's hash, so
one signature from the expected publisher covers every file in the self-contained app, including the
unsigned JSON, resources and addon files and the Microsoft binaries. Unlike WowLive's installer, its signed
bytes are not kept in git, so nobody re-signs it by hand. The checksum file is written after signing and
only proves a download arrived intact. No unsigned fallback is allowed for a release.

The desktop updater downloads the signed installer as data. It verifies the Authenticode publisher,
reads the release version and ZIP hash from the signed script, and checks the entire ZIP against that
hash before extraction. It also verifies the three Spanreed binaries before installing the new version.

The repository's `NuGet.Config` is set aside during the signing step only and restored afterwards, even on
failure: the action installs its `sign` tool with `dotnet tool install --add-source`, which the .NET SDK
rejects while package source mapping applies
([Azure/artifact-signing-action#143](https://github.com/Azure/artifact-signing-action/issues/143)). Remove
the workaround once a tagged action release includes
[#168](https://github.com/Azure/artifact-signing-action/pull/168). The same workaround signed
jahanson/zygor-guides v1.0.1.

## Status

Verified end to end by v0.1.0 (2026-12-05, then tag-triggered): `Spanreed.exe`, `Spanreed.dll` and
`Spanreed.Core.dll` were signed by Joseph Hanson with Microsoft RFC 3161 timestamps, and the downloaded
assets matched `SHA256SUMS.txt`. The OIDC subject depends only on the `release` environment, so the switch
to publishing on merge does not change the federated credential.

## References

- [Artifact Signing integration guidance](https://learn.microsoft.com/en-us/azure/artifact-signing/how-to-signing-integrations)
- [Azure login with OIDC](https://learn.microsoft.com/en-us/azure/developer/github/connect-from-azure-openid-connect)
- [Official signing action](https://github.com/Azure/artifact-signing-action)
