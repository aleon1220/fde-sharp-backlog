# Engineering Findings & Iteration Backlog (`feature/connect-gemini-api`)

## 1. Runtime & Architecture Findings Gathered

During the implementation and verification of the **Runtime Gemini Secret API Key Injection** use case on branch `feature/connect-gemini-api`, the following technical findings were gathered:

### Finding 1: Multi-Scope OS Environment Variable Resolution on Windows
* **Observation:** When users register `GEMINI_API_KEY` on Windows via `setx GEMINI_API_KEY "..."` or the Windows System Properties dialog, the variable is persisted to `EnvironmentVariableTarget.User` or `EnvironmentVariableTarget.Machine` rather than already-running terminal sessions (`EnvironmentVariableTarget.Process`).
* **Action Taken:** `GeminiSecretProvider` now checks `EnvironmentVariableTarget.Process` first, falls back to `User` and `Machine` scopes when running on Windows (`OperatingSystem.IsWindows()`), and injects the resolved secret into the active process environment.
* **Supported Variables (in precedence order):**
  1. CLI Flag: `--api-key <key>`
  2. OS Environment Variable: `GEMINI_API_KEY` (Primary)
  3. OS Environment Variable: `GOOGLE_API_KEY` (Google AI SDK standard alias)
  4. OS Environment Variable: `AI_API_KEY` (Legacy/container fallback)

### Finding 2: Interactive CLI Prompt Gate vs. Headless Execution
* **Observation:** When a user has not registered a Gemini key in the OS or passed `--api-key`, interactive CLI runs must pause and ask the user for their key (directing them to `https://aistudio.google.com/api-keys`) before proceeding. However, automated CI/CD or Kubernetes runs (`--non-interactive` or redirected EOF streams) must never block indefinitely waiting for `Console.ReadLine()`.
* **Action Taken:** `GeminiSecretProvider.ResolveOrPrompt` loops on interactive input until a non-empty key is entered, and throws a fast, actionable `InvalidOperationException` referencing `https://aistudio.google.com/api-keys` if `--non-interactive` is enabled or `stdin` reaches EOF.

### Finding 3: Zero-Leakage Secret Masking in Runtime Telemetry
* **Observation:** Printing runtime environment diagnostics (OS, Build Info, Enabled AI Model, Key Source) risks leaking raw secrets into console logs, container stdout (`podman logs`), or generated artifacts.
* **Action Taken:** All console banners and orchestrator guidance messages strictly use `GeminiSecretProvider.MaskKey` (`****<last4>`), ensuring the plaintext secret never appears in `Console.Out` or saved files.

### Finding 4: Host .NET SDK Drift & Container Virtualization Diagnostics
* **Observation:** On the Windows test host (`Microsoft Windows 10.0.26100 | X64`), the global `C:\Program Files\dotnet` installation only contained the `.NET 8.0.33` runtime without a `.NET 10.0` SDK, and WSL2/Podman Machine was blocked by `HCS_E_HYPERV_NOT_INSTALLED`. Installing `.NET SDK 10.0.403` into the user-scoped `$HOME\.dotnet` directory enabled native `.NET 10` compilation and test execution without admin privileges.
* **Action Taken:** `RuntimeEnvironmentService` now inspects and prints OS platform/architecture, assembly build version/configuration (`Debug`/`Release`), `.NET` framework description, and the enabled AI model (`Google Gemini (gemini-2.5-flash)`) at startup so environment discrepancies are immediately visible.

### Finding 5: Non-Clean Workstation NuGet Source Drift & Pre-Production Restore Hardening ([Issue #57](https://github.com/aleon1220/fde-sharp-backlog/issues/57) · Child of [#6](https://github.com/aleon1220/fde-sharp-backlog/issues/6))
* **Observation:** During live UAT and dogfooding on a non-clean workstation environment, package restore for `Microsoft.Copilot.SDK` (`2.0.1`) and test runners failed because the host user's `NuGet.Config` lacked an active `nuget.org` v3 feed registration (or carried stale/disabled feeds).
* **Action Taken:**
  * Hardened [`nuget.config`](../../nuget.config) with `<clear />` inside `<packageSources>` and `<disabledPackageSources>` alongside `https://api.nuget.org/v3/index.json` (`protocolVersion="3"`), preventing host `NuGet.Config` drift from poisoning repo restores.
  * Added [`Directory.Build.props`](../../Directory.Build.props) (`RestorePackagesWithLockFile=true`, CI `RestoreLockedMode=true`) and committed deterministic lockfiles ([`src/SmartBacklogAssistant/packages.lock.json`](../../src/SmartBacklogAssistant/packages.lock.json) and [`tests/SmartBacklogAssistant.Tests/packages.lock.json`](../../tests/SmartBacklogAssistant.Tests/packages.lock.json)).
  * Added cross-platform restore scripts ([`scripts/restore-nuget.sh`](../../scripts/restore-nuget.sh), [`scripts/restore-nuget.ps1`](../../scripts/restore-nuget.ps1)) supporting `--fix-user-config`, `--clear-cache`, `NUGET_ENABLE_ENHANCED_HTTP_RETRY=true` exponential backoff, upstream caching proxies (`NUGET_PROXY_FEED_URL` / `NUGET_PROXY_ONLY`), local fallback caches (`NUGET_FALLBACK_FEED_DIR` / `NUGET_FALLBACK_PACKAGES_DIR` / `.nuget/fallback`), and ephemeral token-scoped auth (`NUGET_AUTH_TOKEN` / `VSS_NUGET_ACCESSTOKEN` / `GITHUB_TOKEN`) via `NuGetPackageSourceCredentials_upstream_proxy`.
  * Updated [`Containerfile`](../../Containerfile) (`--locked-mode` restore, `--no-restore` publish, retry env vars), [`SecretRedactor`](../../src/SmartBacklogAssistant/Services/SecretRedactor.cs) (`NUGET_AUTH_TOKEN` / `VSS_NUGET_ACCESSTOKEN` masking), [`.github/workflows/preprod-nuget-uat.yml`](../../.github/workflows/preprod-nuget-uat.yml), [`build-from-source.md`](../getting-started/build-from-source.md), and [`NuGetHardeningContractTests`](../../tests/SmartBacklogAssistant.Tests/Unit/NuGetHardeningContractTests.cs).

