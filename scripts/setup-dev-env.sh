#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd -- "$SCRIPT_DIR/.." && pwd)"
SOLUTION_PATH="$REPO_ROOT/SmartBacklogAssistant.slnx"

VERIFY_BUILD="false"
INIT_WORKSPACE="false"
WORKSPACE_OVERRIDE=""

usage() {
  cat <<'EOF'
Usage: ./scripts/setup-dev-env.sh [OPTIONS]

Pre-flight developer environment bootstrap and readiness check for SmartBacklogAssistant (Issue #31 / SBA-105).
Verifies .NET 10 SDK availability (including $HOME/.dotnet), workspace folders,
masked AI provider credential status, Copilot/GitHub CLI, container runtime, and Linux clipboard tooling.

Options:
  --workspace <path>   Inspect (or initialize with --init-workspace) a specific SBA workspace root
  --init-workspace     Create <workspace>/smart-backlog-assistant/{in,out} if missing
  --verify-build       Run locked NuGet restore, Release -warnaserror build, and grouped test suite
  -h, --help           Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --workspace|-w)
      [[ $# -ge 2 ]] || { echo "error: $1 requires a path argument" >&2; exit 2; }
      WORKSPACE_OVERRIDE="$2"
      shift 2
      ;;
    --init-workspace)
      INIT_WORKSPACE="true"
      shift
      ;;
    --verify-build)
      VERIFY_BUILD="true"
      shift
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "error: Unknown option '$1'. Run './scripts/setup-dev-env.sh --help' for usage." >&2
      exit 2
      ;;
  esac
done

mask_secret() {
  local value="${1:-}"
  if [[ -z "$value" ]]; then
    echo "(not set)"
    return
  fi

  local len=${#value}
  if (( len <= 4 )); then
    echo "****"
  else
    echo "****${value: -4}"
  fi
}

DOTNET_BIN=""
DOTNET_VIA_HOME="false"
if command -v dotnet >/dev/null 2>&1; then
  DOTNET_BIN="$(command -v dotnet)"
elif [[ -x "${HOME:-}/.dotnet/dotnet" ]]; then
  DOTNET_BIN="${HOME}/.dotnet/dotnet"
  DOTNET_VIA_HOME="true"
fi

echo "=== SmartBacklogAssistant Developer Environment Pre-Flight (Linux/macOS) ==="
echo "Repository : $REPO_ROOT"

FAILURES=0

# 1. .NET 10 SDK Check
if [[ -z "$DOTNET_BIN" ]]; then
  echo "[FAIL] .NET 10 SDK not found on PATH or at \$HOME/.dotnet/dotnet."
  echo "       Install .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0"
  FAILURES=$((FAILURES + 1))
else
  DOTNET_VERSION="$("$DOTNET_BIN" --version 2>/dev/null || true)"
  DOTNET_MAJOR="${DOTNET_VERSION%%.*}"
  if [[ -z "$DOTNET_MAJOR" || ! "$DOTNET_MAJOR" =~ ^[0-9]+$ || "$DOTNET_MAJOR" -lt 10 ]]; then
    echo "[FAIL] Found .NET SDK '${DOTNET_VERSION:-unknown}' at '$DOTNET_BIN', but .NET 10.0+ SDK is required."
    FAILURES=$((FAILURES + 1))
  else
    echo "[OK]   .NET SDK $DOTNET_VERSION ($DOTNET_BIN)"
    if [[ "$DOTNET_VIA_HOME" == "true" ]]; then
      echo "[INFO] Add user-scoped .NET to PATH: export PATH=\"\$HOME/.dotnet:\$PATH\""
    fi
  fi
fi

# 2. Workspace Root Check
EFFECTIVE_WORKSPACE="${WORKSPACE_OVERRIDE:-${SBA_WORKSPACE_ROOT:-/mnt/c/workspace}}"
SBA_PROJECT_ROOT="${EFFECTIVE_WORKSPACE%/}/smart-backlog-assistant"
SBA_IN_DIR="$SBA_PROJECT_ROOT/in"
SBA_OUT_DIR="$SBA_PROJECT_ROOT/out"

if [[ "$INIT_WORKSPACE" == "true" ]]; then
  mkdir -p "$SBA_IN_DIR" "$SBA_OUT_DIR"
  echo "[OK]   Workspace initialized: $SBA_PROJECT_ROOT (in + out ready)"
elif [[ -d "$SBA_IN_DIR" && -d "$SBA_OUT_DIR" ]]; then
  echo "[OK]   Workspace ready: $SBA_PROJECT_ROOT"
else
  echo "[INFO] Workspace root: $EFFECTIVE_WORKSPACE (run with --init-workspace or export SBA_WORKSPACE_ROOT=\"\$HOME/workspace\")"
fi

# 3. AI Provider Credentials & CLI Readiness (Masked Only)
echo ""
echo "--- AI Provider Readiness (Secrets Masked) ---"
check_env_group() {
  local label="$1"
  shift
  local found_var=""
  local found_val=""
  for var_name in "$@"; do
    local val="${!var_name:-}"
    if [[ -n "$val" ]]; then
      found_var="$var_name"
      found_val="$val"
      break
    fi
  done

  if [[ -n "$found_var" ]]; then
    echo "[OK]   $label : $found_var [$(mask_secret "$found_val")]"
  else
    echo "[INFO] $label : not set (optional; or use --offline / 'backlog keys set')"
  fi
}

check_env_group "Google Gemini " GEMINI_API_KEY GOOGLE_API_KEY AI_API_KEY
check_env_group "OpenAI Gateway" OPENAI_API_KEY
check_env_group "xAI Grok      " XAI_API_KEY GROK_API_KEY
check_env_group "Azure OpenAI  " AZURE_OPENAI_API_KEY
check_env_group "Anthropic     " ANTHROPIC_API_KEY
check_env_group "GitHub Token  " GITHUB_TOKEN GH_TOKEN

if command -v copilot >/dev/null 2>&1; then
  echo "[OK]   Copilot CLI   : $(command -v copilot)"
else
  echo "[INFO] Copilot CLI   : not found on PATH (optional for copilot-sdk)"
fi

if command -v gh >/dev/null 2>&1; then
  echo "[OK]   GitHub CLI    : $(command -v gh)"
else
  echo "[INFO] GitHub CLI    : not found on PATH (optional)"
fi

# 4. Container & Linux Clipboard Readiness
echo ""
echo "--- Container & Terminal Tooling ---"
if command -v podman >/dev/null 2>&1; then
  echo "[OK]   Podman        : $(podman --version 2>/dev/null || command -v podman)"
elif command -v docker >/dev/null 2>&1; then
  echo "[OK]   Docker        : $(docker --version 2>/dev/null || command -v docker)"
else
  echo "[INFO] Container CLI : neither podman nor docker found on PATH (optional)"
fi

if command -v wl-copy >/dev/null 2>&1; then
  echo "[OK]   Clipboard     : wl-copy (Wayland)"
elif command -v xclip >/dev/null 2>&1; then
  echo "[OK]   Clipboard     : xclip (X11)"
elif command -v xsel >/dev/null 2>&1; then
  echo "[OK]   Clipboard     : xsel (X11)"
elif [[ "${SBA_OSC52:-}" == "1" ]]; then
  echo "[OK]   Clipboard     : OSC 52 enabled (SBA_OSC52=1)"
else
  echo "[INFO] Clipboard     : no wl-copy/xclip/xsel detected (set SBA_OSC52=1 for terminal OSC 52)"
fi

if [[ "$FAILURES" -gt 0 ]]; then
  echo ""
  echo "[FAIL] Pre-flight failed with $FAILURES required dependency issue(s)." >&2
  exit 1
fi

if [[ "$VERIFY_BUILD" == "true" ]]; then
  echo ""
  echo "--- Verifying Locked Restore, Release Build & Grouped Tests ---"
  chmod +x "$REPO_ROOT/scripts/restore-nuget.sh" "$REPO_ROOT/scripts/test.sh"
  "$REPO_ROOT/scripts/restore-nuget.sh" --locked-mode --solution "$SOLUTION_PATH"
  "$DOTNET_BIN" build "$SOLUTION_PATH" -c Release --no-restore -p:TreatWarningsAsErrors=true
  "$REPO_ROOT/scripts/test.sh" -c Release --no-build
fi

echo ""
echo "[OK]   Developer environment pre-flight complete."
