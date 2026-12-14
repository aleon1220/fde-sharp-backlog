# Smart Backlog Assistant — Project Plan

Building the **Smart Backlog Assistant** in .NET 10 (`net10.0`) using `Microsoft.Extensions.AI` and Azure OpenAI aligns directly with your enterprise client stack and your Azure enablement pathway for the Full Stack FDE certification. This plan structures your capstone around an AI-First SDLC paradigm: deterministic C# code handles file ingestion, PDF parsing, and schema validation, while the LLM handles unstructured requirement extraction, deduplication reasoning, and user story generation.

---

## Step 1: Problem Definition

### Problem Statement
Engineering teams lose significant velocity translating unstructured discovery notes, noisy meeting transcripts, and PDF specs into standardized, non-duplicate backlog items.

1. **Use Case 1** a simple CLI that implements the **AI User Story Work Item Flow** (formerly practical process as-is v1).

2. **Use Case 2 (Noisy Meeting Transcripts):** Ingest raw MS Teams sprint planning transcripts, filter out conversational filler, and extract actionable user stories with clear acceptance criteria.

3. **Use Case 3 (Technical Spec Decomposition):** Parse requirement PDFs into categorized engineering tasks with suggested priority levels (P0 to P3).

4. **Backlog Deduplication:** Cross-reference newly extracted requirements against an existing JSON backlog to flag overlapping tickets before creating duplicates.

5. **AI in Problem Framing:** Document how you used an LLM acting as a Senior Technical PM to stress-test edge cases and refine these three use cases.

---

## Step 2: Solution Design & Architecture

### AI User Story Work Item Flow

```mermaid
swimlane-beta TB
  subgraph local
    collect[Collect raw data]
    process[add to Copilot with pre-designed prompt]
    validate[copy outcome]
  end

  subgraph Review
    review[Review outcome]
    decide{backlog type?}
  end

  subgraph Jira
    complete[use given When Then]
    schedule[use title + description]
  end

  collect --> process --> validate --> review --> decide
    decide -->|Type01| complete
    decide -->|Type02| schedule
```

