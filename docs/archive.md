# Archive — Deprecated Functionality

Historical reference for Smart Backlog Assistant features superseded by the **Tweaks 1.5** milestone (Issues #71, #72, #73). Existing workflows and discovery inputs remain compatible; use the replacement features linked below for active development.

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

See also: [docs/README.md](README.md) · [workspace.md](configuration/workspace.md) · [providers.md](configuration/providers.md) · [cli.md](usage/cli.md) · [logging-and-secrets.md](configuration/logging-and-secrets.md)