### Finding 6: Interactive TTY Secret Keystroke Masking via Intercepted `ReadKey` ([Issue #26](https://github.com/aleon1220/fde-sharp-backlog/issues/26) · [SBA-102])
* **Observation:** Entering secrets (Google Gemini, OpenAI Gateway, Azure/BYOK API keys) during interactive terminal sessions risked credential exposure via plaintext terminal echo during screen-shares, pairing sessions, or over-the-shoulder viewing.
* **Action Taken:**
  * Added `GeminiSecretProvider.ReadMaskedLine` and `GeminiSecretProvider.ReadMaskedInput` utilizing `Console.ReadKey(intercept: true)` on interactive TTY sessions (`!Console.IsInputRedirected && !Console.IsOutputRedirected`).
  * Typed keystrokes render as asterisks (`*`), with full support for `Backspace` (`\b \b`) and `Escape` (buffer clearing) in-line editing. Non-printable control characters are safely filtered.
  * Preserves seamless `TextReader.ReadLine()` fallback for redirected pipes, CI environments, and unit testing streams.
  * Updated `GeminiSecretProvider.ResolveOrPrompt` and `AsIsV1Workflow` (OpenAI Gateway and generic provider prompts) to use masked entry and display only masked confirmation (`****<last4>`).
  * Added unit and integration tests verifying interactive TTY keystroke masking, editing keys, control key filtering, and redirected fallback.

### Finding 7: GitHub Project V2 Control Plane Schema, Token Scope Isolation & Automated Lifecycle Sync ([Issue #50](https://github.com/aleon1220/fde-sharp-backlog/issues/50))
* **Observation:** GitHub's default `GITHUB_TOKEN` and standard GitHub App integrations lack user/org `project` GraphQL permissions (`Resource not accessible by integration` on `projectsV2`). Without declarative field schemas and automated PR-to-issue lifecycle transitions, sprint boards drift across Milestones #1–#3.
* **Action Taken:**
  * Codified the canonical GitHub Project V2 taxonomy in [`.github/project-v2-schema.json`](../../.github/project-v2-schema.json): `Status` (`Todo`, `In Progress`, `In Review`, `Done`), `Priority` (`P0`, `P1`, `P2`, `P3`), `Backlog Type` (`Type01: Complete`, `Type02: Schedule`, `Baseline/Audit`), `Area` (`CLI/TUI`, `AI Providers`, `SRE/DevOps`, `Prompt Library`, `Docs/GitHub`), `Target Milestone` (`M1`, `M2`, `M3`), `Effort` (`XS`, `S`, `M`, `L`), `Sprint` iteration field, and 4 role-focused views (**Active Sprint Board**, **M1 Release & UAT Gate**, **M2 Priority Triage**, **v2.0 Roadmap**).
  * Added [`GitHubProjectSyncService`](../../src/SmartBacklogAssistant/Services/GitHubProjectSyncService.cs) for deterministic issue/PR metadata inference, `Closes #<n>` / `Fixes #<n>` / `Resolves #<n>` linked issue extraction, and status transition resolution (`Todo` -> `In Progress` -> `In Review` -> `Done`), plus `PROJECT_TOKEN` / `GH_PROJECT_TOKEN` redaction in [`SecretRedactor`](../../src/SmartBacklogAssistant/Services/SecretRedactor.cs).
  * Added [`.github/workflows/project-sync.yml`](../../.github/workflows/project-sync.yml), [`scripts/setup-github-project.sh`](../../scripts/setup-github-project.sh), and [`scripts/setup-github-project.ps1`](../../scripts/setup-github-project.ps1) combining `actions/add-to-project@v1.0.2` and GraphQL mutations with safe step-summary degradation when `PROJECT_TOKEN` is unset.

