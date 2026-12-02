# Archive — Deprecated Functionality

Historical reference for Smart Backlog Assistant features superseded by the **Tweaks 1.5** milestone (Issues #71–#77). Existing workflows and discovery inputs remain compatible; use the replacement features linked below for active development.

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

Superseded by the simplified `Outcome (<stage/type>)` interactive table header and 3-option `[4/5 Review Decision]` flow with **More options** sub-menu (Issue #77) documented in [interactive-repl.md](usage/interactive-repl.md).

* **Legacy Flat 10+ Option `[4/5 Review Decision]` List:** Earlier wizard builds listed `[1-3]` alternatives, `[A]` Accept & Save, `[N]` Copy Simple Text, `[M]` Copy Markdown, `[W]` Copy Raw Text, `[S]` Select & Copy field, `[V]` Verbosity, `[R]` Refine, `[T]` Switch format, `[P]` Preview only, and `[C]` Cancel in one flat list.
* **Legacy Interactive Table Chrome:** Earlier REPL previews always printed `"Smart Backlog Assistant — Markdown Outcome"`, the provider badge subtitle, `"Section | Markdown Content"`, an extra `Stage / Type` row, and a premature `[Preview / Dry Run]` footer right before `[4/5 Review Decision]`.
* **Current Replacement:** `[4/5 Review Decision]` highlights `[1]` Copy full outcome from table (Simple Text), `[2]` Select & Copy a field, and `[3]` More options (housing Save, Alternatives, Markdown/Raw copy, Verbosity, Refine, Format Switch, Preview only, and Cancel while preserving direct power-user letter shortcuts).

```bash
# Interactive REPL: simplified outcome + streamlined [4/5 Review Decision]
backlog menu --offline
# Inside REPL: [1] Orchestrator -> [1] Draft -> review simplified Outcome -> [1]/[2]/[3]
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

See also: [docs/README.md](README.md) · [workspace.md](configuration/workspace.md) · [providers.md](configuration/providers.md) · [cli.md](usage/cli.md) · [interactive-repl.md](usage/interactive-repl.md) · [logging-and-secrets.md](configuration/logging-and-secrets.md)
