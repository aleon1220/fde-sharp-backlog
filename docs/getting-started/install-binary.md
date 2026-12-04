# Install & Run from Tested GitHub Binary

Download, verify, and run pre-built self-contained single-file binaries for `SmartBacklogAssistant` without installing the `.NET SDK` or cloning the repository.

## Install & Run from Tested GitHub Binary

* **CI-Verified Single-File Releases:** Pre-built, self-contained binaries are published by [`.github/workflows/release-binaries.yml`](../../.github/workflows/release-binaries.yml) for `linux-x64`, `win-x64`, and `osx-arm64` **only after** hardened NuGet restores, Release `-warnaserror` builds, unit/integration tests, and out-of-repo standalone binary smoke checks pass green.
* **Zero External Repo Dependencies:** Built-in `prompts/*.md` templates are embedded inside the executable (`(bundled in binary)`), so no `.NET SDK` or git checkout is required.

### 1. Verify Green CI Checks & Latest Release

* Check published releases and confirm the matching `release-binaries.yml` workflow run completed green:

```bash
# Confirm latest published releases and check that the release workflow passed green
gh release list --repo aleon1220/fde-sharp-backlog --limit 5
gh run list --repo aleon1220/fde-sharp-backlog --workflow release-binaries.yml --limit 5
```

### 2. Download, Verify SHA-256 Checksum & Install

#### Linux / WSL2 (`linux-x64`) & macOS (`osx-arm64`)

* **Download & Verify Integrity:** Fetch the platform archive and `SHA256SUMS.txt`, verify the SHA-256 digest, and optionally verify SLSA build provenance via `gh attestation verify`.
* **Install to User `PATH`:** Extract `SmartBacklogAssistant` into `$HOME/.local/bin` and create the `backlog` convenience symlink.

```bash
# 1. Download latest green-checked release archive + checksums (set RID=osx-arm64 on Apple Silicon)
RID="linux-x64"   # or "osx-arm64"
TAG="$(gh release view --repo aleon1220/fde-sharp-backlog --json tagName --jq .tagName)"
mkdir -p /tmp/sba-install && cd /tmp/sba-install
gh release download "$TAG" --repo aleon1220/fde-sharp-backlog \
  --pattern "SmartBacklogAssistant-${TAG}-${RID}.tar.gz" \
  --pattern "SHA256SUMS.txt"

# Alternative without gh CLI (curl):
# curl -fsSLO "https://github.com/aleon1220/fde-sharp-backlog/releases/download/${TAG}/SmartBacklogAssistant-${TAG}-${RID}.tar.gz"
# curl -fsSLO "https://github.com/aleon1220/fde-sharp-backlog/releases/download/${TAG}/SHA256SUMS.txt"

# 2. Verify SHA-256 checksum (use 'shasum -a 256 -c' on macOS) and optional SLSA provenance
grep "SmartBacklogAssistant-${TAG}-${RID}.tar.gz" SHA256SUMS.txt | sha256sum -c
gh attestation verify "SmartBacklogAssistant-${TAG}-${RID}.tar.gz" --repo aleon1220/fde-sharp-backlog

# 3. Extract and install onto PATH (exposes both 'SmartBacklogAssistant' and 'backlog')
tar -xzf "SmartBacklogAssistant-${TAG}-${RID}.tar.gz"
mkdir -p "$HOME/.local/bin"
install -m 0755 "SmartBacklogAssistant-${TAG}-${RID}/SmartBacklogAssistant" "$HOME/.local/bin/SmartBacklogAssistant"
ln -sf "$HOME/.local/bin/SmartBacklogAssistant" "$HOME/.local/bin/backlog"
export PATH="$HOME/.local/bin:$PATH"   # persist in ~/.bashrc or ~/.zshrc if not already on PATH
```

#### Windows PowerShell (`win-x64`)

