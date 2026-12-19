# Workspace Directory Mapping

Default input/output directories, native Linux overrides, and persisted settings across Linux, WSL2, and Windows.

## Default Workspace Roots & Native Linux Setup

* **Windows Default Root:** `c:\workspace\smart-backlog-assistant\{in,out}`
* **WSL2 Default Root:** `/mnt/c/workspace/smart-backlog-assistant/{in,out}` (automatic when running on WSL2 where `/mnt/c` mounts `C:\`)
* **Native Linux / Container Root (`SBA_WORKSPACE_ROOT`):** Because non-Windows builds default to `/mnt/c/workspace` for WSL2 interoperability, native Linux hosts without `/mnt/c/workspace` should export `SBA_WORKSPACE_ROOT` or pass `-w, --workspace <path>`.
* **Custom Input/Output Overrides (`backlog config`):** Use `backlog config --in <dir> --out <dir>` (or `/config` in the REPL) to point `./in` and `./out` to custom directories; pass `default` to reset.
* **Secret-Free Settings Persistence:** Workspace preferences persist in `<workspace>/smart-backlog-assistant/settings.json` (inspect anytime with `backlog config --show` for pretty-printed JSON). Plaintext API keys and tokens are **never** written to `settings.json`.

```bash
# 1. Recommended on native Linux: persist SBA_WORKSPACE_ROOT in ~/.bashrc or ~/.zshrc
export SBA_WORKSPACE_ROOT="$HOME/workspace"

# 2. Verify resolved Input Directory (./in), Output Directory (./out), and settings.json path
backlog status

# 3. Override workspace root for a single command with -w / --workspace
backlog -w /tmp/sba-dogfood status

# 4. Persist custom ./in and ./out directories (or reset back to default)
backlog config --in "$HOME/workspace/discovery-in" --out "$HOME/workspace/jira-out"
backlog config --show
backlog config --in default --out default
```

## Seeding & Inspecting Queue Files

* **Supported Input Formats:** Place `.txt` or `.md` discovery notes inside `./in` (`$SBA_WORKSPACE_ROOT/smart-backlog-assistant/in`).
* **Generated Artifacts:** Processed and drafted backlog items are written to `./out` using standardized collision-safe timestamped filenames `yyyy-MM-dd_HHmm-<concise-name>-goal.md` (and optional `.json` when `--json on` is enabled, automatically disambiguating `--type both` and identical slugs without overwrites; pass `--latest-pointer` or configure `backlog config --latest-pointer on` to also maintain canonical `jira-backlog-item.md` / `jira-backlog-item.json` pointers).

```bash
# Seed a discovery note in ./in and verify queue count in status
mkdir -p "$SBA_WORKSPACE_ROOT/smart-backlog-assistant/in"
cat << 'EOF' > "$SBA_WORKSPACE_ROOT/smart-backlog-assistant/in/linux-note.txt"
Discovery Note - Linux Audit Export
Context: Compliance exports time out over 5,000 rows.
Requirement: As an admin, I want async CSV export so that large audit downloads succeed.
Precondition: Admin selects a 30-day audit range.
Action: Admin triggers Export CSV.
Expected Outcome: Background job generates a download link within 30 seconds.
EOF

backlog status
backlog process linux-note.txt --dry-run --offline
```

## Untracked `settings.json`, Schema & Setup Guidance ([Issue #78](https://github.com/aleon1220/fde-sharp-backlog/issues/78))

* **Excluded from Git (`.gitignore`):** Repository rules exclude `settings.json` and `**/smart-backlog-assistant/settings.json` from version control while keeping shared editor defaults (`!.vscode/settings.json`) tracked so local workspace paths, custom endpoints, and user preferences never leak into commits.
* **Prompt Cache Directory (`prompt-cache/`):** Upstream prompt templates synced via `backlog prompts sync` from [`aleon1220/fde-AI-prompts`](https://github.com/aleon1220/fde-AI-prompts) (or `--prompt-repo` / `--prompt-branch`) are stored as normalized JSON indexes under `<workspace>/smart-backlog-assistant/prompt-cache/<repo>__<branch>/cache-index.json` with HTTP ETag + 60m TTL revalidation (`304 Not Modified`) and seamless `--offline` fallback.
* **Schema & Template Files:**
  * [`schemas/settings.schema.json`](../../schemas/settings.schema.json) defines every persisted setting (`jsonFileOut`, `theme`, `modelName`, `geminiLive`, `customInputDirectory`, `customOutputDirectory`, `preferredProvider`, `defaultVerbosity`, `logLevel`, `logFormat`, `openAiBaseUrl`, `openAiWireApi`, `xaiBaseUrl`, `canonicalLatestPointer`, `providerTimeoutSeconds`), allowed camelCase enum values, and defaults (`additionalProperties: false`).
  * [`schemas/settings.example.json`](../../schemas/settings.example.json) provides a secret-free template with `$schema` wiring ready for local setup and IDE validation.
  * [`schemas/ticket.schema.json`](../../schemas/ticket.schema.json) defines the versioned JSON contract for exported `./out/*.json` ticket artifacts (including optional `Priority` `P0`–`P3` and `Metadata` provenance envelope while remaining backward compatible with legacy v1.1 exports).
* **Setup Steps (Automatic or Manual):**
  * **Option A — Guided CLI / REPL Setup (Recommended):** Run `backlog config ...` (or `[4] Workspace & Settings` inside the interactive REPL) to generate `<workspace>/smart-backlog-assistant/settings.json` automatically with validated values.
  * **Option B — Copy Starter Template:** Copy `schemas/settings.example.json` to `<workspace>/smart-backlog-assistant/settings.json` and update `"$schema"` to point to your checkout path for IDE autocomplete; keep API keys strictly in OS environment variables, GCP Secret Manager, or `backlog keys` (never in `settings.json`).

```bash
# Option A: Generate settings.json automatically via CLI
export SBA_WORKSPACE_ROOT="$HOME/workspace"
backlog config --provider grok --model grok-4.7 --theme agy --verbosity bal --json off
backlog config --show

# Option B: Initialize manually from template (untracked by git)
mkdir -p "$SBA_WORKSPACE_ROOT/smart-backlog-assistant"
cp schemas/settings.example.json "$SBA_WORKSPACE_ROOT/smart-backlog-assistant/settings.json"
```

See also: [install-binary.md](../getting-started/install-binary.md) · [cli.md](../usage/cli.md) · [logging-and-secrets.md](logging-and-secrets.md) · [environment-variables.md](environment-variables.md) · [settings.schema.json](../../schemas/settings.schema.json) · [ticket.schema.json](../../schemas/ticket.schema.json)

