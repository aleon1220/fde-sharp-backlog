# Releases & Packaging

Maintainer workflow for publishing CI-gated, checksummed, and attested standalone release binaries.

## Publishing a Release (Maintainers)

* **1. Local Packaging Dry-Run (Before Tagging):**
  * Run [`scripts/package-release.sh`](../../scripts/package-release.sh) on Linux/macOS (or [`scripts/package-release.ps1`](../../scripts/package-release.ps1) on Windows PowerShell) to publish a self-contained single-file binary, generate `.sha256` checksums, and execute out-of-repo standalone smoke tests (`--version`, `--help`, `status`, `draft`, `process`).
* **2. Green-Gated GitHub Release Pipeline ([`.github/workflows/release-binaries.yml`](../../.github/workflows/release-binaries.yml)):**
  * Push an annotated (or GPG-signed) semver tag (`vX.Y.Z`) from `main`, or trigger `workflow_dispatch` on `.github/workflows/release-binaries.yml`.
  * The `verify` job enforces `--locked-mode` NuGet restores, Release `-warnaserror` compilation, and the full test suite before `package` builds archives for `linux-x64`, `win-x64`, and `osx-arm64`.
* **3. Checksums & SLSA Provenance Attestation:**
  * The `release` job assembles `SHA256SUMS.txt`, signs SLSA build provenance via `actions/attest-build-provenance@v2`, and publishes the GitHub Release assets.

```bash
# 1. Run local Linux packaging & out-of-repo standalone binary smoke check
./scripts/package-release.sh --version v1.1.3 --rid linux-x64 --output-dir ./artifacts/releases
sha256sum -c ./artifacts/releases/SmartBacklogAssistant-v1.1.3-linux-x64.tar.gz.sha256

# 2. Check existing tags and create an annotated (or GPG-signed) tag on main
git tag --list "v*"
NEW_VERSION="v1.1.3"
git tag -a "$NEW_VERSION" -m "Release $NEW_VERSION"
# Optional GPG-signed tag (e.g., hardware key):
# git tag --sign "$NEW_VERSION" --message "Release $NEW_VERSION"
# git tag -v "$NEW_VERSION"

# 3. Push the tag to trigger the green-gated release-binaries.yml workflow
git push origin "$NEW_VERSION"

# 4. Monitor the release workflow and verify published assets
gh run list --workflow release-binaries.yml --limit 3
gh release view "$NEW_VERSION"
```

See also: [install-binary.md](../getting-started/install-binary.md) · [containers.md](containers.md) · [Issue #59](https://github.com/aleon1220/fde-sharp-backlog/issues/59)