### Finding 8: Multi-Provider API Key Lifecycle, Cross-Provider Isolation & Secret-Free `settings.json` ([Issue #64](https://github.com/aleon1220/fde-sharp-backlog/issues/64))
* **Observation:** Previously, non-Gemini `--api-key` arguments passed through `AsIsV1Workflow` risked invoking Gemini secret fallback paths, while Workspace & Settings lacked an interactive unified interface to enter, syntax-check, live-verify, scope, or clear keys across all 5 API-key providers (`gemini`, `openai`, `azure`, `claude`, `copilot-sdk`).
* **Action Taken:**
  * Added [`SessionEnvironmentStore`](../../src/SmartBacklogAssistant/Services/SessionEnvironmentStore.cs) and [`ApiKeyManagementService`](../../src/SmartBacklogAssistant/Services/ApiKeyManagementService.cs) with strict offline format validation, placeholder/`Bearer`/`ENV_VAR=` rejection, cross-provider prefix mismatch detection, optional live verification (`--verify`), `SecretRedactor` log masking, and explicit session-vs-user clear scoping (`GITHUB_TOKEN` preserved in OS User target for `gh` CLI compatibility).
  * Wired `backlog keys` (`status|set|validate|verify|clear`), `[K] Manage AI Provider API Keys` in Workspace & Settings, and `/keys` slash commands in [`Program`](../../src/SmartBacklogAssistant/Program.cs) and [`CliMenuRunner`](../../src/SmartBacklogAssistant/Workflow/CliMenuRunner.cs), while keeping `CliSettings` (`settings.json`) strictly secret-free.

### Finding 9: Native Linux Dogfood Usability, Workspace Defaults & Markdown Scannability ([Issue #69](https://github.com/aleon1220/fde-sharp-backlog/issues/69) · Milestone #1 / [#6](https://github.com/aleon1220/fde-sharp-backlog/issues/6))
* **Observation:** An audit of `README.md` and all 15 guides under `docs/` ahead of Milestone #1 (`release-fde-version`) Linux dogfood sign-off identified two friction areas: (1) dense single-line prose (up to `1,011` characters in `interactive-repl.md` and `651` characters in `providers.md`) and guides lacking fenced `bash` code blocks (`workspace.md`, `logging-and-secrets.md`, `releases.md`); and (2) native Linux environment assumptions where `WorkspacePathService` defaults `!IsWindows` to `/mnt/c/workspace` (WSL2) and `OsClipboardService` relies on `wl-copy`, `xclip`/`xsel`, or `SBA_OSC52=1` without upfront Linux setup snippets.
* **Action Taken:**
  * Restructured `docs/usage/{cli.md,interactive-repl.md}`, `docs/configuration/{workspace.md,providers.md,logging-and-secrets.md,environment-variables.md}`, `docs/getting-started/{install-binary.md,build-from-source.md}`, and `docs/operations/{releases.md,containers.md}` with nested `*` bullet lists and task-grouped, copy-pasteable `bash` code blocks.
  * Documented `SBA_WORKSPACE_ROOT="$HOME/workspace"`, `SBA_OSC52=1` / `wl-copy` / `xclip` / `xsel` clipboard behavior, standalone `backlog` binary vs. `dotnet run` parity, `stderr` NDJSON capture (`2> sba-debug.jsonl`), and rootless Linux Podman `:Z` volume mounts.
  * Executed an end-to-end Linux dogfood verification pass across both the packaged `linux-x64` single-file release binary (`./scripts/package-release.sh`) and `.NET 10` source build (`dotnet test -c Release`), confirming zero friction across headless subcommands and interactive REPL/Orchestrator flows.

---

## 2. Prioritized Backlog for Next Iteration

The following backlog items have been structured in Jira-ready `Type01` (`complete` — Given/When/Then) and `Type02` (`schedule` — Title + Description) formats for upcoming sprints:

### [SBA-101] Live Google Gemini `generateContent` API Integration (`Type01` — `complete` | Priority: P0)
* **User Story:** As an engineering lead, I want the orchestrator to send the rendered Markdown prompt to the live Google Gemini API (`gemini-2.5-flash`) using the runtime-injected `GEMINI_API_KEY`, so that unstructured discovery notes and noisy transcripts are dynamically transformed into validated Jira stories.
* **Acceptance Criteria (Given / When / Then):**
  * **Given** a valid `GEMINI_API_KEY` obtained from `https://aistudio.google.com/api-keys` is injected via OS environment variable or CLI prompt
  * **When** `AiModelOrchestrator` processes raw discovery notes with `AiProviderType.GoogleGemini`
  * **Then** the application invokes the Gemini endpoint with structured JSON output enforcement and binds the response to `ProcessedOutcome`

