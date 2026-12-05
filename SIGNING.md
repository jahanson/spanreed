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
| GitHub environment | release, restricted to tags matching v* |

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
`AZURE_SIGNING_PROFILE` and `AZURE_SIGNING_PUBLISHER`. The environment's deployment policy rejects branch
and PR jobs; the workflow also requires an exact version tag on a commit in `main`.

## What gets signed

Only Spanreed's own binaries in the self-contained publish folder: `Spanreed.exe`, `Spanreed.dll` and
`Spanreed.Core.dll`, with SHA-256 and Microsoft's RFC 3161 timestamp service. The .NET and Windows App SDK
files beside them are already Microsoft-signed. The addon is Lua source and is not signed. The checksum file
is written after signing, so it covers the final signed zips. No unsigned fallback is allowed for a release.

The repository's `NuGet.Config` is set aside during the signing step only and restored afterwards, even on
failure: the action installs its `sign` tool with `dotnet tool install --add-source`, which the .NET SDK
rejects while package source mapping applies
([Azure/artifact-signing-action#143](https://github.com/Azure/artifact-signing-action/issues/143)). Remove
the workaround once a tagged action release includes
[#168](https://github.com/Azure/artifact-signing-action/pull/168). The same workaround signed
jahanson/zygor-guides v1.0.1.

## Status

Not yet exercised. The first authorized tag release is the first end-to-end signing test; until it passes,
configuration readback alone does not prove signing works. Before that tag, the federated credential above
must exist and the `release` environment must hold the variables.

## References

- [Artifact Signing integration guidance](https://learn.microsoft.com/en-us/azure/artifact-signing/how-to-signing-integrations)
- [Azure login with OIDC](https://learn.microsoft.com/en-us/azure/developer/github/connect-from-azure-openid-connect)
- [Official signing action](https://github.com/Azure/artifact-signing-action)