```powershell
# 1. Download latest green-checked Windows release archive + SHA256SUMS.txt
$Tag = gh release view --repo aleon1220/fde-sharp-backlog --json tagName --jq .tagName
$Asset = "SmartBacklogAssistant-$Tag-win-x64.zip"
$InstallDir = Join-Path $env:LOCALAPPDATA "Programs\SmartBacklogAssistant"
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

gh release download $Tag --repo aleon1220/fde-sharp-backlog --dir $env:TEMP --pattern $Asset --pattern "SHA256SUMS.txt"

# 2. Verify SHA-256 checksum
$Expected = (Select-String -Path (Join-Path $env:TEMP "SHA256SUMS.txt") -Pattern ([regex]::Escape($Asset))).Line.Split()[0].ToLowerInvariant()
$Actual = (Get-FileHash (Join-Path $env:TEMP $Asset) -Algorithm SHA256).Hash.ToLowerInvariant()
if ($Actual -ne $Expected) { throw "SHA-256 mismatch for $Asset" }

# 3. Extract, add to User PATH, and expose 'backlog' convenience copy
Expand-Archive (Join-Path $env:TEMP $Asset) -DestinationPath $InstallDir -Force
$BinDir = Join-Path $InstallDir "SmartBacklogAssistant-$Tag-win-x64"
Copy-Item (Join-Path $BinDir "SmartBacklogAssistant.exe") (Join-Path $BinDir "backlog.exe") -Force
$UserPath = [Environment]::GetEnvironmentVariable("Path", "User")
if ($UserPath -notlike "*$BinDir*") {
    [Environment]::SetEnvironmentVariable("Path", "$UserPath;$BinDir", "User")
    $env:Path = "$env:Path;$BinDir"
}
```

### 3. Native Linux Environment & Clipboard Setup

* **Workspace Root (`SBA_WORKSPACE_ROOT`):** On non-Windows hosts, the default workspace root is `/mnt/c/workspace` (designed for WSL2). On **native Linux workstations or containers** without a writable `/mnt/c/workspace`, export `SBA_WORKSPACE_ROOT` (or pass `-w <path>`):
* **Linux User Memory Key Storage (`--scope user`):** Saving API keys with `backlog keys set <provider> --scope user` persists credentials across CLI runs in volatile AES-256-GCM encrypted kernel `tmpfs` RAM (`$XDG_RUNTIME_DIR/smart-backlog-assistant` when `0700`, else `/dev/shm/sba-user-keyring-<uid>`), never touching disk or `settings.json` (disable via `SBA_LINUX_KEY_STORE=off`).
* **Clipboard Utilities & OSC 52 Fallback:**
  * **Wayland:** Install `wl-clipboard` (`wl-copy` when `WAYLAND_DISPLAY` is set).
  * **X11:** Install `xclip` or `xsel` (when `DISPLAY` is set).
  * **Headless / SSH / `tmux`:** Set `export SBA_OSC52=1` to enable ANSI OSC 52 terminal clipboard sequences (automatically wrapped for `tmux` when `TMUX` is active).

```bash
# Configure native Linux workspace root and optional OSC 52 clipboard fallback
export SBA_WORKSPACE_ROOT="$HOME/workspace"
export SBA_OSC52=1

# Optional on Debian/Ubuntu desktop hosts: install native Wayland/X11 clipboard helpers
# sudo apt-get update && sudo apt-get install -y wl-clipboard xclip
```

### 4. Linux Dogfood Verification Checklist (Standalone Binary)

* Run this 6-step verification from any directory outside the repository to confirm standalone binary readiness:

```bash
cd ~
export SBA_WORKSPACE_ROOT="$HOME/workspace"

# 1. Confirm binary version and command help
backlog --version
backlog --help

# 2. Verify workspace directories and '(bundled in binary)' prompt template resolution
backlog status

# 3. Draft Type01 and Type02 items offline and persist a Markdown artifact to $SBA_WORKSPACE_ROOT/smart-backlog-assistant/out
backlog draft "Add API Rate Limiting" --type 01 --preview --offline --non-interactive
backlog draft "Verify Linux Dogfood Checklist" --type 02 --offline --non-interactive

# 4. Preview saved Markdown outcome and test clipboard / stdout field extraction
backlog preview latest --copy simple
backlog preview --select --copy title 2>/dev/null

# 5. Inspect API key readiness table (available in v1.1.3+ and local './scripts/package-release.sh' builds)
backlog keys status

# 6. Launch interactive REPL / Assisted Orchestrator (use 'backlog menu --offline' when passing flags)
backlog
```

* **Upgrading:** Re-run the download, checksum, and `install` steps above for a newer tag `vX.Y.Z`; workspace `settings.json`, `./in`, and `./out` remain preserved in your workspace root.
* **Publishing a Release (Maintainers):** See [releases.md](../operations/releases.md) for tag-driven publishing and local packaging dry-runs.

See also: [build-from-source.md](build-from-source.md) · [workspace.md](../configuration/workspace.md) · [cli.md](../usage/cli.md) · [releases.md](../operations/releases.md) · [Issue #59](https://github.com/aleon1220/fde-sharp-backlog/issues/59)