### [SBA-102] Masked Character Input (`ReadKey`) for Interactive CLI Secret Prompt (`Type01` — `complete` | Priority: P1) — **COMPLETED** ([Issue #26](https://github.com/aleon1220/fde-sharp-backlog/issues/26))
* **User Story:** As a developer entering my Gemini API key in a shared terminal or screen-share, I want keystrokes masked with `*` during interactive CLI entry, so that shoulder-surfing or screen recordings do not expose my plaintext key.
* **Acceptance Criteria (Given / When / Then):**
  * **Given** `GEMINI_API_KEY` is not set in the OS environment and the user runs the CLI interactively
  * **When** the user types their Gemini API key at the CLI prompt
  * **Then** the terminal intercepts keystrokes without echoing plaintext characters and displays `****<last4>` upon confirmation

### [SBA-103] Kubernetes `SecretKeyRef` & `.NET User Secrets` Provider Support (`Type02` — `schedule` | Priority: P1)
* **Description:** Extend `GeminiSecretProvider` and `k8s/smart-backlog-pod.yaml` to consume Kubernetes `Secret` manifests (`valueFrom.secretKeyRef`), `.NET User Secrets` (`dotnet user-secrets`), and 1Password CLI (`op run`) environment injection so production containers and local workstations avoid storing plaintext keys in shell profiles.

### [SBA-104] Gemini API Key Pre-Flight Validation & Retry Policy (`Type01` — `complete` | Priority: P2)
* **User Story:** As a CLI user, I want immediate validation of my Gemini API key format and clear retry handling on transient `HTTP 429` / `503` responses, so that invalid keys or rate limits are diagnosed before full pipeline execution.
* **Acceptance Criteria (Given / When / Then):**
  * **Given** a user supplies a Gemini API key via OS environment variable or CLI prompt
  * **When** the Gemini API returns `400 API_KEY_INVALID` or `429 RESOURCE_EXHAUSTED`
  * **Then** the CLI logs a clear diagnostic message with a link to `https://aistudio.google.com/api-keys` or applies exponential backoff for transient errors

### [SBA-105] Developer Environment Bootstrap & SDK Pre-Flight Script (`Type02` — `schedule` | Priority: P2)
* **Description:** Provide cross-platform bootstrap scripts (`scripts/setup-dev-env.ps1` and `scripts/setup-dev-env.sh`) that verify `.NET 10.0 SDK` availability (configuring `$HOME/.dotnet` on `PATH` if needed), check `GEMINI_API_KEY` registration across OS scopes, and validate Podman/WSL2 virtualization readiness.

### [SBA-106] Unified Wizard Orchestrator & Quick-Action Navigation (`Type01` — `complete` | Priority: P1)
* **User Story:** As a CLI user running Smart Backlog Assistant interactively, I want `[1] Wizard Orchestrator` at the top of the main menu offering every workflow, preview/refine/copy, settings, and diagnostic option in one cohesive hub with single-key shortcuts (`w/d/p/v/s/c/?/q`) and universal `[b]ack`/`[q]uit` navigation, so that common backlog workflows work end-to-end from one orchestrator.
* **Acceptance Criteria (Given / When / Then):**
  * **Given** the user launches the interactive REPL (`dotnet run --project src/SmartBacklogAssistant`)
  * **When** the user navigates via `[0-5]`, enters `[1] Wizard Orchestrator` (`[0-6]`, `/wizard`, `@filename`), or promotes from `[4] Preview & Copy` via `[E]`
  * **Then** the Wizard Orchestrator handles goal drafting, single-file review, saved `.md` reconstruction/refinement (`Verbosity`, `Refine`, `Type`), quick copy (`Simple`, `Raw`, `Markdown`, `Clean`, `Fields`), workspace settings (`[9]` Default Verbosity, `/verbosity`), and runtime diagnostics cleanly.

### [SBA-107] Interactive Output Selection, Clean Plain Text & OSC 52 Clipboard (`Type01` — `complete` | Priority: P1 — Issue #12)
* **User Story:** As a CLI operator, I want to fuzzy-select saved outcomes and individual Jira fields (`simple`, `raw`, `md`, `clean`, `title`, `story`, `desc`, `ac`, `alt1..alt3`) with keyboard navigation, route picker prompts to `stderr`, and copy clean text via native clipboards or OSC 52 fallback, so that pasting into Jira or piping `stdout` requires zero manual cleanup.
* **Acceptance Criteria (Given / When / Then):**
  * **Given** generated or saved Markdown outcomes exist in `./out`
  * **When** the user runs `preview --select`, `--copy <simple|clean|title|story|desc|ac|alt1>`, `/copy <target>`, `[4] Preview & Copy`, or `[S]`/`[N]` in the Guided Wizard
  * **Then** `InteractiveSelector` fuzzy-matches files and Jira fields (with `stderr` prompt routing in `--select` mode and graceful non-interactive exit), `MarkdownOutcomeRenderer` supports unformatted Simple (`Title / --- / Description`) and border-free clean text, `OsClipboardService` falls back to OSC 52 (`tmux`-aware) when native tools are unavailable, and all automated tests pass.

