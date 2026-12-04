# Archive — Deprecated Functionality

Historical reference for Smart Backlog Assistant features superseded by the **Tweaks 1.5** milestone (Issues #71–#83). Existing workflows and discovery inputs remain compatible; use the replacement features linked below for active development.

---

## Legacy Output Artifact Filenames

Superseded by standardized date-prefixed output naming (`yyyy-MM-dd_HHmm-<concise-name>-goal.md`) implemented in [workspace.md](configuration/workspace.md) and [cli.md](usage/cli.md).

* **Legacy `jira-backlog-item.md` / `jira-backlog-item.json`:** Older releases overwrote a single canonical `jira-backlog-item.md` (and `.json` with `--json on`) on every run inside `./out`.
* **Legacy `type01-<slug>.md` / `type02-<slug>.md`:** Older releases wrote secondary type-prefixed slugs alongside `jira-backlog-item.md` without timestamps or concise length bounds.
* **Current Replacement (`yyyy-MM-dd_HHmm-<concise-name>-goal.md`):** New saves inside `./out` use date/time stamps (`yyyy-MM-dd_HHmm`), a concise <=5-word kebab-case slug, and `-goal.md` (disambiguated cleanly when `--type both` runs within the same minute) so artifacts sort chronologically and never silently overwrite prior runs.
* **Preview Backward Compatibility:** Existing legacy `.md` files already on disk can still be inspected explicitly via `backlog preview <filename>`.

```bash
# Legacy outputs previously written in ./out (no longer generated):
#   ./out/jira-backlog-item.md
#   ./out/type01-<slug>.md
#   ./out/type02-<slug>.md

# Current standardized output format in ./out:
backlog draft "Add OAuth2 PKCE Login" --offline --non-interactive
# Writes e.g.: ./out/2026-12-01_1430-add-oauth2-pkce-login-goal.md

# Preview either the newest standardized artifact or an older legacy file:
backlog preview latest
backlog preview jira-backlog-item.md
```

---

## Legacy Gemini-Only Provider & Pre-Grok Defaults

Superseded by first-class multi-provider orchestration (including xAI Grok and CLI/SVG provider badges) documented in [providers.md](configuration/providers.md) and [logging-and-secrets.md](configuration/logging-and-secrets.md).

* **Legacy Gemini-Only Invocation:** Earlier V1 workflows assumed `GEMINI_API_KEY` (`AIza...`) as the sole direct REST gateway and treated alternative providers as experimental/mock fallbacks only.
* **Legacy 5-Provider Key Manager (`[1-5]`):** Prior API key management covered 5 providers (`gemini`, `openai`, `azure`, `claude`, `copilot-sdk`) before adding `grok` (`[6]`, `XAI_API_KEY` / `GROK_API_KEY`, default `https://api.x.ai/v1`, flagship `grok-4.7`) and shifting Interactive TUI `Manual Prompt` to `[7]`.
* **Unbadged Provider Headers:** Earlier CLI status tables and TUI menus rendered plain provider code strings without official SVG badge assets (`assets/badges/`) or ANSI/ASCII terminal badges (`[Gemini]`, `[Grok]`, `[OpenAI]`, `[Copilot]`, `[Azure]`, `[Claude]`, `[Manual]`).

```bash
# Current multi-provider setup including xAI Grok & CLI badges:
backlog keys set grok --api-key xai-... --verify
backlog config --provider grok --model grok-4.7
backlog status
```

---

## Legacy Flat `[4/5 Review Decision]` Menu & Verbose REPL Outcome Header

Superseded by the simplified `Outcome (<stage/type>)` interactive table header, `[4/5 Review Decision]` (`[1-4]`, Issue #77 + #80), and `[5/5 Process Completion]` (`[1-3, 0]`, Issue #80) documented in [interactive-repl.md](usage/interactive-repl.md).

* **Legacy Flat 10+ Option `[4/5 Review Decision]` List & Step 4 Dead-End:** Earlier wizard builds listed `[1-3]` alternatives, `[A]` Accept & Save, `[N]` Copy Simple Text, `[M]` Copy Markdown, `[W]` Copy Raw Text, `[S]` Select & Copy field, `[V]` Verbosity, `[R]` Refine, `[T]` Switch format, `[P]` Preview only, and `[C]` Cancel in one flat list, and Issue #77's initial 3-option Step 4 hid saving/completion inside `[3] More options` without an explicit `[5/5 Process Completion]` screen.
* **Legacy Interactive Table Chrome:** Earlier REPL previews always printed `"Smart Backlog Assistant — Markdown Outcome"`, the provider badge subtitle, `"Section | Markdown Content"`, an extra `Stage / Type` row, and a premature `[Preview / Dry Run]` footer right before `[4/5 Review Decision]`.
* **Current Replacement:** `[4/5 Review Decision]` highlights `[1]` Copy full outcome from table (Simple Text), `[2]` Select & Copy a field, `[3]` More options (also housing `[N]` Next: Step 5/5 and power-user shortcuts `[A/1-3/M/W/V/R/T/P/C]`), and `[4]` Next: Complete & Save (Step 5/5) — auto-focused (`recommended next`) after copying — transitioning cleanly to the framed `[5/5 Process Completion]` card (`[1]` Accept, Save & Finish default, `[2]` Complete Preview Only, `[3]` Copy Simple Text & Save, `[0]` Back to `[4/5]`).

```bash
# Interactive REPL: simplified outcome + [4/5 Review Decision] -> [5/5 Process Completion]
backlog menu --offline
# Inside REPL: [1] Orchestrator -> [1] Draft -> [1] Copy -> Enter ([4] Step 5/5) -> [1] Accept, Save & Finish
```

---

## Legacy Full-Redraw REPL Loop & Blocking `/models` Prompt

Superseded by single-write batched frame output and zero-DSR differential prompt/selection updates plus non-blocking `/models` fallback (Issue #76) documented in [interactive-repl.md](usage/interactive-repl.md).

* **Legacy Unbatched Full-Menu Keystroke Redraw:** Prior interactive menu prompts queried `Console.GetCursorPosition()` (`\x1b[6n` DSR) twice per keypress and rewrote all menu rows and rules token-by-token on every typed character.
* **Legacy Blocking Gemini `/models` Prompt:** Running `/models` with Gemini selected while `--offline` or unconfigured previously prompted stdin interactively for an API key instead of showing curated recommendations.
* **Current Replacement:** Differential row/prompt updates skip per-keystroke DSRs, fit horizontal rules to terminal width (`<= 78–104` cols), support `Left`/`Right`/`Home`/`End`/`Delete`/`Ctrl+U`/`Ctrl+K` inline editing, and print curated Gemini recommendations cleanly when offline or unconfigured.

```bash
# Non-blocking offline model discovery inside headless CLI or REPL (/models):
backlog models --provider gemini --offline
```

---

## Legacy Split Settings AI Menu Entries (`[1]` Provider, `[2]` Live AI, `[K]` Keys)

Superseded by the unified **AI Providers Management** control plane (`Workspace & Settings -> [1] AI Providers Management`) and explicit OpenAI Direct vs. Custom Gateway configuration ([Issue #79](https://github.com/aleon1220/fde-sharp-backlog/issues/79)) documented in [interactive-repl.md](usage/interactive-repl.md) and [providers.md](configuration/providers.md).

* **Legacy Fragmented Settings Entries (`[1..9, K]`):** Earlier Settings menus split `[1]` Select AI Provider, `[2]` Toggle Live AI API, `[9]` Select Log Level, and `[K]` Manage AI Provider API Keys across top-level `Workspace & Settings`, requiring multiple hops when entering custom OpenAI gateway URLs before API keys.
* **Current Replacement (`Workspace & Settings [1..8]`):** `Workspace & Settings` now groups all AI controls under **`[1] AI Providers Management`** (`[1] Select AI`, `[2] Manage AI Provider API Keys`, `[3] Select Model`, `[4] OpenAI Endpoint & Gateway API` with OpenAI Direct `https://api.openai.com/v1` default vs. pasted custom URLs such as `https://openai.vocareum.com/v1`, `[5] Toggle Live AI API`, and `[6] Verify All Configured Keys`), streamlining Settings to `[1..8]` while keeping `/providers`, `/provider`, `/keys`, `/models`, and `/live` slash commands working directly.

```bash
# Direct REPL access to the unified AI Providers hub or OpenAI custom gateway setup:
# In REPL: /providers   (or [4] Workspace & Settings -> [1] AI Providers Management)
backlog config --provider openai --gateway-url https://openai.vocareum.com/v1 --wire-api chat
```

---

## Legacy Flat Test Runner Output (`scripts/test.sh` / `scripts/test.ps1`)

Superseded by the TRX-derived **Grouped Test Summary** report ([Issue #81](https://github.com/aleon1220/fde-sharp-backlog/issues/81)) documented in [build-from-source.md](getting-started/build-from-source.md).

* **Legacy Flat Alphabetical Breakdown:** Earlier versions of `scripts/test.sh` and `scripts/test.ps1` printed every single test case title (`468+` flat lines) on every default run followed by a single total footer (`Passed / Failed / Skipped / Total`), burying suite totals, failure reasons, and slowest tests in scrollback.
* **Current Replacement:** Both scripts now render an aligned **Grouped Summary** (`hybrid` `Unit` / `Contract` / `Integration` -> `Class` by default, plus `layer`, `class`, and `domain` views), a `Failed Tests` diagnostic callout, Top 5 slowest tests, and optional `--markdown` / `$GITHUB_STEP_SUMMARY` output, while preserving full grouped per-test lines behind `--verbose` (`-Details` / `-Verbose` on Windows).

```bash
# Default concise grouped summary vs. grouped per-test breakdown:
./scripts/test.sh -c Release
./scripts/test.sh -c Release --group-by hybrid --verbose
```

---

## Legacy `AsIsV1Workflow` & `prompts/as-is-v1-prompt.md` Naming

Superseded by **`AiUserStoryWorkItemFlow`** ([`AiUserStoryWorkItemFlow.cs`](../src/SmartBacklogAssistant/Workflow/AiUserStoryWorkItemFlow.cs)) and [`prompts/ai-user-story-work-item-prompt.md`](../prompts/ai-user-story-work-item-prompt.md) ([Issue #82](https://github.com/aleon1220/fde-sharp-backlog/issues/82)).

* **Legacy Identifiers:** Earlier milestones referred to the core workflow class as `AsIsV1Workflow`, its integration suite as `AsIsV1WorkflowTests`, and the default prompt template as `prompts/as-is-v1-prompt.md` (with `# As-Is v1` headers across `prompts/*.md`, `Containerfile`, and `k8s/smart-backlog-pod.yaml`).
* **Current Replacement & Compatibility:** Code, containers, Kubernetes manifests, tests, and active docs now use **`AiUserStoryWorkItemFlow`** and **`prompts/ai-user-story-work-item-prompt.md`**, while [`PromptTemplateService`](../src/SmartBacklogAssistant/Services/PromptTemplateService.cs) preserves a silent backward-compatibility alias for `--prompt prompts/as-is-v1-prompt.md`.

```bash
# Preferred naming vs. supported legacy --prompt alias:
backlog process samples/raw-notes.txt --prompt prompts/ai-user-story-work-item-prompt.md --dry-run --offline
backlog process samples/raw-notes.txt --prompt prompts/as-is-v1-prompt.md --dry-run --offline
```

---

## Legacy Export-Only POSIX `--scope user` API Key Handling

Superseded by encrypted **Linux User Memory** (`tmpfs` RAM) parity in [`LinuxUserMemoryKeyStore`](../src/SmartBacklogAssistant/Services/LinuxUserMemoryKeyStore.cs) and [`logging-and-secrets.md`](configuration/logging-and-secrets.md).

* **Legacy Linux Behavior:** Prior versions treated `--scope user` on Linux as a session-only write (`OS User registry persistence is Windows-only`) that forced manual `export <ENV_VAR>="..."` additions to `~/.bashrc` or `~/.zshrc` to survive across CLI runs.
* **Current Replacement:** On Linux, `--scope user` now automatically persists keys in per-UID `0700`/`0600` AES-256-GCM encrypted `tmpfs` RAM (`$XDG_RUNTIME_DIR` or `/dev/shm`), bound to current UID and `/proc/sys/kernel/random/boot_id` with zero persistent disk writes (`SBA_LINUX_KEY_STORE=off` restores the legacy export-only hint mode if desired).

```bash
# Persist across Linux CLI runs in encrypted tmpfs RAM vs. explicit opt-out:
backlog keys set openai --scope user
SBA_LINUX_KEY_STORE=off backlog keys set openai --scope user
```

---

See also: [docs/README.md](README.md) · [workspace.md](configuration/workspace.md) · [providers.md](configuration/providers.md) · [cli.md](usage/cli.md) · [interactive-repl.md](usage/interactive-repl.md) · [logging-and-secrets.md](configuration/logging-and-secrets.md)
