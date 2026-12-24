# Deployment

Distributed as a portable zip through GitHub Releases on the public repo `SpyridonLaz/bitburrow`, installed by Forge (`../../forge-launcher`).

## Release a version
1. Set the version in `Cargo.toml` and the `bitburrow` entry of `Cargo.lock` (plain SemVer, e.g. `0.3.1`), and the first line of `README.md`.
2. Commit, merge into `main`, then tag the merged commit `v<version>` and push the tag. The tag starts the release, not the merge.
3. `.github/workflows/launcher-release.yml` stops if the tagged commit is not on `main` (previews too), checks the tag equals the Cargo version, runs `scripts/launcher-build.ps1 -DownloadModels` (models fetched from Hugging Face and checked against the pins in `src/Models.cs`), then `scripts/launcher-package.ps1`, and publishes `bitburrow-<version>-win-x64.zip` + `SHA256SUMS.txt`.
4. A `-suffix` version (e.g. `-preview.1`) is published as a prerelease; the launcher treats it as one whatever the GitHub flag says, and only shows it to users who opt in.

The zip holds `bitburrow.exe`, `BitBurrow.Engine.exe` and `Models\`.

## Launcher catalog
- Entry source: `../launcher-entry.json` (id, name, tagline, description, colour, exe, icon). The packager copies it into the published entry.
- The live catalog is `catalog/apps.json` on `main` of `SpyridonLaz/forge-launcher`; its "Sign catalog" workflow re-signs it on push. Never commit a hand-made `.sig`.
- The launcher always offers the highest SemVer, so never publish a version higher than the one intended to be current.