### [SBA-108] Simpler `Type01` & `Type02` CLI/TUI Output Format & Verbosity Modes (`Type01` — `complete` | Priority: P1 — Issue #8)
* **User Story:** As a CLI/TUI operator, I want `Type01` (`complete`) and `Type02` (`schedule`) outputs to render with clean terminal cells, selectable verbosity modes (`Minimalistic <=25w`, `Balanced <=57w`, `Detailed <=95w`), zero live-vs-saved drift, and quiet-by-default step chrome, so that reviewing and copying backlog items is immediate and scannable.
* **Acceptance Criteria (Given / When / Then):**
  * **Given** a user drafts or processes a `Type01`, `Type02`, or `Both` item via CLI or TUI
  * **When** the outcome is rendered in the terminal and saved to `./out`
  * **Then** `Type01` persists and renders `Title`, `User Story`, concise `Description`, `Acceptance`, and `Alternatives`; `Type02` renders strictly `Title`, concise `Description`, and `Alternatives` without injecting `User Story`; verbosity adapts cleanly (`Minimalistic`, `Balanced`, `Detailed`) with persisted `defaultVerbosity`; terminal cells strip `# [Jira - ...]`, `###`, and `**` clutter while preserving full Markdown in `.md` files and `md` copy; and pre-table output condenses to compact `✓ Collected`, `✓ Expanded`, and `✓ Generated` lines.

### [SBA-109] Harden Pre-Production NuGet Restores to Prevent UAT and Dogfooding Outages (`Type02` — `schedule` | Priority: P1 — Issue #57, Child of #6 — Implemented)
* **Objective:** Harden NuGet feed reliability, source registration, and restore reproducibility across pre-production runners and non-clean developer/UAT workstations to eliminate build interruptions.
* **Implemented Hardening Deliverables:**
  * **Isolated Repository `nuget.config`:** Pins `https://api.nuget.org/v3/index.json` (`protocolVersion="3"`) with `<clear />` inside `<packageSources>` and `<disabledPackageSources>` plus `<packageRestore>` defaults.
  * **Lockfile Determinism (`Directory.Build.props` + `packages.lock.json`):** Enables `RestorePackagesWithLockFile=true` and CI `RestoreLockedMode=true`, with committed lockfiles for `SmartBacklogAssistant` and `SmartBacklogAssistant.Tests`.
  * **Caching Proxies & Local Fallback Feeds:** Conditional MSBuild properties (`NUGET_PROXY_FEED_URL`, `NUGET_PROXY_ONLY`, `NUGET_FALLBACK_FEED_DIR`, `NUGET_FALLBACK_PACKAGES_DIR`, `.nuget/fallback`) and managed restore scripts ([`scripts/restore-nuget.sh`](../../scripts/restore-nuget.sh), [`scripts/restore-nuget.ps1`](../../scripts/restore-nuget.ps1)).
  * **Ephemeral Token-Scoped CI/CD Auth & Secret Redaction:** Uses `NUGET_AUTH_TOKEN`, `VSS_NUGET_ACCESSTOKEN`, or `GITHUB_TOKEN` (plus OIDC `id-token: write` readiness in [`.github/workflows/preprod-nuget-uat.yml`](../../.github/workflows/preprod-nuget-uat.yml)) passed in memory via `NuGetPackageSourceCredentials_upstream_proxy`, with `SecretRedactor` masking tokens in `stderr` logs.
  * **HTTP Retries & Container/Docs Parity:** Configures `NUGET_ENABLE_ENHANCED_HTTP_RETRY=true` (6 retries, HTTP 429 + `Retry-After` handling), hardens [`Containerfile`](../../Containerfile) (`--locked-mode` + `--no-restore`), and documents recovery workflows in [`build-from-source.md`](../getting-started/build-from-source.md).

