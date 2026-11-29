# Releasing

Novis is released the same way as RioCharts: versions from Nerdbank.GitVersioning, and a release
workflow that publishes to nuget.org with Trusted Publishing.

## Versions

[version.json](../version.json) holds the major and minor version and the prerelease tag. The patch is the
git height: the number of commits since `version.json`'s version last changed.

- `"0.1-preview"` gives `0.1.<height>-preview`, for example `0.1.42-preview`.
- `"1.0"` gives `1.0.<height>`, a stable release.

Only `master` and `release/v*` branches produce public versions. Other branches add the commit id
(`0.1.42-preview-g1a2b3c4d`), so a package built there can't be mistaken for a release.

To start the next version, change `version.json` in a pull request, for example to `"0.2-preview"`.
The height starts again from there.

## Releasing

1. Update [CHANGELOG.md](../CHANGELOG.md) on `master`.
2. In the repository's **Actions** tab, open **Create Release** and choose **Run workflow** on
   `master`.

The workflow ([create-release.yml](../.github/workflows/create-release.yml)) then:

- builds and runs every test, including SQL Server and PostgreSQL in containers;
- packs the ten packages, with symbol packages;
- checks that every package was made and that the symbol packages hold only portable PDBs;
- signs in to nuget.org with Trusted Publishing and pushes the packages;
- tags the commit with the version and creates a GitHub release with the packages attached.

The release is marked as a prerelease when the version has a tag such as `-preview`.

The package README on nuget.org is [assets/nuget-readme.md](../assets/nuget-readme.md), and the icon is
[assets/icon.png](../assets/icon.png).

## Trusted Publishing (one-time setup)

No API key is stored in the repository. The workflow's GitHub OIDC token is exchanged for a one-hour
nuget.org key by `NuGet/login`. nuget.org allows that exchange because of a trusted publishing policy:

1. Sign in to nuget.org, open your user menu, and choose **Trusted Publishing**.
2. Add a policy:
   - **Repository owner:** `joadan`
   - **Repository:** `Novis`
   - **Workflow file:** `create-release.yml` (the file name only)
   - **Environment:** leave empty
3. In the GitHub repository, under **Settings → Secrets and variables → Actions**, add a repository
   secret named `NUGET_USER` whose value is your nuget.org profile name (not your email).
