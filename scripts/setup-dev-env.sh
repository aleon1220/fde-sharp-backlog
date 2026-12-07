#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd -- "$SCRIPT_DIR/.." && pwd)"
SOLUTION_PATH="$REPO_ROOT/SmartBacklogAssistant.slnx"

VERIFY_BUILD="false"
INIT_WORKSPACE="false"
WORKSPACE_OVERRIDE=""

if [[ -z "${NO_COLOR:-}" && "${TERM:-}" != "dumb" ]]; then
  C_RED=$'\033[31m'
  C_GREEN=$'\033[32m'
  C_YELLOW=$'\033[33m'
  C_CYAN=$'\033[36m'
  C_BOLD=$'\033[1m'
  C_DIM=$'\033[90m'
  C_RESET=$'\033[0m'
else
  C_RED=""
  C_GREEN=""
  C_YELLOW=""
  C_CYAN=""
  C_BOLD=""
  C_DIM=""
  C_RESET=""
fi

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
      [[ $# -ge 2 ]] || { echo "${C_BOLD}${C_RED}❌ error:${C_RESET} $1 requires a path argument" >&2; exit 2; }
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
      echo "${C_BOLD}${C_RED}❌ error:${C_RESET} Unknown option '$1'. Run './scripts/setup-dev-env.sh --help' for usage." >&2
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

echo "${C_BOLD}${C_CYAN}=== SmartBacklogAssistant Developer Environment Pre-Flight (Linux/macOS) ===${C_RESET}"
echo "${C_DIM}Repository : $REPO_ROOT${C_RESET}"

FAILURES=0

# 1. .NET 10 SDK Check
if [[ -z "$DOTNET_BIN" ]]; then
  echo "${C_BOLD}${C_RED}❌ [FAIL]${C_RESET} ${C_RED}.NET 10 SDK not found on PATH or at \$HOME/.dotnet/dotnet.${C_RESET}"
  echo "          ${C_YELLOW}Install .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0${C_RESET}"
  FAILURES=$((FAILURES + 1))
else
  DOTNET_VERSION="$("$DOTNET_BIN" --version 2>/dev/null || true)"
  DOTNET_MAJOR="${DOTNET_VERSION%%.*}"
  if [[ -z "$DOTNET_MAJOR" || ! "$DOTNET_MAJOR" =~ ^[0-9]+$ || "$DOTNET_MAJOR" -lt 10 ]]; then
    echo "${C_BOLD}${C_RED}❌ [FAIL]${C_RESET} ${C_RED}Found .NET SDK '${DOTNET_VERSION:-unknown}' at '$DOTNET_BIN', but .NET 10.0+ SDK is required.${C_RESET}"
    FAILURES=$((FAILURES + 1))
  else
    echo "${C_GREEN}✅ [OK]${C_RESET}   .NET SDK ${C_BOLD}$DOTNET_VERSION${C_RESET} ${C_DIM}($DOTNET_BIN)${C_RESET}"
    if [[ "$DOTNET_VIA_HOME" == "true" ]]; then
      echo "${C_YELLOW}⚠️ [WARN]${C_RESET} Add user-scoped .NET to PATH: ${C_CYAN}export PATH=\"\$HOME/.dotnet:\$PATH\"${C_RESET}"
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
  echo "${C_GREEN}✅ [OK]${C_RESET}   Workspace initialized: $SBA_PROJECT_ROOT ${C_DIM}(in + out ready)${C_RESET}"
elif [[ -d "$SBA_IN_DIR" && -d "$SBA_OUT_DIR" ]]; then
  echo "${C_GREEN}✅ [OK]${C_RESET}   Workspace ready: $SBA_PROJECT_ROOT"
else
  echo "${C_YELLOW}⚠️ [WARN]${C_RESET} Workspace root missing/uninitialized: ${C_YELLOW}$EFFECTIVE_WORKSPACE${C_RESET} ${C_DIM}(run with --init-workspace or export SBA_WORKSPACE_ROOT=\"\$HOME/workspace\")${C_RESET}"
fi

# 3. AI Provider Credentials & CLI Readiness (Masked Only)
echo ""
echo "${C_BOLD}${C_CYAN}--- AI Provider Readiness (Secrets Masked) ---${C_RESET}"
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
    echo "${C_GREEN}✅ [OK]${C_RESET}   $label : ${C_CYAN}$found_var${C_RESET} [$(mask_secret "$found_val")]"
  else
    echo "${C_YELLOW}⚠️ [WARN]${C_RESET} $label : ${C_RED}❌ not set${C_RESET} ${C_DIM}(optional; or use --offline / 'backlog keys set')${C_RESET}"
  fi
}

check_env_group "Google Gemini " GEMINI_API_KEY GOOGLE_API_KEY AI_API_KEY
check_env_group "OpenAI Gateway" OPENAI_API_KEY
check_env_group "xAI Grok      " XAI_API_KEY GROK_API_KEY
check_env_group "Azure OpenAI  " AZURE_OPENAI_API_KEY
check_env_group "Anthropic     " ANTHROPIC_API_KEY
check_env_group "GitHub Token  " GITHUB_TOKEN GH_TOKEN

if command -v copilot >/dev/null 2>&1; then
  echo "${C_GREEN}✅ [OK]${C_RESET}   Copilot CLI   : $(command -v copilot)"
else
  echo "${C_YELLOW}⚠️ [WARN]${C_RESET} Copilot CLI   : ${C_RED}❌ not found on PATH${C_RESET} ${C_DIM}(optional for copilot-sdk)${C_RESET}"
fi

if command -v gh >/dev/null 2>&1; then
  echo "${C_GREEN}✅ [OK]${C_RESET}   GitHub CLI    : $(command -v gh)"
else
  echo "${C_YELLOW}⚠️ [WARN]${C_RESET} GitHub CLI    : ${C_RED}❌ not found on PATH${C_RESET} ${C_DIM}(optional)${C_RESET}"
fi

# 4. Container & Linux Clipboard Readiness
echo ""
echo "${C_BOLD}${C_CYAN}--- Container & Terminal Tooling ---${C_RESET}"
if command -v podman >/dev/null 2>&1; then
  echo "${C_GREEN}✅ [OK]${C_RESET}   Podman        : $(podman --version 2>/dev/null || command -v podman)"
elif command -v docker >/dev/null 2>&1; then
  echo "${C_GREEN}✅ [OK]${C_RESET}   Docker        : $(docker --version 2>/dev/null || command -v docker)"
else
  echo "${C_YELLOW}⚠️ [WARN]${C_RESET} Container CLI : ${C_RED}❌ neither podman nor docker found on PATH${C_RESET} ${C_DIM}(optional)${C_RESET}"
fi

if command -v wl-copy >/dev/null 2>&1; then
  echo "${C_GREEN}✅ [OK]${C_RESET}   Clipboard     : wl-copy (Wayland)"
elif command -v xclip >/dev/null 2>&1; then
  echo "${C_GREEN}✅ [OK]${C_RESET}   Clipboard     : xclip (X11)"
elif command -v xsel >/dev/null 2>&1; then
  echo "${C_GREEN}✅ [OK]${C_RESET}   Clipboard     : xsel (X11)"
elif [[ "${SBA_OSC52:-}" == "1" ]]; then
  echo "${C_GREEN}✅ [OK]${C_RESET}   Clipboard     : OSC 52 enabled (SBA_OSC52=1)"
else
  echo "${C_YELLOW}⚠️ [WARN]${C_RESET} Clipboard     : ${C_RED}❌ no wl-copy/xclip/xsel detected${C_RESET} ${C_DIM}(set SBA_OSC52=1 for terminal OSC 52)${C_RESET}"
fi

if [[ "$FAILURES" -gt 0 ]]; then
  echo ""
  echo "${C_BOLD}${C_RED}❌ [FAIL] Pre-flight failed with $FAILURES required dependency issue(s).${C_RESET}" >&2
  exit 1
fi

if [[ "$VERIFY_BUILD" == "true" ]]; then
  echo ""
  echo "${C_BOLD}${C_CYAN}--- Verifying Locked Restore, Release Build & Grouped Tests ---${C_RESET}"
  chmod +x "$REPO_ROOT/scripts/restore-nuget.sh" "$REPO_ROOT/scripts/test.sh"
  "$REPO_ROOT/scripts/restore-nuget.sh" --locked-mode --solution "$SOLUTION_PATH"
  "$DOTNET_BIN" build "$SOLUTION_PATH" -c Release --no-restore -p:TreatWarningsAsErrors=true
  "$REPO_ROOT/scripts/test.sh" -c Release --no-build
fi

echo ""
echo "${C_GREEN}✅ [OK]${C_RESET}   ${C_BOLD}Developer environment pre-flight complete.${C_RESET}"
