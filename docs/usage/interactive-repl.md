# Interactive REPL & Menu (Gemini CLI / Agy Style)

Use the zero-argument interactive terminal interface, keyboard shortcuts, `/slash` commands, and `@filename` context mentions.

## Launching the Interactive REPL on Linux

* **Zero-Argument Startup:** Run `backlog` (or `dotnet run --project src/SmartBacklogAssistant`) with no arguments to open the `agy`-styled REPL workspace banner (framed by dual horizontal `─` rules with `-` ASCII fallback), interactive prompt (`backlog > `), and scannable two-horizontal-line emphasized headers and output blocks. When passing flags such as `--offline` or `--log-level`, include the `menu` subcommand (`backlog menu --offline`).
* **Navigation Modes:** Use arrow keys (`↑`/`↓` + `Enter`) on interactive TTYs, numeric keys (`[0-4]`), single-key shortcuts (`[w/g/d/p/v/s/c/?/q]`), `/slash` commands, or `@filename` context mentions.

```bash
export SBA_WORKSPACE_ROOT="$HOME/workspace"
export SBA_OSC52=1

# Launch interactive REPL (zero-arg default, or with flags via 'menu')
backlog
backlog menu --offline --log-level debug --log-format json 2> sba-repl.jsonl
# dotnet run --project src/SmartBacklogAssistant -- menu --offline
```

## Main Menu Structure & Shortcuts (`[0-4]`)

* **`[1]` / `w` — Backlog Assisted Orchestrator (`/wizard`, `/orchestrator`, `/bao`):**
  * Unified end-to-end hub (`orchestrator > `) for drafting from Goals/Titles, processing `./in` files, and previewing or refining workspace artifacts.
  * Supports one-key clipboard copy across all formats and fields (`simple`, `clean`, `raw`, `md`, `title`, `story`, `desc`, `ac`, `alt1..alt3`).
  * Includes direct access to workspace settings and live runtime diagnostics.
* **`[2]` / `g` — Create / Generate Backlog (`/generate`):**
  * **`[1]` / `d` Draft from Goal / Title:** Draft `Type01` (`complete`), `Type02` (`schedule`), or `Both` with selectable verbosity (`Minimalistic <=25w`, `Balanced <=57w`, `Detailed <=95w`).
  * **`[2]` / `p` Process Input Files:** Run `./in` batch processing, single-file review, dry-run preview, or **`[4]` Multi-Story Extract (`P0`–`P3` Review)** to accept, re-type (`Type01`/`Type02`), or skip individual stories before collision-safe saving.
  * **`[3]` Dry Run / Scan Workspace:** Validate queued `./in` files without writing artifacts.
* **`[3]` / `v` — Preview (`/preview`):**
  * Browse active in-memory session drafts (`[session]`), saved Markdown outcomes (`./out/*.md`), JSON exports (`./out/*.json`) with paired `[.md + .json]` / `[.md only]` / `[.json only]` status badges, and raw input notes (`./in/*.txt`, `./in/*.md`).
  * Filter items with live fuzzy search, inspect JSON exports (with one-key raw JSON copy `[1]` or structured Jira field extraction `[2]`), copy via native Linux utilities or ANSI **OSC 52**, or press `[E]` to open a saved item in the Assisted Orchestrator for refinement.
* **`[4]` / `s` — Workspace & Settings (`/settings`):**
  * Displays theme-colored highlight selection (`agy` Cyan, `uv` Green, `kubectl` DarkCyan), provider badges (`[Gemini]`, `[Grok]`, `[OpenAI]`, `[Copilot]`, `[Azure]`, `[Claude]`, `[Manual]`), and live status badges (`provider • model`, verbosity, JSON, theme, log level, configured key count).
  * **`[1]` AI Providers Management (`/providers`):** Consolidated control plane (replacing legacy split `[1]` Provider / `[2]` Live AI / `[K]` Key Manager entries archived in [archive.md](../archive.md)) housing:
    * **`[1]` Select AI:** Choose `[1]` `gemini`, `[2]` `copilot-sdk`, `[3]` `openai` (**OpenAI Direct** `https://api.openai.com/v1` default or custom gateway URL), `[4]` `azure`, `[5]` `claude`, `[6]` `grok` (xAI Grok API), or `[7]` `manual`, plus `[M]` Model, `[G]` Gateway URL, and `[K]` Keys.
    * **`[2]` Manage AI Provider API Keys (`/keys`):** Enter keys with `*` keystroke masking, run offline syntax/prefix validation (with inline custom gateway prompt if pasting non-`sk-` proxy tokens such as Vocareum), live endpoint verification, configure OpenAI/Azure endpoints, choose active session vs. user scope (Windows User Env or encrypted Linux User Memory `tmpfs` RAM), or clear keys across all 6 API-key providers (`1-6`).
    * **`[3]` Select Model (`/models`):** Configure provider models, view curated recommendations, and open official model docs.
    * **`[4]` OpenAI Endpoint & Gateway API:** Explicitly choose **`[1]` OpenAI Direct Default** (`https://api.openai.com/v1`) or **`[2]` Custom OpenAI-Compatible Gateway URL** (type/paste custom URL such as `https://openai.vocareum.com/v1`) plus `chat`/`responses` wire API.
    * **`[5]` Toggle Live AI API (`/live`):** Switch between live provider calls and deterministic `--offline` drafting.
    * **`[6]` Verify All Configured Keys (Live):** Run live authentication checks across all configured API-key providers.
  * **`[2]` Default Outcome Verbosity:** Cycle `Minimalistic (<=25w)`, `Balanced (<=57w)`, and `Detailed (<=95w)`.
  * **`[3]` Toggle JSON Export:** Enable or disable dual `.md` + `.json` file output.
  * **`[4]` Select CLI Theme:** Switch between `agy` (default), `uv`, and `kubectl` palettes.
  * **`[5]` Inspect Directories:** List file counts and byte sizes in `./in` and `./out`.
  * **`[6]` Runtime & AI Diagnostics:** Render the full workspace and 7-provider readiness table.
  * **`[7]` View `settings.json`:** Inspect persisted secret-free configuration JSON.
  * **`[8]` Select Log Level:** Configure `Trace`–`None` severity and `text`/`json` `stderr` formatting.
  * **`[0]` Back:** Return to the main menu (`b` / `back` works across all submenus; `q` / `quit` exits).

