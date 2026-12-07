#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd -- "$SCRIPT_DIR/.." && pwd)"
SOLUTION_PATH="$REPO_ROOT/SmartBacklogAssistant.slnx"

CONFIGURATION="Release"
RESTORE_FIRST="false"
GROUP_BY="hybrid"
VERBOSE_TESTS="false"
TOP_SLOWEST="5"
MARKDOWN_PATH=""
WRITE_STEP_SUMMARY="true"
TRX_OVERRIDE=""
EXTRA_ARGS=()

if [[ -z "${NO_COLOR:-}" && "${TERM:-}" != "dumb" ]]; then
  C_RED=$'\033[31m'
  C_GREEN=$'\033[32m'
  C_YELLOW=$'\033[33m'
  C_CYAN=$'\033[36m'
  C_BOLD=$'\033[1m'
  C_RESET=$'\033[0m'
else
  C_RED="" C_GREEN="" C_YELLOW="" C_CYAN="" C_BOLD="" C_RESET=""
fi

usage() {
  cat <<'EOF'
Usage: ./scripts/test.sh [OPTIONS] [-- <dotnet test args>]

Runs the SmartBacklogAssistant test suite with TRX reporting and prints a
grouped test summary (Layer -> Class by default), failure details, and slowest tests.

Options:
  -c, --configuration <Debug|Release>  Build configuration (default: Release)
  -g, --group-by <mode>                Grouping mode: hybrid (Layer -> Class, default),
                                       layer, class, or domain
  -v, --verbose, --details             Include full per-test breakdown grouped under headers
      --top-slowest <N>                Number of slowest tests to highlight (default: 5, 0=off)
      --markdown <path>                Write a Markdown grouped summary report to <path>
      --no-step-summary                Do not append Markdown summary to $GITHUB_STEP_SUMMARY
      --trx-file <path>                Render grouped summary from an existing .trx file
      --restore                        Run ./scripts/restore-nuget.sh --locked-mode first
  -h, --help                           Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    -c|--configuration)
      [[ $# -ge 2 ]] || { echo "${C_BOLD}${C_RED}❌ error:${C_RESET} $1 requires a value" >&2; exit 2; }
      CONFIGURATION="$2"
      shift 2
      ;;
    -g|--group-by)
      [[ $# -ge 2 ]] || { echo "${C_BOLD}${C_RED}❌ error:${C_RESET} $1 requires a value" >&2; exit 2; }
      GROUP_BY="$(printf '%s' "$2" | tr '[:upper:]' '[:lower:]')"
      shift 2
      ;;
    -v|--verbose|--details)
      VERBOSE_TESTS="true"
      shift
      ;;
    --top-slowest)
      [[ $# -ge 2 ]] || { echo "${C_BOLD}${C_RED}❌ error:${C_RESET} $1 requires a value" >&2; exit 2; }
      TOP_SLOWEST="$2"
      shift 2
      ;;
    --markdown)
      [[ $# -ge 2 ]] || { echo "${C_BOLD}${C_RED}❌ error:${C_RESET} $1 requires a value" >&2; exit 2; }
      MARKDOWN_PATH="$2"
      shift 2
      ;;
    --no-step-summary)
      WRITE_STEP_SUMMARY="false"
      shift
      ;;
    --trx-file)
      [[ $# -ge 2 ]] || { echo "${C_BOLD}${C_RED}❌ error:${C_RESET} $1 requires a value" >&2; exit 2; }
      TRX_OVERRIDE="$2"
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

case "$GROUP_BY" in
  hybrid|layer|class|domain) ;;
  *)
    echo "${C_BOLD}${C_RED}❌ error:${C_RESET} Invalid --group-by '$GROUP_BY'. Expected one of: hybrid, layer, class, domain." >&2
    exit 2
    ;;
esac

if ! [[ "$TOP_SLOWEST" =~ ^[0-9]+$ ]]; then
  echo "${C_BOLD}${C_RED}❌ error:${C_RESET} --top-slowest must be a non-negative integer (got '$TOP_SLOWEST')." >&2
  exit 2
fi

resolve_dotnet() {
  if command -v dotnet >/dev/null 2>&1; then
    command -v dotnet
    return 0
  fi
  if [[ -x "${HOME:-}/.dotnet/dotnet" ]]; then
    printf '%s\n' "${HOME}/.dotnet/dotnet"
    return 0
  fi
  echo "${C_BOLD}${C_RED}❌ error:${C_RESET} .NET 10 SDK not found on PATH or at \$HOME/.dotnet/dotnet." >&2
  return 1
}

TEST_EXIT=0
RESULTS_DIR=""
cleanup() {
  if [[ -n "$RESULTS_DIR" && -d "$RESULTS_DIR" ]]; then
    rm -rf "$RESULTS_DIR"
  fi
}
trap cleanup EXIT

if [[ -n "$TRX_OVERRIDE" ]]; then
  if [[ ! -f "$TRX_OVERRIDE" ]]; then
    echo "${C_BOLD}${C_RED}❌ error:${C_RESET} Specified --trx-file '$TRX_OVERRIDE' was not found." >&2
    exit 2
  fi
  TRX_FILE="$TRX_OVERRIDE"
else
  DOTNET_BIN="$(resolve_dotnet)"
  export DOTNET_CLI_TELEMETRY_OPTOUT="${DOTNET_CLI_TELEMETRY_OPTOUT:-1}"

  if [[ "$RESTORE_FIRST" == "true" ]]; then
    "$REPO_ROOT/scripts/restore-nuget.sh" --locked-mode
  fi

  RESULTS_DIR="$(mktemp -d "${TMPDIR:-/tmp}/sba-test-results-XXXXXX")"
  TRX_FILE="$RESULTS_DIR/results.trx"
  echo "${C_BOLD}${C_CYAN}Running SmartBacklogAssistant test suite ($CONFIGURATION)...${C_RESET}"

  "$DOTNET_BIN" test "$SOLUTION_PATH" \
    -c "$CONFIGURATION" \
    --no-restore \
    --results-directory "$RESULTS_DIR" \
    --logger "trx;LogFileName=results.trx" \
    --verbosity minimal \
    "${EXTRA_ARGS[@]}" || TEST_EXIT=$?
fi

if [[ ! -f "$TRX_FILE" ]]; then
  echo "${C_BOLD}${C_RED}❌ error:${C_RESET} Expected TRX test report at '$TRX_FILE' was not generated." >&2
  exit "${TEST_EXIT:-1}"
fi

STEP_SUMMARY_TARGET=""
if [[ "$WRITE_STEP_SUMMARY" == "true" && -n "${GITHUB_STEP_SUMMARY:-}" ]]; then
  STEP_SUMMARY_TARGET="${GITHUB_STEP_SUMMARY}"
fi

if command -v python3 >/dev/null 2>&1; then
  REPORT_EXIT=0
  python3 - "$TRX_FILE" "$GROUP_BY" "$VERBOSE_TESTS" "$TOP_SLOWEST" "$MARKDOWN_PATH" "$STEP_SUMMARY_TARGET" "$CONFIGURATION" <<'PY' || REPORT_EXIT=$?
import os
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict

(
    trx_path,
    group_by,
    verbose_flag,
    top_slowest_raw,
    markdown_path,
    step_summary_path,
    configuration,
) = sys.argv[1:8]

verbose = verbose_flag.lower() == "true"
top_slowest = int(top_slowest_raw)
use_color = not bool(os.environ.get("NO_COLOR")) and os.environ.get("TERM", "").lower() != "dumb"

GREEN = "\033[32m" if use_color else ""
RED = "\033[31m" if use_color else ""
YELLOW = "\033[33m" if use_color else ""
CYAN = "\033[36m" if use_color else ""
BOLD = "\033[1m" if use_color else ""
DIM = "\033[90m" if use_color else ""
RESET = "\033[0m" if use_color else ""

ICON_OK = "✅"
ICON_WARN = "⚠️"
ICON_FAIL = "❌"

DOMAIN_MAP = {
    "AiModelOrchestratorTests": "AI Providers & Models",
    "AiProviderOrchestratorTests": "AI Providers & Models",
    "ApiKeyManagementServiceTests": "AI Providers & Models",
    "GeminiApiClientTests": "AI Providers & Models",
    "GeminiSecretProviderTests": "AI Providers & Models",
    "ModelCatalogServiceTests": "AI Providers & Models",
    "OpenAiGatewayClientTests": "AI Providers & Models",
    "CliArgumentParserTests": "Interactive CLI & TUI",
    "CliMenuRunnerTests": "Interactive CLI & TUI",
    "CliSubcommandTests": "Interactive CLI & TUI",
    "ClipboardServiceTests": "Interactive CLI & TUI",
    "ConsoleColorWriterTests": "Interactive CLI & TUI",
    "RuntimeEnvironmentServiceTests": "Interactive CLI & TUI",
    "AiUserStoryWorkItemFlowTests": "Workflow & Formatting",
    "DescriptionFormatterTests": "Workflow & Formatting",
    "GoalExpansionSynthesizerTests": "Workflow & Formatting",
    "JiraBacklogFormatterTests": "Workflow & Formatting",
    "MarkdownOutcomeRendererTests": "Workflow & Formatting",
    "PromptTemplateServiceTests": "Workflow & Formatting",
    "RawDataCollectorTests": "Workflow & Formatting",
    "CliLoggingTests": "Workspace & Telemetry",
    "CliSettingsServiceTests": "Workspace & Telemetry",
    "WorkspacePathServiceTests": "Workspace & Telemetry",
    "GitHubProjectSyncContractTests": "Release & Contracts",
    "NuGetHardeningContractTests": "Release & Contracts",
    "ReleaseBinaryContractTests": "Release & Contracts",
    "Tweaks15MilestoneTests": "Release & Contracts",
}

LAYER_ORDER = {"Unit": 0, "Contract": 1, "Integration": 2}
DOMAIN_ORDER = {
    "AI Providers & Models": 0,
    "Interactive CLI & TUI": 1,
    "Workflow & Formatting": 2,
    "Workspace & Telemetry": 3,
    "Release & Contracts": 4,
    "End-to-End Integration": 5,
    "Additional Suites": 6,
}


def resolve_layer(full_class: str, short_class: str) -> str:
    lower_full = full_class.lower()
    if ".integration." in lower_full or lower_full.endswith(".integration"):
        return "Integration"
    if short_class.endswith("ContractTests"):
        return "Contract"
    return "Unit"


def resolve_domain(short_class: str, layer: str) -> str:
    if short_class in DOMAIN_MAP:
        return DOMAIN_MAP[short_class]
    lower = short_class.lower()
    if layer == "Contract" or "contract" in lower:
        return "Release & Contracts"
    if any(k in lower for k in ("gemini", "openai", "grok", "ai", "model", "apikey")):
        return "AI Providers & Models"
    if any(k in lower for k in ("cli", "menu", "subcommand", "clipboard", "color", "runtime")):
        return "Interactive CLI & TUI"
    if any(k in lower for k in ("workspace", "setting", "logging")):
        return "Workspace & Telemetry"
    if any(k in lower for k in ("workflow", "formatter", "renderer", "prompt", "synthesizer", "collector")):
        return "Workflow & Formatting"
    if layer == "Integration":
        return "End-to-End Integration"
    return "Additional Suites"


def parse_duration_ms(duration_str: str) -> float:
    if not duration_str or ":" not in duration_str:
        return 0.0
    try:
        hours, minutes, seconds = duration_str.split(":")
        return (int(hours) * 3600 + int(minutes) * 60 + float(seconds)) * 1000.0
    except ValueError:
        return 0.0


def format_duration(total_ms: float) -> str:
    if total_ms < 1000.0:
        return f"{total_ms:.0f} ms"
    return f"{total_ms / 1000.0:.2f} s"


def format_display_name(raw_name: str, fallback_class: str) -> str:
    paren_idx = raw_name.find("(")
    prefix = raw_name[:paren_idx] if paren_idx != -1 else raw_name
    suffix = raw_name[paren_idx:] if paren_idx != -1 else ""
    if "." in prefix:
        parts = prefix.rsplit(".", 2)
        if len(parts) >= 2:
            prefix = f"{parts[-2]}.{parts[-1]}"
    elif fallback_class and not prefix.startswith(fallback_class + "."):
        prefix = f"{fallback_class}.{prefix}"
    return prefix.replace("_", " ") + suffix


def derive_class_names(raw_name: str, trx_class_name: str) -> tuple[str, str]:
    full_class = trx_class_name.split(",")[0].strip() if trx_class_name else ""
    if not full_class:
        prefix = raw_name.split("(", 1)[0]
        if "." in prefix:
            full_class = prefix.rsplit(".", 1)[0]
    short_class = full_class.rsplit(".", 1)[-1] if full_class else "UnknownSuite"
    return full_class, short_class


def status_label_and_color(p: int, f: int, s: int) -> tuple[str, str, str]:
    if f > 0:
        return "[FAIL]", "FAIL", RED
    if p == 0 and s > 0:
        return "[SKIP]", "SKIP", YELLOW
    return "[PASS]", "PASS", GREEN


tree = ET.parse(trx_path)
root = tree.getroot()
ns = root.tag.split("}", 1)[0] + "}" if root.tag.startswith("{") else ""

unit_tests = {}
for ut in root.findall(f".//{ns}UnitTest"):
    uid = ut.attrib.get("id", "")
    tm = ut.find(f"{ns}TestMethod")
    class_name = tm.attrib.get("className", "") if tm is not None else ""
    unit_tests[uid] = class_name

records = []
total_passed = 0
total_failed = 0
total_skipped = 0
total_other = 0
total_ms = 0.0

for res in root.findall(f".//{ns}UnitTestResult"):
    raw_name = res.attrib.get("testName", "UnknownTest")
    test_id = res.attrib.get("testId", "")
    outcome = res.attrib.get("outcome", "Unknown")
    dur_ms = parse_duration_ms(res.attrib.get("duration", ""))
    total_ms += dur_ms

    trx_class = unit_tests.get(test_id, "")
    full_class, short_class = derive_class_names(raw_name, trx_class)
    layer = resolve_layer(full_class, short_class)
    domain = resolve_domain(short_class, layer)
    display_name = format_display_name(raw_name, short_class)

    norm_outcome = outcome.lower()
    if norm_outcome == "passed":
        status = "passed"
        badge_text = "[PASS]"
        badge_color = GREEN
        total_passed += 1
    elif norm_outcome == "failed":
        status = "failed"
        badge_text = "[FAIL]"
        badge_color = RED
        total_failed += 1
    elif norm_outcome in ("notexecuted", "skipped", "inconclusive"):
        status = "skipped"
        badge_text = "[SKIP]"
        badge_color = YELLOW
        total_skipped += 1
    else:
        status = "skipped"
        badge_text = f"[{outcome.upper()}]"
        badge_color = YELLOW
        total_other += 1

    error_msg = ""
    if status == "failed":
        err_node = res.find(f".//{ns}ErrorInfo/{ns}Message")
        if err_node is not None and err_node.text:
            lines = [ln.strip() for ln in err_node.text.splitlines() if ln.strip()]
            if lines:
                joined = " | ".join(lines[:2])
                error_msg = joined if len(joined) <= 180 else joined[:177] + "..."

    records.append({
        "raw_name": raw_name,
        "display_name": display_name,
        "full_class": full_class,
        "short_class": short_class,
        "layer": layer,
        "domain": domain,
        "status": status,
        "badge_text": badge_text,
        "badge_color": badge_color,
        "duration_ms": dur_ms,
        "error_msg": error_msg,
    })

total_tests = len(records)
total_suites = len({r["short_class"] for r in records})


def aggregate(items):
    p = sum(1 for r in items if r["status"] == "passed")
    f = sum(1 for r in items if r["status"] == "failed")
    s = sum(1 for r in items if r["status"] == "skipped")
    dur = sum(r["duration_ms"] for r in items)
    return {"passed": p, "failed": f, "skipped": s, "total": len(items), "duration_ms": dur}


def render_table_rows(label_width: int, title: str, rows_data, subtotal=None, subtotal_label: str = ""):
    print()
    print(f"  {BOLD}{CYAN}{title}{RESET}")
    header = (
        f"  {'Suite / Group':<{label_width}}  {'Status':<6}  "
        f"{'Pass':>5}  {'Fail':>5}  {'Skip':>5}  {'Total':>5}  {'Duration':>9}"
    )
    sep = (
        f"  {'-' * label_width}  {'------'}  "
        f"{'-----'}  {'-----'}  {'-----'}  {'-----'}  {'---------'}"
    )
    print(header)
    print(f"{DIM}{sep}{RESET}")
    for name, st in rows_data:
        badge, status_word, col = status_label_and_color(st["passed"], st["failed"], st["skipped"])
        shown_name = name if len(name) <= label_width - 7 else name[: label_width - 10] + "..."
        fail_col = RED if st["failed"] > 0 else DIM
        skip_col = YELLOW if st["skipped"] > 0 else DIM
        print(
            f"  {col}{badge}{RESET} {shown_name:<{label_width - 7}}  {col}{status_word:<6}{RESET}  "
            f"{GREEN}{st['passed']:>5}{RESET}  {fail_col}{st['failed']:>5}{RESET}  "
            f"{skip_col}{st['skipped']:>5}{RESET}  {st['total']:>5}  {DIM}{format_duration(st['duration_ms']):>9}{RESET}"
        )
    if subtotal is not None:
        _, sub_word, sub_col = status_label_and_color(subtotal["passed"], subtotal["failed"], subtotal["skipped"])
        sub_label = subtotal_label or f"Subtotal ({title})"
        shown_sub = sub_label if len(sub_label) <= label_width else sub_label[: label_width - 3] + "..."
        print(f"{DIM}{sep}{RESET}")
        print(
            f"  {BOLD}{shown_sub:<{label_width}}{RESET}  {sub_col}{sub_word:<6}{RESET}  "
            f"{subtotal['passed']:>5}  {subtotal['failed']:>5}  {subtotal['skipped']:>5}  "
            f"{subtotal['total']:>5}  {format_duration(subtotal['duration_ms']):>9}"
        )


print()
print("====================================================================================")
mode_labels = {
    "hybrid": "Layer -> Class",
    "layer": "Layer",
    "class": "Class",
    "domain": "Functional Domain",
}
print(f"  {BOLD}Test Report — Grouped Summary ({mode_labels[group_by]}){RESET}")
print("====================================================================================")

md_lines = [
    f"## SmartBacklogAssistant Test Report ({configuration})",
    "",
    f"- **Outcome:** {'PASSED' if total_failed == 0 else 'FAILED'} | **Passed:** {total_passed} | **Failed:** {total_failed} | **Skipped:** {total_skipped} | **Total:** {total_tests} | **Suites:** {total_suites} | **Duration:** {format_duration(total_ms)} | **Grouping:** `{group_by}`",
    "",
]

all_group_labels = [r["short_class"] for r in records] + [
    "Subtotal (Integration)", "Release & Contracts", "End-to-End Integration", "Interactive CLI & TUI"
]
max_name_len = max([34] + [len(x) + 7 for x in all_group_labels])
label_width = min(max_name_len, 46)

if group_by == "hybrid":
    md_lines.append("| Layer | Suite | Status | Passed | Failed | Skipped | Total | Duration |")
    md_lines.append("|---|---|---|---:|---:|---:|---:|---:|")
    by_layer = defaultdict(list)
    for r in records:
        by_layer[r["layer"]].append(r)
    for layer_name in sorted(by_layer.keys(), key=lambda x: (LAYER_ORDER.get(x, 99), x)):
        layer_items = by_layer[layer_name]
        by_class = defaultdict(list)
        for item in layer_items:
            by_class[item["short_class"]].append(item)
        class_rows = []
        for cls_name in sorted(by_class.keys(), key=lambda c: (0 if any(x["status"] == "failed" for x in by_class[c]) else 1, c.lower())):
            st = aggregate(by_class[cls_name])
            class_rows.append((cls_name, st))
            _, status_word, _ = status_label_and_color(st["passed"], st["failed"], st["skipped"])
            md_lines.append(
                f"| {layer_name} | `{cls_name}` | {status_word} | {st['passed']} | {st['failed']} | {st['skipped']} | {st['total']} | {format_duration(st['duration_ms'])} |"
            )
        layer_stats = aggregate(layer_items)
        render_table_rows(label_width, f"[{layer_name}] ({len(by_class)} suites)", class_rows, subtotal=layer_stats, subtotal_label=f"Subtotal ({layer_name})")
        _, sub_word, _ = status_label_and_color(layer_stats["passed"], layer_stats["failed"], layer_stats["skipped"])
        md_lines.append(
            f"| **{layer_name} Subtotal** | **{len(by_class)} suites** | **{sub_word}** | **{layer_stats['passed']}** | **{layer_stats['failed']}** | **{layer_stats['skipped']}** | **{layer_stats['total']}** | **{format_duration(layer_stats['duration_ms'])}** |"
        )
elif group_by == "layer":
    md_lines.append("| Layer | Status | Passed | Failed | Skipped | Total | Duration |")
    md_lines.append("|---|---|---:|---:|---:|---:|---:|")
    by_layer = defaultdict(list)
    for r in records:
        by_layer[r["layer"]].append(r)
    rows_data = []
    for layer_name in sorted(by_layer.keys(), key=lambda x: (LAYER_ORDER.get(x, 99), x)):
        st = aggregate(by_layer[layer_name])
        rows_data.append((layer_name, st))
        _, status_word, _ = status_label_and_color(st["passed"], st["failed"], st["skipped"])
        md_lines.append(
            f"| {layer_name} | {status_word} | {st['passed']} | {st['failed']} | {st['skipped']} | {st['total']} | {format_duration(st['duration_ms'])} |"
        )
    render_table_rows(label_width, "[Layers]", rows_data)
elif group_by == "class":
    md_lines.append("| Suite | Status | Passed | Failed | Skipped | Total | Duration |")
    md_lines.append("|---|---|---:|---:|---:|---:|---:|")
    by_class = defaultdict(list)
    for r in records:
        by_class[r["short_class"]].append(r)
    rows_data = []
    for cls_name in sorted(by_class.keys(), key=lambda c: (0 if any(x["status"] == "failed" for x in by_class[c]) else 1, c.lower())):
        st = aggregate(by_class[cls_name])
        rows_data.append((cls_name, st))
        _, status_word, _ = status_label_and_color(st["passed"], st["failed"], st["skipped"])
        md_lines.append(
            f"| `{cls_name}` | {status_word} | {st['passed']} | {st['failed']} | {st['skipped']} | {st['total']} | {format_duration(st['duration_ms'])} |"
        )
    render_table_rows(label_width, f"[Test Classes] ({len(by_class)} suites)", rows_data)
elif group_by == "domain":
    md_lines.append("| Domain | Status | Passed | Failed | Skipped | Total | Duration |")
    md_lines.append("|---|---|---:|---:|---:|---:|---:|")
    by_domain = defaultdict(list)
    for r in records:
        by_domain[r["domain"]].append(r)
    rows_data = []
    for dom in sorted(by_domain.keys(), key=lambda d: (0 if any(x["status"] == "failed" for x in by_domain[d]) else 1, DOMAIN_ORDER.get(d, 99), d)):
        st = aggregate(by_domain[dom])
        rows_data.append((dom, st))
        _, status_word, _ = status_label_and_color(st["passed"], st["failed"], st["skipped"])
        md_lines.append(
            f"| {dom} | {status_word} | {st['passed']} | {st['failed']} | {st['skipped']} | {st['total']} | {format_duration(st['duration_ms'])} |"
        )
    render_table_rows(label_width, f"[Functional Domains] ({len(by_domain)} domains)", rows_data)

if verbose:
    print()
    print("-------------------- Test Results (Grouped Per-Test Breakdown) --------------------")
    grouped_tests = defaultdict(list)
    for r in records:
        key = r["domain"] if group_by == "domain" else (r["layer"] if group_by == "layer" else f"[{r['layer']}] {r['short_class']}")
        grouped_tests[key].append(r)
    if group_by == "domain":
        ordered_keys = sorted(grouped_tests.keys(), key=lambda d: (DOMAIN_ORDER.get(d, 99), d))
    elif group_by == "layer":
        ordered_keys = sorted(grouped_tests.keys(), key=lambda l: (LAYER_ORDER.get(l, 99), l))
    elif group_by == "class":
        ordered_keys = sorted(grouped_tests.keys(), key=lambda k: k.split("] ", 1)[-1].lower())
    else:
        ordered_keys = sorted(
            grouped_tests.keys(),
            key=lambda k: (LAYER_ORDER.get(k.split("]", 1)[0].lstrip("["), 99), k.lower()),
        )
    md_lines.extend(["", "<details>", f"<summary>Per-Test Breakdown ({total_tests} tests)</summary>", ""])
    for grp_key in ordered_keys:
        grp_items = sorted(grouped_tests[grp_key], key=lambda r: (0 if r["status"] == "failed" else 1, r["display_name"].lower()))
        print(f"\n  {BOLD}{grp_key}{RESET} ({len(grp_items)} tests)")
        md_lines.append(f"#### {grp_key} ({len(grp_items)} tests)")
        for item in grp_items:
            dur = format_duration(item["duration_ms"])
            print(f"    {item['badge_color']}{item['badge_text']}{RESET} {item['display_name']} {DIM}({dur}){RESET}")
            md_lines.append(f"- `{item['badge_text']}` {item['display_name']} ({dur})")
    md_lines.extend(["", "</details>"])

failed_records = [r for r in records if r["status"] == "failed"]
if failed_records:
    print()
    print(f"  {BOLD}{RED}{ICON_FAIL} Failed Tests ({len(failed_records)}):{RESET}")
    md_lines.extend(["", f"### Failed Tests ({len(failed_records)})", ""])
    for item in failed_records:
        dur = format_duration(item["duration_ms"])
        print(f"    {RED}[FAIL] {ICON_FAIL}{RESET} {item['display_name']} {DIM}({dur}){RESET}")
        if item["error_msg"]:
            print(f"           {DIM}Reason: {item['error_msg']}{RESET}")
            md_lines.append(f"- `{item['display_name']}` ({dur}) — `{item['error_msg']}`")
        else:
            md_lines.append(f"- `{item['display_name']}` ({dur})")

if top_slowest > 0 and records:
    slowest = sorted(records, key=lambda r: (-r["duration_ms"], r["display_name"].lower()))[:top_slowest]
    print()
    print(f"  {BOLD}Slowest Tests (Top {len(slowest)}):{RESET}")
    md_lines.extend(["", f"### Slowest Tests (Top {len(slowest)})", "", "| # | Test | Layer | Duration |", "|---:|---|---|---:|"])
    for idx, item in enumerate(slowest, start=1):
        dur = format_duration(item["duration_ms"])
        print(f"    {idx}. {item['badge_color']}{item['badge_text']}{RESET} {item['display_name']} {DIM}({dur}){RESET}")
        md_lines.append(f"| {idx} | `{item['display_name']}` | {item['layer']} | {dur} |")

print()
print("====================================================================================")
summary_color = GREEN if total_failed == 0 else RED
summary_icon = ICON_FAIL if total_failed > 0 else (ICON_WARN if total_skipped > 0 else ICON_OK)
print(
    f"  {summary_icon} Summary: {summary_color}Passed: {total_passed}{RESET}, "
    f"{RED if total_failed else DIM}Failed: {total_failed}{RESET}, "
    f"{YELLOW if total_skipped else DIM}Skipped: {total_skipped}{RESET}, "
    f"{CYAN}Total: {total_tests}{RESET} "
    f"{DIM}| Suites: {total_suites} | Duration: {format_duration(total_ms)}{RESET}"
)
if not verbose:
    print(f"  {DIM}View: --group-by {group_by} (options: hybrid, layer, class, domain) | Run with --verbose for per-test lines{RESET}")
else:
    print(f"  {DIM}View: --group-by {group_by} --verbose{RESET}")
print("====================================================================================")

markdown_content = "\n".join(md_lines) + "\n"
if markdown_path:
    out_dir = os.path.dirname(os.path.abspath(markdown_path))
    if out_dir:
        os.makedirs(out_dir, exist_ok=True)
    with open(markdown_path, "w", encoding="utf-8") as fh:
        fh.write(markdown_content)

if step_summary_path:
    with open(step_summary_path, "a", encoding="utf-8") as fh:
        fh.write(markdown_content)

if total_failed > 0:
    sys.exit(1)
PY
  if [[ "$TEST_EXIT" -eq 0 && "$REPORT_EXIT" -ne 0 ]]; then
    TEST_EXIT="$REPORT_EXIT"
  fi
else
  echo ""
  echo "${C_BOLD}${C_CYAN}==================== Test Results (POSIX Fallback Summary) ====================${C_RESET}"
  grep -o '<UnitTestResult [^>]*>' "$TRX_FILE" | while IFS= read -r tag; do
    name="$(printf '%s' "$tag" | sed -n 's/.*testName="\([^"]*\)".*/\1/p')"
    outcome="$(printf '%s' "$tag" | sed -n 's/.*outcome="\([^"]*\)".*/\1/p')"
    case "$outcome" in
      Passed) label="${C_GREEN}[PASS] ✅${C_RESET}" ;;
      Failed) label="${C_RED}[FAIL] ❌${C_RESET}" ;;
      *) label="${C_YELLOW}[$outcome] ⚠️${C_RESET}" ;;
    esac
    if [[ "$VERBOSE_TESTS" == "true" || "$outcome" == "Failed" ]]; then
      printf '  %s %s\n' "$label" "$name"
    fi
  done
  total_count="$(grep -c '<UnitTestResult ' "$TRX_FILE" || true)"
  fail_count="$(grep -c 'outcome="Failed"' "$TRX_FILE" || true)"
  pass_count="$(grep -c 'outcome="Passed"' "$TRX_FILE" || true)"
  echo "===================================================================================="
  if [[ "${fail_count:-0}" -gt 0 ]]; then
    echo "  ${C_RED}❌ Summary: Passed: $pass_count, Failed: $fail_count, Total: $total_count${C_RESET}"
  else
    echo "  ${C_GREEN}✅ Summary: Passed: $pass_count, Failed: $fail_count, Total: $total_count${C_RESET}"
  fi
  echo "===================================================================================="
fi

exit "$TEST_EXIT"