### [SBA-110] Execute CLI Tool from Versioned GitHub Binary (`Type01` — `complete` | Priority: P0 — Issue #59, Milestone #1 — Implemented)
* **User Story:** As a CLI user, I want to download and execute versioned, CI-verified `SmartBacklogAssistant` binaries directly from GitHub Releases using clear instructions in `README.md`, so that I can trust green-checked builds and follow a fast, repeatable setup without building from source.
* **Implemented Deliverables:**
  * **Embedded Prompt Parity & Diagnostics ([`SmartBacklogAssistant.csproj`](../../src/SmartBacklogAssistant/SmartBacklogAssistant.csproj), [`PromptTemplateService`](../../src/SmartBacklogAssistant/Services/PromptTemplateService.cs), [`WorkspaceDiagnosticService`](../../src/SmartBacklogAssistant/Services/WorkspaceDiagnosticService.cs), [`AsIsV1Workflow`](../../src/SmartBacklogAssistant/Workflow/AsIsV1Workflow.cs)):** Embeds built-in `prompts/*.md` resources inside the compiled binary (`IncludeNativeLibrariesForSelfExtract=true`) and updates `Directory.Build.props` so standalone single-file binaries run full prompts and report `(bundled in binary)` outside any git checkout.
  * **Cross-Platform Packaging & Out-of-Repo Smoke Scripts ([`scripts/package-release.sh`](../../scripts/package-release.sh), [`scripts/package-release.ps1`](../../scripts/package-release.ps1)):** Publishes self-contained single-file binaries (`PublishSingleFile=true`, `PublishTrimmed=false`), archives `.tar.gz` / `.zip` payloads (`SmartBacklogAssistant` + `backlog` symlink on POSIX), generates `.sha256` checksums, and smoke-tests both extracted archives and isolated standalone binaries (`--version`, `--help`, `status`, `draft`, `process`).
  * **Green-Gated Release Workflow ([`.github/workflows/release-binaries.yml`](../../.github/workflows/release-binaries.yml)):** Triggers on `v*` tags and `workflow_dispatch`; gates `package` (`linux-x64`, `win-x64`, `osx-arm64`) behind `verify` (hardened lockfile restore, Release `-warnaserror` build, full `dotnet test`); assembles `SHA256SUMS.txt`; attaches SLSA provenance via `actions/attest-build-provenance@v2`; and publishes GitHub Releases only when every check passes green.
  * **Documentation & Verification:** Added the end-to-end **Install & Run from Tested GitHub Binary** guide in [`install-binary.md`](../getting-started/install-binary.md), plus unit/contract tests in [`PromptTemplateServiceTests`](../../tests/SmartBacklogAssistant.Tests/Unit/PromptTemplateServiceTests.cs) and [`ReleaseBinaryContractTests`](../../tests/SmartBacklogAssistant.Tests/Unit/ReleaseBinaryContractTests.cs).

### [SBA-111] Configure GitHub Project V2 Custom Fields, Views, and Automated Workflow Sync (`Type01` — `complete` | Priority: P1 — Issue #50, Milestone #1 — Implemented)
* **User Story:** As a Senior PM and FDE lead managing work across Milestones #1–#3, I want structured custom fields, role-focused board views, and automated status transitions in the linked GitHub Project V2 board, so that sprint priorities, UAT gates, and cross-milestone dependencies stay current without manual grooming.
* **Implemented Deliverables:**
  * **Declarative Schema & 4 Saved Views ([`.github/project-v2-schema.json`](../../.github/project-v2-schema.json)):** Defines single-select fields `Priority` (`P0`–`P3`), `Backlog Type` (`Type01: Complete`, `Type02: Schedule`, `Baseline/Audit`), `Area` (`CLI/TUI`, `AI Providers`, `SRE/DevOps`, `Prompt Library`, `Docs/GitHub`), `Target Milestone` (`M1`–`M3`), `Effort` (`XS`–`L`), `Status` (`Todo`, `In Progress`, `In Review`, `Done`), `Sprint` iteration cadence, and 4 views (**Active Sprint Board**, **M1 Release & UAT Gate**, **M2 Priority Triage**, **v2.0 Roadmap**).
  * **Deterministic C# Classification & Secret Redaction ([`GitHubProjectSyncService`](../../src/SmartBacklogAssistant/Services/GitHubProjectSyncService.cs), [`SecretRedactor`](../../src/SmartBacklogAssistant/Services/SecretRedactor.cs)):** Classifies issue/PR metadata, extracts linked closing references (`Closes #<n>`), resolves lifecycle status transitions, and masks `PROJECT_TOKEN` / `GH_PROJECT_TOKEN`.
  * **GitHub Actions Auto-Sync & Bootstrap ([`.github/workflows/project-sync.yml`](../../.github/workflows/project-sync.yml), [`scripts/setup-github-project.sh`](../../scripts/setup-github-project.sh), [`scripts/setup-github-project.ps1`](../../scripts/setup-github-project.ps1)):** Auto-enrolls new issues/PRs via `actions/add-to-project@v1.0.2` and GraphQL, populates Milestone/Area/Priority/Backlog Type/Effort fields, transitions linked issues to `In Progress` / `In Review` / `Done`, supports one-click `workflow_dispatch` field bootstrap & M1–M3 backfill, and is verified by [`GitHubProjectSyncContractTests`](../../tests/SmartBacklogAssistant.Tests/Unit/GitHubProjectSyncContractTests.cs).