## Simplified Outcome View, `[4/5 Review Decision]`, & `[5/5 Process Completion]`

* **Simplified Outcome Table Header:** After drafting or previewing an item in the interactive REPL, the terminal renders a concise `Outcome (<stage/type>)` header and focused content rows (streamlining the legacy `"Smart Backlog Assistant — Markdown Outcome"` review header and extra stage chrome covered in [archive.md](../archive.md)).
* **Primary `[4/5 Review Decision]` Options (`[1-4]`):**
  * **`[1]` Copy full outcome from table (Simple Text):** Initial default (`Enter`) that copies unformatted `Title / --- / Description` straight to clipboard, then advances focus (`❯`) to `[4]` (`recommended next`) so pressing `Enter` flows directly into Step 5.
  * **`[2]` Select & Copy a field:** Opens the interactive field and format picker highlighting `Title (Clean)` alongside `User Story`, `Description`, `Acceptance Criteria`, Markdown, and Raw Text, then advances focus to `[4]` on return.
  * **`[3]` More options:** Opens `[4/5 Review Decision — More Options]` containing `[A]` Accept & Save to `./out`, `[1-3]` Adopt Alternatives, `[M]` Copy Markdown, `[W]` Copy Raw Text table, `[V]` Outcome Verbosity, `[R]` Refine Title/Description, `[T]` Switch format (`Type01`/`Type02`/`Both`), `[P]` Preview only, `[C]` Cancel, `[N]` Next: Complete & Save (Step 5/5), and `[0]` Back (replacing the legacy flat `[4/5 Review Decision]` menu in [archive.md](../archive.md) while keeping direct letter shortcuts working).
  * **`[4]` Next: Complete & Save (Step 5/5):** Explicitly advances to `[5/5 Process Completion]` (also reachable via `[N]` inside `[3] More options`).
* **Final `[5/5 Process Completion]` Summary & Actions (`[1-3, 0]`):**
  * Displays the final framed card (`Outcome` title, `Format`, `Verbosity`, `Clipboard` copied status, `Output Dir`, and `JSON Export`) with `[1]` Accept, Save & Finish (`default`), `[2]` Complete Preview Only (No Files Written), `[3]` Copy Simple Text & Save, and `[0]` Back to `[4/5 Review Decision]`.
* **Responsive Differential Rendering & Offline `/models`:** Interactive selection uses single-write frame batching, differential keystroke updates (with `Left`/`Right`/`Home`/`End`/`Delete`/`Ctrl+U`/`Ctrl+K` inline editing), and non-blocking curated `/models` output when `--offline` is active or API keys are unset.

## `/slash` Commands & `@filename` Context Mentions

* **Core Workflow Commands:** `/wizard` (`/orchestrator`, `/bao`), `/generate`, `/process [all|<file>] [--dry-run] [--multi] [--prompt-source <local|remote|auto>] [--prompt-ref <path>] [--refresh-prompts]`, `/draft "<goal>" [-t 01|02|both] [--details "..."] [--search] [--preview] [--multi] [--prompt-source <local|remote|auto>] [--prompt-ref <path>]`, `/preview [--json] [file]`, `/copy [simple|clean|raw|md|title|story|desc|ac|alt1]`.
* **Configuration & Key Commands:** `/settings`, `/providers` (opens **AI Providers Management**), `/keys [status|set|validate|verify|clear|endpoint]`, `/status`, `/config [--show] [--json on|off] [--latest-pointer on|off] [--in <dir>] [--out <dir>] [--gateway-url <url>] [--wire-api <chat|responses>]`, `/provider [<name>]`, `/models`, `/verbosity <min|bal|det>`, `/log-level <level>`, `/log-format <text|json>`, `/verbose`, `/theme <agy|uv|kubectl>`, `/json [on|off]`, `/live [on|off]`.
* **Session & Context Mentions:** `/help`, `/clear`, `/exit`, plus `@` or `@?` to list context files and `@raw-notes.txt` to process or attach discovery notes directly.

```bash
# Example interactive REPL session commands (type at the 'backlog > ' prompt)
/status
/keys status
/provider grok
/models
/draft "Harden Linux Container Healthcheck" -t 02 -d "Include liveness probe intervals" --preview
/process teams-transcript.txt --prompt-source auto --multi --preview
/copy simple
@raw-notes.txt Implement Async Audit CSV Export --preview
/exit
```

See also: [cli.md](cli.md) · [providers.md](../configuration/providers.md) · [logging-and-secrets.md](../configuration/logging-and-secrets.md) · [workspace.md](../configuration/workspace.md) · [archive.md](../archive.md)
