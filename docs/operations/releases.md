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

## Milestone Cadence & Release Waves ([Issue #52](https://github.com/aleon1220/fde-sharp-backlog/issues/52))

* **Sequenced Milestone Rhythm:** Scope is delivered in focused waves mapped to semver milestones and tagged GitHub Releases:
  * **Milestone #1 (`release-fde-version`, closed):** Baseline CLI/TUI delivery, pre-production NuGet lockfile hardening, logging levels, OpenAI gateway support, and release packaging (`v1.0.0`).
  * **Milestone #5 (`Tweaks 1.5`, closed):** Interactive orchestrator polish, workflow telemetry refinements, and grouped test runner output.
  * **Milestone #2 (`v1.1.0-core-capabilities-and-polish`, closed):** 7-provider orchestration (`Copilot SDK`, Gemini, OpenAI, Grok, Azure, Claude, Manual), secret hygiene, interactive copy/picker flows, and Linux RAM key storage.
  * **Milestone #4 (`v1.2.0-sre-hardening-and-batch-intelligence`, active):** Multi-provider redaction & `--verify`, `CancellationToken` & batch circuit-breaker, hardened non-root containers, exit-code/docs parity contracts, SRE telemetry & run audits, multi-story extraction (`P0`–`P3`), dynamic `fde-AI-prompts` composition, and release governance.
  * **Milestone #3 (`v2.0.0-managed-fde-backlog`, planned):** Deeper SDLC/TDLC scanners, PDF/Docling ingestion, and managed FDE backlog automation.

## Recommended `main` Branch Protection Ruleset

* **Pull Request & Linear History Policy:** Configure a GitHub branch protection ruleset targeting `main` with:
  * Require a pull request before merging (at least `1` approving review) and require review from [`.github/CODEOWNERS`](../../.github/CODEOWNERS).
  * Require conversation resolution and linear commit history (squash merges recommended so each stacked or standalone PR links cleanly to `Closes #<n>` and [`.github/workflows/project-sync.yml`](../../.github/workflows/project-sync.yml)).
  * Block force pushes and branch deletions on `main`.
* **Required CI Status Checks ([`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) & [`.github/workflows/preprod-nuget-uat.yml`](../../.github/workflows/preprod-nuget-uat.yml)):**
  * `Build, Test & Smoke (ubuntu-latest)`
  * `Build, Test & Smoke (windows-latest)`
  * `Container Build & Smoke (ubuntu-latest)`
  * `NuGet Restore & UAT (ubuntu-latest)`
  * `NuGet Restore & UAT (windows-latest)`
  * `Analyze (csharp)`
  * `Analyze (actions)`
  * `GitGuardian Security Checks`

## Automated Dependency Hygiene (Dependabot & Locked NuGet Restores)

* **Weekly Automated PRs ([`.github/dependabot.yml`](../../.github/dependabot.yml)):** Opens up to `5` scoped PRs every Monday (`09:00 UTC`) across `nuget` (`Microsoft.Copilot.SDK`, `Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio`, `coverlet.collector`) and `github-actions` workflows (`chore(deps)` / `chore(ci)`).
* **Locked-Mode Verification ([`Directory.Build.props`](../../Directory.Build.props)):** Because `RestoreLockedMode=true` is enforced on CI builds, every `nuget` Dependabot update must refresh both [`src/SmartBacklogAssistant/packages.lock.json`](../../src/SmartBacklogAssistant/packages.lock.json) and [`tests/SmartBacklogAssistant.Tests/packages.lock.json`](../../tests/SmartBacklogAssistant.Tests/packages.lock.json) cleanly before merging:

```bash
# Re-evaluate NuGet lockfiles cleanly after approving a Dependabot NuGet bump
dotnet restore SmartBacklogAssistant.slnx --force-evaluate
dotnet restore SmartBacklogAssistant.slnx --locked-mode
dotnet build SmartBacklogAssistant.slnx -c Release -p:TreatWarningsAsErrors=true --no-restore
./scripts/test.sh -c Release --no-build
```

## Companion `aleon1220/fde-AI-prompts` Pinning & Contract Compatibility

* **Ref & Branch Pinning:** Production pipelines consuming remote prompts via `backlog process --prompt-source auto` or `backlog draft --prompt-ref ...` should pin verified upstream tags or release branches with `--prompt-branch <tag|branch>` rather than relying blindly on mutable refs.
* **Cache Resilience & Contract Gates:** Upstream changes are bounded by ETag (`304 Not Modified`) / 60-minute TTL caching under `<workspace>/smart-backlog-assistant/prompt-cache/` with `--offline` fallback, and validated against [`ExternalPromptRepositoryTests`](../../tests/SmartBacklogAssistant.Tests/Unit/ExternalPromptRepositoryTests.cs) plus [`DynamicPromptComposerTests`](../../tests/SmartBacklogAssistant.Tests/Unit/DynamicPromptComposerTests.cs) to catch heterogeneous Markdown or JSON schema drift prior to release.

See also: [install-binary.md](../getting-started/install-binary.md) · [containers.md](containers.md) · [github-project.md](github-project.md) · [Issue #52](https://github.com/aleon1220/fde-sharp-backlog/issues/52) · [Issue #59](https://github.com/aleon1220/fde-sharp-backlog/issues/59)