### [SBA-112] Enable API Key Management for AI Providers in Workspace & Settings (`Type01` — `complete` | Priority: P1 — Issue #64 — Implemented)
* **User Story:** As a CLI/TUI user configuring Smart Backlog Assistant across multiple AI providers, I want to enter, validate, verify, scope, and clear API keys directly inside Workspace & Settings (`[K]`), the REPL (`/keys`), and headless CLI (`backlog keys`) without exposing plaintext credentials, so that provider onboarding is fast, safe, and immediately effective without manual shell restarts.
* **Implemented Deliverables:**
  * **Unified Session Environment Overlay & Key Lifecycle Service ([`SessionEnvironmentStore`](../../src/SmartBacklogAssistant/Services/SessionEnvironmentStore.cs), [`ApiKeyManagementService`](../../src/SmartBacklogAssistant/Services/ApiKeyManagementService.cs)):** Coordinates `gemini`, `openai`, `azure`, `claude`, and `copilot-sdk` keys across active session memory and optional OS User env persistence (`--scope session|user|all`), enforces strict syntax/placeholder/prefix-mismatch checks before save, runs optional live verification (`--verify`) with [`SecretRedactor`](../../src/SmartBacklogAssistant/Services/SecretRedactor.cs), and keeps `settings.json` completely secret-free.
  * **Workspace & Settings `[K]`, REPL `/keys` & Headless `backlog keys` ([`CliMenuRunner`](../../src/SmartBacklogAssistant/Workflow/CliMenuRunner.cs), [`Program`](../../src/SmartBacklogAssistant/Program.cs), [`AsIsV1Workflow`](../../src/SmartBacklogAssistant/Workflow/AsIsV1Workflow.cs)):** Provides `*`-masked interactive keystroke input, re-prompts with actionable hints on invalid/mismatched keys, reflects key updates/clears immediately in `status`, `models` (including live Azure & Anthropic model discovery), `draft`, and `process`, and isolates Gemini key persistence from non-Gemini `--api-key` runs.
  * **Tests & Documentation:** Verified by [`ApiKeyManagementServiceTests`](../../tests/SmartBacklogAssistant.Tests/Unit/ApiKeyManagementServiceTests.cs), [`CliArgumentParserTests`](../../tests/SmartBacklogAssistant.Tests/Unit/CliArgumentParserTests.cs), [`CliSubcommandTests`](../../tests/SmartBacklogAssistant.Tests/Integration/CliSubcommandTests.cs), and [`CliMenuRunnerTests`](../../tests/SmartBacklogAssistant.Tests/Integration/CliMenuRunnerTests.cs), with updated user & architecture docs in [`README.md`](../../README.md), [`docs`](../README.md), and [`PLAN.md`](PLAN.md).

### [SBA-113] Enhance Markdown Documentation for Linux Testing (`Type01` — `complete` | Priority: P1 — Issue #69, Milestone #1 — Implemented)
* **User Story:** As a documentation engineer, I want to format instructions using bullet points and code blocks, so that dogfood testing in Linux is clear and efficient.
* **Implemented Deliverables:**
  * **Structured Bullets & Task-Grouped `bash` Code Blocks:** Refactored [`cli.md`](../usage/cli.md), [`interactive-repl.md`](../usage/interactive-repl.md), [`workspace.md`](../configuration/workspace.md), [`providers.md`](../configuration/providers.md), [`logging-and-secrets.md`](../configuration/logging-and-secrets.md), [`environment-variables.md`](../configuration/environment-variables.md), [`install-binary.md`](../getting-started/install-binary.md), [`build-from-source.md`](../getting-started/build-from-source.md), [`releases.md`](../operations/releases.md), and [`containers.md`](../operations/containers.md) so every guide pairs scannable `*` bullets with copy-pasteable fenced `bash` blocks.
  * **Native Linux Dogfood Readiness:** Documented `SBA_WORKSPACE_ROOT="$HOME/workspace"` (avoiding `/mnt/c/workspace` on non-WSL2 Linux hosts), Linux clipboard tools (`wl-copy`, `xclip`, `xsel`) and `SBA_OSC52=1` / `tmux` fallback, standalone `backlog` binary vs. `dotnet run` command equivalence, and `stderr` NDJSON logging (`2> sba-debug.jsonl`).
  * **Live Linux Dogfood Pass & Contract Verification:** Validated end-to-end on Linux using both the standalone `linux-x64` single-file binary and `.NET 10` source build (`dotnet restore --locked-mode`, `dotnet build -c Release -p:TreatWarningsAsErrors=true`, `dotnet test -c Release`).

### [SBA-114] Implement First-Class CLI & TUI Support for xAI Grok API Calls (`Type01` — `complete` | Priority: P1 — Issue #71, Milestone #5 `Tweaks 1.5` — Implemented)
* **User Story:** As a CLI/TUI operator, I want xAI Grok supported as a first-class AI provider (`--provider grok`, `XAI_API_KEY` / `GROK_API_KEY`, `https://api.x.ai/v1`), so that I can generate, preview, and verify backlog items using `grok-4.7` directly from the assistant.
* **Implemented Deliverables:**
  * **Provider, Catalog & Security Wiring:** Added `AiProviderType.XaiGrok`, `OpenAiGatewayClient.ResolveXaiGrokConfiguration`, `SecretRedactor` `xai-` token masking, `ModelCatalogService` xAI recommendations (`grok-4.7`, `grok-4.6`, `grok-4.5`, `grok-4.3`), and `ApiKeyManagementService` format validation + live verification (`https://console.x.ai`).

