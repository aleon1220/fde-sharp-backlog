#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd -- "$SCRIPT_DIR/.." && pwd)"
SOLUTION_PATH="$REPO_ROOT/SmartBacklogAssistant.slnx"

CONFIGURATION="Release"
RESTORE_FIRST="false"
EXTRA_ARGS=()

usage() {
  cat <<'EOF'
Usage: ./scripts/test.sh [OPTIONS] [-- <dotnet test args>]

Runs the SmartBacklogAssistant test suite with TRX reporting and prints
every test case title alongside its PASS / FAIL status and duration.

Options:
  -c, --configuration <Debug|Release>  Build configuration (default: Release)
  --restore                            Run ./scripts/restore-nuget.sh --locked-mode first
  -h, --help                           Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    -c|--configuration)
      [[ $# -ge 2 ]] || { echo "error: $1 requires a value" >&2; exit 2; }
      CONFIGURATION="$2"
      shift 2
      ;;
    --restore)
      RESTORE_FIRST="true"
      shift
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    --)
      shift
      EXTRA_ARGS+=("$@")
      break
      ;;
    *)
      EXTRA_ARGS+=("$1")
      shift
      ;;
  esac
done

resolve_dotnet() {
  if command -v dotnet >/dev/null 2>&1; then
    command -v dotnet
    return 0
  fi
  if [[ -x "${HOME:-}/.dotnet/dotnet" ]]; then
    printf '%s\n' "${HOME}/.dotnet/dotnet"
    return 0
  fi
  echo "error: .NET 10 SDK not found on PATH or at \$HOME/.dotnet/dotnet." >&2
  return 1
}

DOTNET_BIN="$(resolve_dotnet)"
export DOTNET_CLI_TELEMETRY_OPTOUT="${DOTNET_CLI_TELEMETRY_OPTOUT:-1}"

if [[ "$RESTORE_FIRST" == "true" ]]; then
  "$REPO_ROOT/scripts/restore-nuget.sh" --locked-mode
fi

RESULTS_DIR="$(mktemp -d "${TMPDIR:-/tmp}/sba-test-results-XXXXXX")"
cleanup() {
  rm -rf "$RESULTS_DIR"
}
trap cleanup EXIT

TRX_FILE="$RESULTS_DIR/results.trx"
echo "Running SmartBacklogAssistant test suite ($CONFIGURATION)..."

TEST_EXIT=0
"$DOTNET_BIN" test "$SOLUTION_PATH" \
  -c "$CONFIGURATION" \
  --no-restore \
  --results-directory "$RESULTS_DIR" \
  --logger "trx;LogFileName=results.trx" \
  --verbosity minimal \
  "${EXTRA_ARGS[@]}" || TEST_EXIT=$?

if [[ ! -f "$TRX_FILE" ]]; then
  echo "error: Expected TRX test report at '$TRX_FILE' was not generated." >&2
  exit "${TEST_EXIT:-1}"
fi

echo ""
echo "==================== Test Results (Per-Test Breakdown) ===================="

if command -v python3 >/dev/null 2>&1; then
  python3 - "$TRX_FILE" <<'PY'
import sys
import xml.etree.ElementTree as ET

trx_path = sys.argv[1]
use_color = sys.stdout.isatty() and not bool(sys.modules.get("os") and False)
import os
if os.environ.get("NO_COLOR"):
    use_color = False

GREEN = "\033[32m" if use_color else ""
RED = "\033[31m" if use_color else ""
YELLOW = "\033[33m" if use_color else ""
CYAN = "\033[36m" if use_color else ""
DIM = "\033[90m" if use_color else ""
RESET = "\033[0m" if use_color else ""

tree = ET.parse(trx_path)
root = tree.getroot()
ns = ""
if root.tag.startswith("{"):
    ns = root.tag.split("}", 1)[0] + "}"

unit_tests = {}
for ut in root.findall(f".//{ns}UnitTest"):
    uid = ut.attrib.get("id", "")
    tm = ut.find(f"{ns}TestMethod")
    class_name = tm.attrib.get("className", "") if tm is not None else ""
    short_class = class_name.split(",")[0].split(".")[-1] if class_name else ""
    unit_tests[uid] = (ut.attrib.get("name", ""), short_class)

passed = 0
failed = 0
skipped = 0
other = 0
rows = []

for res in root.findall(f".//{ns}UnitTestResult"):
    raw_name = res.attrib.get("testName", "UnknownTest")
    test_id = res.attrib.get("testId", "")
    outcome = res.attrib.get("outcome", "Unknown")
    duration = res.attrib.get("duration", "")

    _, short_class = unit_tests.get(test_id, ("", ""))
    # Strip namespace prefix when testName includes FQN
    display_name = raw_name
    paren_idx = raw_name.find("(")
    prefix = raw_name[:paren_idx] if paren_idx != -1 else raw_name
    suffix = raw_name[paren_idx:] if paren_idx != -1 else ""
    if "." in prefix:
        parts = prefix.rsplit(".", 2)
        if len(parts) >= 2:
            prefix = f"{parts[-2]}.{parts[-1]}"
    display_name = prefix.replace("_", " ") + suffix

    if outcome.lower() == "passed":
        badge = f"{GREEN}[PASS]{RESET}"
        passed += 1
    elif outcome.lower() == "failed":
        badge = f"{RED}[FAIL]{RESET}"
        failed += 1
    elif outcome.lower() in ("notexecuted", "skipped", "inconclusive"):
        badge = f"{YELLOW}[SKIP]{RESET}"
        skipped += 1
    else:
        badge = f"{YELLOW}[{outcome.upper()}]{RESET}"
        other += 1

    dur_ms = ""
    if duration and ":" in duration:
        # HH:MM:SS.fffffff
        try:
            h, m, s = duration.split(":")
            total_ms = (int(h) * 3600 + int(m) * 60 + float(s)) * 1000.0
            dur_ms = f" ({total_ms:.0f} ms)" if total_ms < 1000 else f" ({total_ms / 1000.0:.2f} s)"
        except ValueError:
            pass

    rows.append((display_name.lower(), f"  {badge} {display_name}{DIM}{dur_ms}{RESET}"))

for _, line in sorted(rows, key=lambda x: x[0]):
    print(line)

total = passed + failed + skipped + other
print("===========================================================================")
summary_color = GREEN if failed == 0 else RED
print(
    f"  Summary: {summary_color}Passed: {passed}{RESET}, "
    f"{RED if failed else DIM}Failed: {failed}{RESET}, "
    f"{YELLOW if skipped else DIM}Skipped: {skipped}{RESET}, "
    f"{CYAN}Total: {total}{RESET}"
)
print("===========================================================================")
PY
else
  # Minimal POSIX fallback if python3 is unavailable
  grep -o '<UnitTestResult [^>]*>' "$TRX_FILE" | while IFS= read -r tag; do
    name="$(printf '%s' "$tag" | sed -n 's/.*testName="\([^"]*\)".*/\1/p')"
    outcome="$(printf '%s' "$tag" | sed -n 's/.*outcome="\([^"]*\)".*/\1/p')"
    case "$outcome" in
      Passed) label="[PASS]" ;;
      Failed) label="[FAIL]" ;;
      *) label="[$outcome]" ;;
    esac
    printf '  %s %s\n' "$label" "$name"
  done
fi

exit "$TEST_EXIT"
