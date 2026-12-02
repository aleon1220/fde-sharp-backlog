# Workspace Directory Mapping

Default input/output directories, native Linux overrides, and persisted settings across Linux, WSL2, and Windows.

## Default Workspace Roots & Native Linux Setup

* **Windows Default Root:** `c:\workspace\smart-backlog-assistant\{in,out}`
* **WSL2 Default Root:** `/mnt/c/workspace/smart-backlog-assistant/{in,out}` (automatic when running on WSL2 where `/mnt/c` mounts `C:\`)
* **Native Linux / Container Root (`SBA_WORKSPACE_ROOT`):** Because non-Windows builds default to `/mnt/c/workspace` for WSL2 interoperability, native Linux hosts without `/mnt/c/workspace` should export `SBA_WORKSPACE_ROOT` or pass `-w, --workspace <path>`:
* **Custom Input/Output Overrides (`backlog config`):** Use `backlog config --in <dir> --out <dir>` (or `/config` in the REPL) to point `./in` and `./out` to custom directories; pass `default` to reset.
* **Secret-Free Settings Persistence:** Workspace preferences persist in `<workspace>/smart-backlog-assistant/settings.json`. Plaintext API keys and tokens are **never** written to `settings.json`.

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
* **Generated Artifacts:** Processed and drafted backlog items are written to `./out` using standardized timestamped filenames `yyyy-MM-dd_HHmm-<concise-name>-goal.md` (and optional `.json` when `--json on` is enabled, automatically disambiguating `--type both` without overwrites; this new naming covers the legacy `jira-backlog-item.md` and `type01-<slug>.md` / `type02-<slug>.md` formats archived in [archive.md](../archive.md)).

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

See also: [install-binary.md](../getting-started/install-binary.md) · [cli.md](../usage/cli.md) · [logging-and-secrets.md](logging-and-secrets.md) · [environment-variables.md](environment-variables.md)