### [SBA-115] Implement Consistent Timestamped File Naming for CLI Output Artifacts (`Type01` — `complete` | Priority: P1 — Issue #72, Milestone #5 `Tweaks 1.5` — Implemented)
* **User Story:** As a CLI user saving backlog items, I want artifacts in `./out` saved using `yyyy-MM-dd_HHmm-<concise-name>-goal.md`, so that generated files sort chronologically and never overwrite previous runs.
* **Implemented Deliverables:**
  * **Deterministic Naming Engine:** Added `WorkspacePathService.CreateConciseArtifactSlug`, `FormatArtifactBaseName`, and `ResolveUniqueArtifactPaths`, injected `TimeProvider` into `AsIsV1Workflow.SaveTicketArtifacts`, and archived legacy naming conventions in [`archive.md`](../archive.md).

### [SBA-116] Display Official AI Provider Badges & Per-Test Runner Output (`Type01` — `complete` | Priority: P1 — Issue #73, Milestone #5 `Tweaks 1.5` — Implemented)
* **User Story:** As a CLI/TUI engineer, I want official accessible provider SVG assets stored cleanly alongside ANSI-colored and ASCII-fallback terminal badges plus clear per-test PASS/FAIL output, so that active providers and test suite results are unmistakably clear at a glance.
* **Implemented Deliverables:**
  * **SVG Registry & CLI/TUI Badges:** Bundled accessible official SVGs under `assets/badges/` with licensing in [`LICENSES.md`](../../assets/badges/LICENSES.md), implemented `ProviderBadgeService`, and integrated CLI/TUI badges into `status`, `keys`, outcome headers, and menus alongside [`scripts/test.sh`](../../scripts/test.sh) and [`scripts/test.ps1`](../../scripts/test.ps1).

### [SBA-117] Fix xAI Grok API Provider Defaults, Key Normalization, and Error Diagnostics (`Type01` — `complete` | Priority: P1 — Issue #74, Milestone #5 `Tweaks 1.5` — Implemented)
* **User Story:** As a CLI/TUI operator using `--provider grok`, I want Grok API calls to use xAI's recommended Responses API default, clean OS-env key normalization, and accurate xAI diagnostics/hints, so that live Grok runs work smoothly and key errors give clear `XAI_API_KEY` guidance.
* **Implemented Deliverables:**
  * **Responses API Default & Key Hygiene:** Updated [`OpenAiGatewayClient`](../../src/SmartBacklogAssistant/Services/OpenAiGatewayClient.cs) to default `XaiGrok` to `/v1/responses` (preserving `--wire-api chat`), strip quotes/`Bearer `/env assignments cleanly, isolate reasoning output items from answer extraction, and add preflight key checks in [`AiProviderOrchestrator`](../../src/SmartBacklogAssistant/Services/AiProviderOrchestrator.cs).
  * **xAI Log/Error Attribution & Clean Spinner Output:** Added xAI HTTP [`LogEvents`](../../src/SmartBacklogAssistant/Services/LogEvents.cs) (`4020–4022`), routed `console.x.ai` / `Incorrect API key` failures in [`TerminalUx`](../../src/SmartBacklogAssistant/Services/TerminalUx.cs) to `XAI_API_KEY` / `backlog keys verify grok` hints, fixed `LiveEnabled` precedence in [`AsIsV1Workflow`](../../src/SmartBacklogAssistant/Workflow/AsIsV1Workflow.cs), and prevented stdout spinner/stderr trace collisions.

### [SBA-118] Improve CLI `agy` Theme with Two-Horizontal-Line REPL Emphasis & Readable Output (`Type01` — `complete` | Priority: P1 — Issue #75, Milestone #5 `Tweaks 1.5` — Implemented)
* **User Story:** As a terminal REPL user, I want emphasized headers, output sections, and active prompts cleanly framed by two subtle horizontal lines under the `agy` theme, so that interactive menus and command results are intuitive and effortless to scan.
* **Implemented Deliverables:**
  * **Dual Horizontal Rule Emphasis & REPL Prompt Framing:** Added width-aware `─` (ASCII `-` fallback) helpers in [`ConsoleColorWriter`](../../src/SmartBacklogAssistant/Services/ConsoleColorWriter.cs) and updated [`CliMenuRunner`](../../src/SmartBacklogAssistant/Workflow/CliMenuRunner.cs), [`InteractiveSelector`](../../src/SmartBacklogAssistant/Services/InteractiveSelector.cs), [`RuntimeEnvironmentService`](../../src/SmartBacklogAssistant/Services/RuntimeEnvironmentService.cs), [`MarkdownOutcomeRenderer`](../../src/SmartBacklogAssistant/Services/MarkdownOutcomeRenderer.cs), [`TerminalUx`](../../src/SmartBacklogAssistant/Services/TerminalUx.cs), and [`Program`](../../src/SmartBacklogAssistant/Program.cs).