* **Ingestion Service (Deterministic C#):** Reads raw text files or extracts text from PDFs using the `PdfPig` NuGet package, and loads the existing JSON backlog via `System.Text.Json`.
* **Sequential Prompting Engine (`Microsoft.Extensions.AI`):** Uses `IChatClient` to execute a two-stage reasoning chain—first extracting and deduplicating core requirements, then formatting user stories.
* **Structured Output Enforcement:** Uses `GetResponseAsync<BacklogAnalysisResult>()` to bind the LLM response directly to strongly typed C# records, eliminating malformed JSON.
* **Human-in-the-Loop Gate:** Outputs the proposed stories to the console and a staging Markdown file, requiring engineer confirmation before updating the JSON backlog.

```mermaid
graph TD
    Input["Unstructured Input: TXT / MD / PDF"] --> Ingest["C# Ingestion & PdfPig Parser"]
    Backlog[("existing_backlog.json")] --> Ingest
    Ingest -->|"Sanitized Text + Current Backlog Context"| Step1["AI Step 1: Requirement Extraction & Deduplication"]
    Step1 -->|"Validated Requirements"| Step2["AI Step 2: User Story & Acceptance Criteria Generator"]
    Step2 -->|"Structured JSON Schema"| Validator["C# Schema & Error Handler"]
    Validator --> Output["Staging Report: Markdown + JSON"]
    Output -->|"Human-in-the-Loop Approval"| Backlog
```

* **Prompt Design Strategy:** Combine a Senior Technical Project Manager persona with step-by-step Chain-of-Thought instructions and a strict Zero Hallucination clause forbidding invented owners or dates.

---

## Step 3: Testing Approach

* **Scenario 1 (Discovery Transcript):** Create a sample MS Teams transcript containing small talk, conflicting opinions, and three concrete feature decisions.
* **Scenario 2 (Requirement PDF):** Create a short technical PDF describing an authentication or cloud migration feature with explicit security constraints.
* **Scenario 3 (Duplicate Detection):** Provide a requirement note that overlaps 80 percent with an item already inside your sample JSON backlog.
* **Definition of Good Output:** Verify that each run produces a concise requirement summary, "As a / I want / So that" user stories, Gherkin or bulleted acceptance criteria, P0–P3 priorities, and accurate duplicate flags.

---

## Step 4: Implementation Blueprint (.NET 10)

1. **Scaffold the Solution:** Run `dotnet new console --name SmartBacklogAssistant --framework net10.0` and add packages for `Microsoft.Extensions.AI`, `Microsoft.Extensions.AI.OpenAI`, `Azure.AI.OpenAI`, `PdfPig`, and `Microsoft.Extensions.Logging.Console`.
2. **Define C# Domain Records:** Create immutable `record` types (`BacklogAnalysisResponse`, `UserStoryDto`, `ExistingTicketDto`) annotated with `System.ComponentModel.Description` attributes to guide the AI schema generator.
3. **Build Resilient AI Calls:** Wrap `IChatClient` calls in `try/catch` blocks handling `ClientResultException` and network timeouts so rate limits or missing API keys fail gracefully with clear log messages.
4. **Add Observability Logging:** Use `ILogger` to log each pipeline stage (Document Loaded, Prompt Stage 1 Sent, Structured Output Parsed, Token Usage) to demonstrate process visibility to reviewers.
5. **Secure Configuration:** Load `OPENAI_API_KEY` or `AZURE_OPENAI_ENDPOINT` via .NET User Secrets or `.env` templates injected via 1Password CLI so zero credentials exist in source control.

---

## Step 5: Documentation & Reviewer Package

* **Reviewer-Friendly README:** Include architecture diagrams, prerequisites (.NET 10 SDK and API key setup), and one-line `dotnet run -- --input samples/meeting-notes.txt --backlog samples/backlog.json` test commands.
* **Prompt Engineering Log:** Document your v1 (monolithic prompt) versus v2 (role-based sequential prompt with structured output schema) to prove iterative prompt refinement.
* **AI-Assisted Development Evidence:** Include a section detailing how AI tools assisted in generating boilerplate C# records, unit test fixtures, and regex/PDF text sanitization during coding.
* **Reflection & Future Roadmap:** Discuss what worked well (type-safe structured outputs via `Microsoft.Extensions.AI`) and propose an Evaluator-Optimizer agent loop or MCP server integration as your next iteration.

---

## Step 6: Ergonomic CLI & TUI Standards ([Issue #3](https://github.com/aleon1220/fde-sharp-backlog/issues/3) · [Issue #5](https://github.com/aleon1220/fde-sharp-backlog/issues/5) · [Issue #7](https://github.com/aleon1220/fde-sharp-backlog/issues/7) · [Milestone #1 `release-fde-version`](https://github.com/aleon1220/fde-sharp-backlog/milestone/1))

### 1. Evaluation of Contemporary CLI & TUI Tools
* **Gemini CLI / Antigravity (`agy`):** Establishes interactive REPL ergonomics with a compact boxed workspace header, `/slash` commands, `@filename` context mentions, and progressive disclosure into submenus without sacrificing zero-config simplicity.
* **Astral `uv` (Python):** Sets the bar for fast verb-driven subcommands (`process`, `draft`, `status`, `config`, `models`), elapsed step timers (`✓ Resolved ... in 1ms`), non-intrusive Braille progress spinners, actionable error + `hint:` messages, and scannable per-command `--help`.
* **`kubectl` (Kubernetes CLI):** Establishes predictable resource/verb ergonomics, `-o` / `--output <md|json|both>` / `--json` format flags, `--dry-run` / `--preview` safe previews, and environment pre-flight diagnostics (`status` / `doctor`).

### 2. Ergonomic Terminal Standards & Multi-Provider Orchestration Implemented on `feature/cli-overhaul`
1. **Astral `uv`-Style Subcommands (Headless Speed):**
   * `process [all | <file>] [--dry-run] [--json]` (alias `run`): Processes queued `.txt`/`.md` files in `./in` or a targeted file.
   * `draft "<Goal or Title>" [--type <01|02|both>] [--preview]` (alias `add`): Generates Type `01` (User Story + GWT), Type `02` (Schedule Item), or `both` without blocking stdin.
   * `status` (alias `doctor`): Renders a crisp, color-coded Unicode table of WSL2/Windows resolved paths, queued `./in` count, export state, Gemini API key status, and AI Provider Matrix.
   * `config [--json <on|off>] [--in <path>] [--out <path>] [--theme ...] [--provider ...] [--verbosity <min|bal|det>]`: Non-interactively updates persisted workspace settings in `smart-backlog-assistant/settings.json` (including `defaultVerbosity`).
   * `models` & `version`: Inspects supported models for active provider (`gemini` or `copilot-sdk`) and build metadata.
2. **Gemini CLI / Agy Interactive REPL & Unified Wizard Orchestrator:**
   * Boxed workspace status header (`In: ./in | Out: ./out | Export: .md (JSON: ON/OFF)`) + provider/live/verbosity/theme telemetry bar.
   * Unified Main Menu `[0-5]` starting with `[1]` / `w` **Wizard Orchestrator** (`wizard > `), compact aligned options (`descWidth = 36`), quick shortcuts (`[w/d/p/v/s/c/?/q]`), universal `[0/b/back]` and `[q/quit]` navigation, `/slash` commands (`/wizard`, `/process`, `/draft`, `/preview`, `/copy`, `/verbosity`, `/settings`, `/status`, `/config`, `/provider`, `/models`, `/theme`, `/json`, `/live`, `/help`, `/clear`, `/exit`), and `@filename` context mentions.
   * Wizard Orchestrator submenu (`[0-6]`) offers ALL capabilities in one hub: `[1]` Draft Goal / Title, `[2]` Process Input Files (`all`, `single` via `ProcessSingleFileInWizard`, or `dry`), `[3]` Preview, Refine & Copy saved `.md` (`OpenSavedMarkdownInWizardReview` using `MarkdownOutcomeRenderer.ReconstructOutcomeFromMarkdown`), `[4]` Quick Copy Last Outcome, `[5]` Workspace & Settings, `[6]` Status & AI Diagnostics, plus `[E]` promotion directly from `[4]` Preview & Copy into Wizard Review.
   * Settings submenu (`[1..9]`) with a compact 3-line summary header (`Paths`, `Active`, `Config`), `[3]` full Runtime & AI Diagnostics, `[4]` CLI Theme (`agy`, `uv`, `kubectl`), `[7]` View `settings.json`, `[8]` Select AI Provider, and `[9]` Default Outcome Verbosity (`Minimalistic <=25w`, `Balanced <=57w`, `Detailed <=95w`) — now covered by consolidated `Settings [1..8]` and `[1] AI Providers Management` ([Issue #79](https://github.com/aleon1220/fde-sharp-backlog/issues/79); legacy entries archived in [archive.md](../archive.md)).
3. **`GitHub.Copilot.SDK` Multi-Provider Orchestration (`AiProviderOrchestrator`):**
   * Preserves `GoogleGemini` REST, `ManualPrompt`, `AzureOpenAi`, and `AnthropicClaude` zero-regression pipelines while adding `GitHubCopilot` (`GitHub.Copilot.SDK` `1.0.34`) native session routing and BYOK provider support.
4. **Simplified CLI Menu Framing & Verification Checks (`feature/simpler-format-cli-tui` · [Issue #11](https://github.com/aleon1220/fde-sharp-backlog/issues/11)):**
   * **User Value**: Scannability at a glance (compact 76-col rows + 3-line Settings summary instead of an 18-line diagnostic dump), fewer keystrokes (`w`/`/wizard` direct entry, `d/p/v/s/c/?/q`), and consistent `[b]ack`/`[q]uit` across all submenus and themed `[Key]` badges in `[4/5 Review Decision]` (now streamlined into simplified `Outcome` tables + 3 primary choices and `[3] More options` under Tweaks 1.5 [Issue #77](https://github.com/aleon1220/fde-sharp-backlog/issues/77); legacy flat list archived in [archive.md](../archive.md)).
   * **Clear Success Criteria**: Verified via `CliMenuRunnerTests` covering main menu quick shortcuts, unified Wizard Orchestrator all-options hub, saved `.md` reconstruction/refinement, universal back/quit across submenus, and compact Settings header.
5. **Interactive Output Selector, Clean Text Extraction, & Cross-Platform OSC 52 Clipboard ([Issue #12](https://github.com/aleon1220/fde-sharp-backlog/issues/12)):**
   * **Interactive Selection (`InteractiveSelector`):** Live TTY arrow-key (`↑`/`↓`/type-to-filter/`Enter`/`Esc`) picker with line-based fuzzy filtering fallback for redirected/test streams across saved `.md` files and output formats/fields (`simple`, `raw`, `md`, `clean`, `title`, `story`, `desc`, `ac`, `alt1..alt3`).
   * **Clean `stdout` / `stderr` Pipeline Separation:** `backlog preview --select` routes interactive prompts and clipboard feedback to `stderr`, emits only the selected clean text to `stdout`, and exits gracefully with an actionable hint under `--non-interactive` or EOF streams.
   * **Cross-Platform Clipboard + OSC 52 Fallback (`OsClipboardService`):** Uses native utilities first and falls back to ANSI OSC 52 (`\e]52;c;<base64>\a` or `tmux` DCS passthrough) on compatible terminals.
6. **Simpler `Type01` & `Type02` CLI/TUI Output Format & Unified Review Hub ([Issue #8](https://github.com/aleon1220/fde-sharp-backlog/issues/8)):**
   * **Crisp Live vs. Saved Parity (`JiraBacklogFormatter`, `AiUserStoryWorkItemFlow`):** `Type01` (`complete`) persists `Title`, `User Story`, concise `Description` (verbosity-aware: `Minimalistic <= 25w`, `Balanced <= 57w`, `Detailed <= 95w` with `*` bullets), `Acceptance Criteria (Given / When / Then)`, and `Alternatives`; `Type02` (`schedule`) stays strictly focused on `Title`, concise `Description`, and `Alternatives` without injecting `User Story` or `GWT` rows.
   * **Scannable Terminal Table (`MarkdownOutcomeRenderer`):** Strips raw `# [Jira - ...]`, `### `, and `**` syntax clutter from terminal display cells while preserving full Markdown in saved `.md` files and `md` clipboard exports, supports `[N]` Simple Unformatted Copy (`Title / --- / Description`), highlights semantic badges, and reconstructs saved `.md` outcomes (`ReconstructOutcomeFromMarkdown`) for Wizard re-refinement.
   * **Quiet-by-Default Pipeline Chrome (`AiUserStoryWorkItemFlow`):** Emits compact `uv`-style step completion lines (`✓ Collected`, `✓ Expanded`, `✓ Generated`) before the outcome table, with `--verbose` (`/verbose`) available for deep runtime diagnostics.
7. **Pre-Production NuGet Restore Hardening & UAT Determinism ([Issue #57](https://github.com/aleon1220/fde-sharp-backlog/issues/57) · Child of [Issue #6](https://github.com/aleon1220/fde-sharp-backlog/issues/6)):**
   * **Source Isolation & Lockfiles:** [`nuget.config`](../../nuget.config) clears machine-level package/disabled source drift and pins `nuget.org` (`protocolVersion="3"`), while [`Directory.Build.props`](../../Directory.Build.props) + committed `packages.lock.json` enforce deterministic `--locked-mode` restores across CI, containers, and UAT workstations.
   * **Caching Proxies, Fallback Feeds & Token-Scoped Auth:** [`scripts/restore-nuget.sh`](../../scripts/restore-nuget.sh), [`scripts/restore-nuget.ps1`](../../scripts/restore-nuget.ps1), and [`.github/workflows/preprod-nuget-uat.yml`](../../.github/workflows/preprod-nuget-uat.yml) support `NUGET_PROXY_FEED_URL` / `NUGET_PROXY_ONLY`, local fallback directories (`NUGET_FALLBACK_FEED_DIR`, `NUGET_FALLBACK_PACKAGES_DIR`, `.nuget/fallback`), `NUGET_ENABLE_ENHANCED_HTTP_RETRY=true` exponential backoff retries, and ephemeral `NUGET_AUTH_TOKEN` / `VSS_NUGET_ACCESSTOKEN` / OIDC auth (masked by [`SecretRedactor`](../../src/SmartBacklogAssistant/Services/SecretRedactor.cs)).
8. **Versioned Tested GitHub Binary Releases ([Issue #59](https://github.com/aleon1220/fde-sharp-backlog/issues/59) · Milestone #1 `release-fde-version`):**
   * **Self-Contained Single-File & Embedded Prompts:** [`SmartBacklogAssistant.csproj`](../../src/SmartBacklogAssistant/SmartBacklogAssistant.csproj) and [`PromptTemplateService`](../../src/SmartBacklogAssistant/Services/PromptTemplateService.cs) bundle `prompts/*.md` inside the binary for standalone execution outside a git checkout, with `(bundled in binary)` diagnostics in [`WorkspaceDiagnosticService`](../../src/SmartBacklogAssistant/Services/WorkspaceDiagnosticService.cs).
   * **Green-Gated Release Pipeline & Checksums:** [`.github/workflows/release-binaries.yml`](../../.github/workflows/release-binaries.yml), [`scripts/package-release.sh`](../../scripts/package-release.sh), and [`scripts/package-release.ps1`](../../scripts/package-release.ps1) publish `linux-x64`, `win-x64`, and `osx-arm64` archives alongside `SHA256SUMS.txt` and build provenance attestations (`actions/attest-build-provenance@v2`) only after full test and out-of-repo smoke verification pass green, documented in [`install-binary.md`](../getting-started/install-binary.md).
9. **GitHub Project V2 Control Plane & Automated Lifecycle Sync ([Issue #50](https://github.com/aleon1220/fde-sharp-backlog/issues/50) · Milestone #1 `release-fde-version`):**
   * **Taxonomy & Saved Views ([`.github/project-v2-schema.json`](../../.github/project-v2-schema.json), [`GitHubProjectSyncService`](../../src/SmartBacklogAssistant/Services/GitHubProjectSyncService.cs)):** Standardizes custom fields (`Priority` `P0`–`P3`, `Backlog Type` `Type01: Complete` / `Type02: Schedule` / `Baseline/Audit`, `Area` `CLI/TUI` / `AI Providers` / `SRE/DevOps` / `Prompt Library` / `Docs/GitHub`, `Target Milestone` `M1`–`M5`, `Effort` `XS`–`L`, `Sprint`) and 4 saved views (**Active Sprint Board**, **M1 Release & UAT Gate**, **M2 Priority Triage**, **v2.0 Roadmap**).
   * **Automated Actions Workflow & Bootstrap ([`.github/workflows/project-sync.yml`](../../.github/workflows/project-sync.yml), [`scripts/setup-github-project.sh`](../../scripts/setup-github-project.sh), [`scripts/setup-github-project.ps1`](../../scripts/setup-github-project.ps1)):** Enrolls issues/PRs via `actions/add-to-project@v1.0.2` and GraphQL, populates inferred metadata, and transitions linked issues (`Closes #<n>`) across `Todo` -> `In Progress` -> `In Review` -> `Done`.
10. **Multi-Provider API Key Management in Workspace & Settings ([Issue #64](https://github.com/aleon1220/fde-sharp-backlog/issues/64)):**
    * **Masked Entry, Format Validation & Live Verification ([`ApiKeyManagementService`](../../src/SmartBacklogAssistant/Services/ApiKeyManagementService.cs), [`SessionEnvironmentStore`](../../src/SmartBacklogAssistant/Services/SessionEnvironmentStore.cs)):** Supports all 5 API-key providers (`gemini`, `openai`, `azure`, `claude`, `copilot-sdk`) with `*` TTY keystroke masking, placeholder/prefix mismatch detection before save, optional live endpoint verification with `SecretRedactor` diagnostics, and session vs optional Windows OS User environment storage (never writing secrets to `settings.json`).
    * **Interactive `[K]`, `/keys` REPL & Headless `backlog keys` ([`CliMenuRunner`](../../src/SmartBacklogAssistant/Workflow/CliMenuRunner.cs), [`Program`](../../src/SmartBacklogAssistant/Program.cs)):** Immediate readiness reflection across `status`, `models` (including live Azure & Anthropic model discovery), `draft`, and `process`, plus instant removal on `clear`.
11. **Linux Dogfood Markdown Optimization & Verification ([Issue #69](https://github.com/aleon1220/fde-sharp-backlog/issues/69) · Milestone #1 `release-fde-version`):**
    * **Scannable Bullets & Fenced `bash` Blocks:** Eliminated dense single-line prose across `docs/{getting-started,usage,configuration,operations}/` and paired every workflow with runnable Linux `bash` blocks (`backlog` binary and `dotnet run` parity).
    * **Native Linux Workspace, Clipboard & Dogfood Checklist:** Documented `SBA_WORKSPACE_ROOT`, `SBA_OSC52=1` / `wl-copy` / `xclip` / `xsel`, `stderr` NDJSON capture, and rootless Podman `:Z` mounts, verified end-to-end against both the standalone `linux-x64` release binary and `.NET 10` source build.
12. **Tweaks 1.5 Milestone — Grok Provider, Consistent Artifact Naming & Provider Badges (Milestone #5):**
    * **First-Class xAI Grok Provider ([#71](https://github.com/aleon1220/fde-sharp-backlog/issues/71)):** Added `AiProviderType.XaiGrok` (`--provider grok`, `XAI_API_KEY` / `GROK_API_KEY`, default `https://api.x.ai/v1`, flagship `grok-4.7`) with `xai-` key syntax validation, `SecretRedactor` masking, `ModelCatalogService` recommendations, and CLI/TUI selection cleanly reusing [`OpenAiGatewayClient`](../../src/SmartBacklogAssistant/Services/OpenAiGatewayClient.cs).
    * **Consistent Output Artifact Naming ([#72](https://github.com/aleon1220/fde-sharp-backlog/issues/72)):** Standardized `./out` persistence in [`WorkspacePathService`](../../src/SmartBacklogAssistant/Services/WorkspacePathService.cs) and [`AiUserStoryWorkItemFlow`](../../src/SmartBacklogAssistant/Workflow/AiUserStoryWorkItemFlow.cs) to `yyyy-MM-dd_HHmm-<concise-name>-goal.md` (with automatic non-colliding disambiguation on `--type both` and legacy formats documented in [`archive.md`](../archive.md)).
    * **Official SVG & CLI Provider Badges ([#73](https://github.com/aleon1220/fde-sharp-backlog/issues/73)):** Bundled accessible official SVGs under `assets/badges/` with MIT/trademark attribution in [`LICENSES.md`](../../assets/badges/LICENSES.md) alongside ANSI-colored Unicode and plain ASCII fallback CLI badges via [`ProviderBadgeService`](../../src/SmartBacklogAssistant/Services/ProviderBadgeService.cs).
    * **xAI Grok Responses API Default, Key Normalization & Diagnostics ([#74](https://github.com/aleon1220/fde-sharp-backlog/issues/74)):** Defaulted `XaiGrok` to `/v1/responses` (preserving `--wire-api chat`), normalized quotes/`Bearer ` key wrappers, added `xAI Grok API` log events and `console.x.ai` error hints, and added preflight cross-provider key validation in [`AiProviderOrchestrator`](../../src/SmartBacklogAssistant/Services/AiProviderOrchestrator.cs).
    * **CLI `agy` Dual-Horizontal-Line Framing ([#75](https://github.com/aleon1220/fde-sharp-backlog/issues/75)):** Added width-aware `─` (ASCII `-` fallback) dual-rule section and prompt framing helpers in [`ConsoleColorWriter`](../../src/SmartBacklogAssistant/Services/ConsoleColorWriter.cs).
    * **REPL Input Responsiveness, Frame Batching & Offline `/models` ([#76](https://github.com/aleon1220/fde-sharp-backlog/issues/76)):** Eliminated per-keystroke DSR cursor round-trips in [`InteractiveSelector`](../../src/SmartBacklogAssistant/Services/InteractiveSelector.cs), added `BeginBatch` frame batching and rule clamping in [`ConsoleColorWriter`](../../src/SmartBacklogAssistant/Services/ConsoleColorWriter.cs), and made Gemini `/models` non-blocking offline.
    * **Simplified Outcome Table & `[4/5 Review Decision]` Menu ([#77](https://github.com/aleon1220/fde-sharp-backlog/issues/77)):** Streamlined outcome headers in [`MarkdownOutcomeRenderer`](../../src/SmartBacklogAssistant/Services/MarkdownOutcomeRenderer.cs) and reorganized `[4/5 Review Decision]` around primary copy actions plus `[3] More options` in [`CliMenuRunner`](../../src/SmartBacklogAssistant/Workflow/CliMenuRunner.cs).
    * **Untracked `settings.json`, JSON Schema & Template ([#78](https://github.com/aleon1220/fde-sharp-backlog/issues/78)):** Excluded workspace `settings.json` in [`.gitignore`](../../.gitignore) while preserving `!.vscode/settings.json` and added [`schemas/settings.schema.json`](../../schemas/settings.schema.json) plus [`schemas/settings.example.json`](../../schemas/settings.example.json).
    * **Per-Test Runner Reporting (Superseded by Grouped Summary below):** Added [`scripts/test.sh`](../../scripts/test.sh) and [`scripts/test.ps1`](../../scripts/test.ps1) printing every test title alongside `[PASS]` / `[FAIL]` status and duration (legacy default behavior recorded in [`archive.md`](../archive.md)).
    * **Unified AI Providers Management & OpenAI Direct/Custom Gateway ([#79](https://github.com/aleon1220/fde-sharp-backlog/issues/79)):** Consolidated `Workspace & Settings` AI options (`Select AI Provider`, `Toggle Live AI API`, and `[K] Manage AI Provider API Keys`, now archived in [`archive.md`](../archive.md)) into `Workspace & Settings [1..8] -> [1] AI Providers Management` (`/providers`) housing `[1] Select AI`, `[2] Manage AI Provider API Keys`, `[3] Select Model`, `[4] OpenAI Endpoint & Gateway API` (explicit OpenAI Direct `https://api.openai.com/v1` default vs. pasted custom URLs such as `https://openai.vocareum.com/v1`), `[5] Toggle Live AI API`, and `[6] Verify All Configured Keys`, with inline custom-gateway recovery for non-`sk-` proxy tokens.
    * **Seamless Step 5 Wizard Completion Flow ([#80](https://github.com/aleon1220/fde-sharp-backlog/issues/80)):** Added `[4] Next: Complete & Save (Step 5/5)` (plus auto-focus transition after copy and `[N]` in `[3] More options`) on `[4/5 Review Decision]` leading into the framed `[5/5 Process Completion]` summary card (`[1]` Accept, Save & Finish default, `[2]` Complete Preview Only, `[3]` Copy Simple Text & Save, and `[0]` Back to `[4/5]`).
    * **Grouped Test Report Summary ([#81](https://github.com/aleon1220/fde-sharp-backlog/issues/81)):** Upgraded [`scripts/test.sh`](../../scripts/test.sh) and [`scripts/test.ps1`](../../scripts/test.ps1) with TRX-derived **Hybrid `Layer -> Class`** grouping (`Unit` / `Contract` / `Integration` subtotals + per-class pass/fail/skip/duration table), `--group-by <hybrid|layer|class|domain>`, `Failed Tests` error snippets, Top-5 slowest highlights, `--verbose`/`-Details` grouped breakdown, `--trx-file`, and `--markdown` / `$GITHUB_STEP_SUMMARY` export.
    * **Windows PowerShell Test & Script Hardening ([#83](https://github.com/aleon1220/fde-sharp-backlog/issues/83)):** Fixed Windows PowerShell 5.1 UTF-8 BOM-less `0x94` quote-termination and mojibake hazards across `scripts/*.ps1` (enforcing pure 7-bit ASCII scripts + BOM-free UTF-8 exports), switched [`scripts/test.ps1`](../../scripts/test.ps1) from full XML DOM + nested `Group-Object`/`Where-Object` pipelines to streaming `XmlReader` + single-pass dictionary aggregation + batched `StringBuilder` output, and added `-Filter`, `-NoBuild`, `InvariantCulture` duration parsing, and explicit `@dotnetArgArray` splatting.
    * **Workflow Naming Alignment ([#82](https://github.com/aleon1220/fde-sharp-backlog/issues/82)):** Refactored `AsIsV1Workflow` to [`AiUserStoryWorkItemFlow`](../../src/SmartBacklogAssistant/Workflow/AiUserStoryWorkItemFlow.cs) (`AiUserStoryWorkItemFlowTests` integration suite) and `prompts/as-is-v1-prompt.md` to [`prompts/ai-user-story-work-item-prompt.md`](../../prompts/ai-user-story-work-item-prompt.md) across prompts, containers, Kubernetes manifests, scripts, tests, and docs, while preserving a silent backward-compatibility alias for `--prompt prompts/as-is-v1-prompt.md` in [`PromptTemplateService`](../../src/SmartBacklogAssistant/Services/PromptTemplateService.cs) and archiving lineage in [`archive.md`](../archive.md).
    * **Linux API Key Storage in Memory (`SBA-124`):** Implemented [`LinuxUserMemoryKeyStore`](../../src/SmartBacklogAssistant/Services/LinuxUserMemoryKeyStore.cs) providing volatile AES-256-GCM encrypted `tmpfs` RAM persistence (`$XDG_RUNTIME_DIR` `0700` or `/dev/shm/sba-user-keyring-<uid>`) for `--scope user` across [`SessionEnvironmentStore`](../../src/SmartBacklogAssistant/Services/SessionEnvironmentStore.cs), [`GeminiSecretProvider`](../../src/SmartBacklogAssistant/Services/GeminiSecretProvider.cs), [`ApiKeyManagementService`](../../src/SmartBacklogAssistant/Services/ApiKeyManagementService.cs), [`CliMenuRunner`](../../src/SmartBacklogAssistant/Workflow/CliMenuRunner.cs), and [`Program`](../../src/SmartBacklogAssistant/Program.cs), with symlink rejection, UID + `/proc/sys/kernel/random/boot_id` binding, zero persistent disk fallback, and `SBA_LINUX_KEY_STORE=off` opt-out.
13. **Milestone #2 (`v1.1.0-core-capabilities-and-polish`) — CI & Developer Bootstrap ([Issue #31](https://github.com/aleon1220/fde-sharp-backlog/issues/31) · `SBA-105`):**
    * **GitHub Actions CI Workflow ([`.github/workflows/ci.yml`](../../.github/workflows/ci.yml)):** Runs on `push` (`main`, `feat/**`, `fix/**`), `pull_request` (`main`), and `workflow_dispatch` across `ubuntu-latest` and `windows-latest`, enforcing locked NuGet restore (`restore-nuget.{sh,ps1}`), Release `-p:TreatWarningsAsErrors=true` build, grouped test reporting (`test.{sh,ps1}` with `$GITHUB_STEP_SUMMARY`), bootstrap validation, and headless CLI smoke verification.
    * **Cross-Platform Developer Bootstrap ([`scripts/setup-dev-env.sh`](../../scripts/setup-dev-env.sh), [`scripts/setup-dev-env.ps1`](../../scripts/setup-dev-env.ps1)):** Pre-flight checks for `.NET 10 SDK` (`$HOME/.dotnet` aware), workspace initialization (`--init-workspace` / `-InitWorkspace`), strictly masked AI provider keys across env scopes, `copilot`/`gh` CLIs, container/WSL2/clipboard tooling, and optional `--verify-build` / `-VerifyBuild` end-to-end validation.
14. **Milestone #2 — Wave 2 Docs, Config Inspection & GitHub Hygiene ([#28](https://github.com/aleon1220/fde-sharp-backlog/issues/28), [#62](https://github.com/aleon1220/fde-sharp-backlog/issues/62), [#65](https://github.com/aleon1220/fde-sharp-backlog/issues/65), [#51](https://github.com/aleon1220/fde-sharp-backlog/issues/51)):**
    * **Metadata & Shortcut Parity ([#28](https://github.com/aleon1220/fde-sharp-backlog/issues/28)):** Synchronized default Gemini metadata (`gemini-3.8-flash` primary, `gemini-2.5-flash` fallback) and CLI/REPL help commands (`/verbose`, `/providers`, `/clear`, `--show`, `simple` copy target).
    * **Pretty-Printed Config Inspection ([#62](https://github.com/aleon1220/fde-sharp-backlog/issues/62)):** Updated `backlog config --show` and `/config --show` via [`CliSettingsService.WritePrettySettingsJson`](../../src/SmartBacklogAssistant/Services/CliSettingsService.cs) to output indented secret-free `settings.json` directly alongside diagnostics.
    * **Colorized Framed JSON ([#7](https://github.com/aleon1220/fde-sharp-backlog/issues/7), [#30](https://github.com/aleon1220/fde-sharp-backlog/issues/30)):** Added [`ConsoleColorWriter.WritePrettyJson`](../../src/SmartBacklogAssistant/Services/ConsoleColorWriter.cs) (lossless tokenizer, theme-aware key color, plain output when redirected) used by `[7] View settings.json`, `config --show`, `[3] Preview`, `/preview --json`, and `backlog preview --json`.
    * **Project V2 `M4` & `M5` Mapping ([#65](https://github.com/aleon1220/fde-sharp-backlog/issues/65)):** Extended `.github/project-v2-schema.json`, [`GitHubProjectSyncService`](../../src/SmartBacklogAssistant/Services/GitHubProjectSyncService.cs), and `scripts/setup-github-project.{sh,ps1}` to classify Milestone `#4` (`M4`, `v1.2.0`) and Milestone `#5` (`M5`, `Tweaks 1.5`).
    * **Issue Forms, PR Checklist & Baseline Hygiene ([#51](https://github.com/aleon1220/fde-sharp-backlog/issues/51)):** Added YAML intake forms in [`.github/ISSUE_TEMPLATE/`](../../.github/ISSUE_TEMPLATE/config.yml) (`type01-user-story.yml`, `type02-schedule-task.yml`, `bug-report.yml`, `uat-signoff.yml`) aligned with canonical `priority:*`, `area:*`, and `effort:*` labels, plus [`.github/PULL_REQUEST_TEMPLATE.md`](../../.github/PULL_REQUEST_TEMPLATE.md).
    * **Baseline Verification Matrix & Docs Parity ([#14](https://github.com/aleon1220/fde-sharp-backlog/issues/14)–[#24](https://github.com/aleon1220/fde-sharp-backlog/issues/24)):** Recorded the full 11-item `[Baseline 01/11]`–`[Baseline 11/11]` verification matrix and post-`Tweaks 1.5` / Wave 1–2 deltas in [`BACKLOG.md`](BACKLOG.md), audited all guides under `docs/` (`0` broken relative links), and verified baseline inventory coverage via [`GitHubProjectSyncContractTests`](../../tests/SmartBacklogAssistant.Tests/Unit/GitHubProjectSyncContractTests.cs).
15. **Milestone #2 — Wave 3 Ingestion Guardrails, Sanitization & Pre-Egress Secret Checks ([#45](https://github.com/aleon1220/fde-sharp-backlog/issues/45) · `SBA-130`):**
    * **Size Guardrails & Control Stripping ([`RawDataCollector`](../../src/SmartBacklogAssistant/Services/RawDataCollector.cs), [`InputSanitizer`](../../src/SmartBacklogAssistant/Services/InputSanitizer.cs)):** Bounds raw reads via `SBA_MAX_INPUT_BYTES` (`256 KB` default, UTF-8-safe truncation, `@mention` carry-over) and strips ANSI/VT escape sequences, C0/C1 controls, DEL, and Unicode bidi overrides across both inputs and live AI outputs.
    * **Prompt Fencing & Pre-Egress Scanning ([`PromptTemplateService`](../../src/SmartBacklogAssistant/Services/PromptTemplateService.cs), [`EgressSecretScanner`](../../src/SmartBacklogAssistant/Services/EgressSecretScanner.cs), [`AiUserStoryWorkItemFlow`](../../src/SmartBacklogAssistant/Workflow/AiUserStoryWorkItemFlow.cs)):** Wraps untrusted content in `<<<BEGIN UNTRUSTED INPUT DATA>>>` / `<<<END UNTRUSTED INPUT DATA>>>` delimiters (neutralizing spoofed markers and code fences) and scans outbound content for embedded credentials before any live provider call (`--strict-egress` fail-closed vs default warning vs `--allow-sensitive` override vs `--offline` local execution).
16. **Milestone #2 — Wave 3 Offline Goal Expansion Verbosity ([#29](https://github.com/aleon1220/fde-sharp-backlog/issues/29) · `SBA-131`):**
    * **Verbosity-Aware Offline Expansion ([`GoalExpansionSynthesizer`](../../src/SmartBacklogAssistant/Services/GoalExpansionSynthesizer.cs)):** `ExpandOffline` now accepts `OutcomeVerbosity` (`25` / `57` / `95` words), replacing the hardcoded 20-word `-d`/`--details` cap, and threads `options.Verbosity` through [`AiUserStoryWorkItemFlow`](../../src/SmartBacklogAssistant/Workflow/AiUserStoryWorkItemFlow.cs) and `AiModelOrchestrator.ParseGoalExpansionResponse`.
    * **Structured Details to Suggested Actions:** Bullets (`*`, `-`, `+`, `•`, `1.`) and semicolon/newline-separated clauses in `-d` become the `## Suggested Actions` checklist instead of generic placeholders; long prose keeps its words and the placeholder list shrinks to two items.
17. **Milestone #2 — Wave 3 JSON Preview Browsing & Collision-Safe Persistence ([#30](https://github.com/aleon1220/fde-sharp-backlog/issues/30) · `SBA-132`):**
    * **JSON Output Browsing, Paired Status Badges & Field Copy ([`Program`](../../src/SmartBacklogAssistant/Program.cs), [`CliMenuRunner`](../../src/SmartBacklogAssistant/Workflow/CliMenuRunner.cs), [`InteractiveSelector`](../../src/SmartBacklogAssistant/Services/InteractiveSelector.cs)):** Enabled `.json` inspection and copying in `preview`, `--select`, `/preview --json`, and `[3] Preview` with paired `[.md + .json]` status badges and structured Jira field extraction (`title`, `desc`, `story`, `ac`).
    * **Opt-In Canonical Latest Pointer ([`WorkspacePathService`](../../src/SmartBacklogAssistant/Services/WorkspacePathService.cs), [`AiUserStoryWorkItemFlow`](../../src/SmartBacklogAssistant/Workflow/AiUserStoryWorkItemFlow.cs), [`schemas/settings.schema.json`](../../schemas/settings.schema.json)):** Keeps sequential identical-slug artifacts collision-safe in `./out` while allowing `--latest-pointer [on|off]` (`canonicalLatestPointer`) to maintain canonical `jira-backlog-item.md` / `jira-backlog-item.json` pointers without overriding `"latest"` timestamp ordering.
18. **Milestone #4 — Wave 1 Multi-Provider Secret Hygiene, Error Redaction, K8s `SecretKeyRef` & `status --verify` ([#44](https://github.com/aleon1220/fde-sharp-backlog/issues/44) · `SBA-103`):**
    * **`.NET User Secrets` & Hardened K8s Secret Injection ([`DotNetUserSecretsReader`](../../src/SmartBacklogAssistant/Services/DotNetUserSecretsReader.cs), [`SessionEnvironmentStore`](../../src/SmartBacklogAssistant/Services/SessionEnvironmentStore.cs), [`k8s/smart-backlog-pod.yaml`](../../k8s/smart-backlog-pod.yaml)):** Added zero-dependency `<UserSecretsId>` `secrets.json` fallback (`SecretSource.UserSecrets`, `SBA_USER_SECRETS=off` opt-out) and replaced inline empty pod env vars with `valueFrom.secretKeyRef` (`smart-backlog-secrets`), paired with `dotnet user-secrets` / `op run` / `kubectl create secret` docs.
    * **End-to-End Redaction & `status --verify` ([`SecretRedactor`](../../src/SmartBacklogAssistant/Services/SecretRedactor.cs), [`TerminalUx`](../../src/SmartBacklogAssistant/Services/TerminalUx.cs), [`StderrLoggerFactory`](../../src/SmartBacklogAssistant/Services/StderrLoggerFactory.cs), [`WorkspaceDiagnosticService`](../../src/SmartBacklogAssistant/Services/WorkspaceDiagnosticService.cs)):** Scrubbed standalone `Bearer`/`Basic`/Azure headers, `hint` lines, REPL error/warning paths, nested `InnerException`s, and upstream HTTP errors; kept `backlog status` offline by default with `<1ms` key-format warnings while adding opt-in `backlog status --verify` / `doctor --verify` / `/status --verify`.
