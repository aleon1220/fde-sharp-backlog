# CLI Subcommands (`uv` Style — Headless Execution)

Run `SmartBacklogAssistant` non-interactively via verb-driven subcommands, Linux `stdout`/`stderr` piping, and per-command `--help`.

## Binary vs. Source Invocation

* **Standalone Binary (`backlog`):** All examples below use the installed `backlog` (`SmartBacklogAssistant`) release binary.
* **Source Build Equivalent:** When running from a git checkout without installing the binary, substitute `dotnet run --project src/SmartBacklogAssistant --` for `backlog`.
* **Native Linux Workspace:** Export `SBA_WORKSPACE_ROOT="$HOME/workspace"` (or pass `-w <path>`) on non-WSL2 Linux hosts.

```bash
export SBA_WORKSPACE_ROOT="$HOME/workspace"

# Standalone binary vs. .NET 10 source equivalent
backlog status
dotnet run --project src/SmartBacklogAssistant -- status
```

## 1. Draft Backlog Items (`draft` / `add`)

* **Format Selection (`-t, --type`):** Generate `Type01` (`01`, User Story + Given/When/Then), `Type02` (`02`, Schedule Item with Title + Description), or `both`.
* **Goal Enrichment (`-d, --details`, `--search`):** Supply extra scope details with `-d`, enable live Google Search grounding with `--search`, or run deterministically with `--offline`. In offline mode, bullets, numbered lines, or `;`-separated clauses in `-d` become the Suggested Actions list, and the result respects the active verbosity budget (`--minimalistic` 25, default 57, `--detailed` 95 words).
* **Safe Terminal Preview (`--preview` / `--dry-run`):** Render the unified outcome table in the terminal without writing files to `./out`.
* **Pre-Egress Security Guard (`--strict-egress` / `--allow-sensitive`):** Live AI runs automatically scan inputs for embedded credentials; pass `--strict-egress` to fail closed before egress (if secrets or `SBA_MAX_INPUT_BYTES` truncation occur), or `--allow-sensitive` to override intentionally.

```bash
# Quick-draft Type 01 (User Story + GWT), Type 02 (Schedule Item), or both
backlog draft "Implement OAuth2 PKCE Login" --type 01 --preview --offline
backlog draft "Check Geocaching 2026 hiding movie theme" -t 02 -d "Include rules and dates" --search
backlog draft "Implement OAuth2 PKCE Login" -t 01 --provider openai --gateway-url https://api.openai.com/v1 --wire-api responses --preview
backlog draft "Add API Rate Limiter" -t 01 --provider grok -m grok-4.7 --preview --offline
backlog draft "Add Redis Distributed Cache" --type both --json --offline
```

## 2. Process Discovery Files (`process` / `run`)

* **Batch or Targeted Processing:** Pass `all` (default) to process all `.txt`/`.md` files in `./in`, or specify a single filename / `@filename` context mention.
* **Bounded Ingestion & Terminal Sanitization (`SBA_MAX_INPUT_BYTES`):** [`RawDataCollector`](../../src/SmartBacklogAssistant/Services/RawDataCollector.cs) caps reads at `256 KB` by default (configurable via `SBA_MAX_INPUT_BYTES`) and strips ANSI/VT escape sequences, C0/C1 controls, and Unicode bidirectional overrides before rendering or prompt assembly.
* **Consistent Timestamped Artifacts:** Outputs written inside `./out` use standardized collision-safe `yyyy-MM-dd_HHmm-<concise-name>-goal.md` filenames; pass `--latest-pointer` (or `backlog config --latest-pointer on`) if you also want canonical `jira-backlog-item.md` (and `jira-backlog-item.json` when `--json` is active) updated to point to the latest generated outcome.
* **Dual Export (`--json`):** Emit `.json` artifacts alongside `.md` files in `./out`.
* **Multi-Story Decomposition & Priority (`--multi`):** Pass `--multi` on `process` or `draft` to decompose noisy transcripts or specs into N distinct prioritized (`P0`–`P3`) stories persisted with collision-safe filenames and `**Priority:**` badges while keeping default runs single-ticket backward compatible.
* **Per-Provider Timeouts, Cancellation (`Ctrl+C` -> Exit `130`) & Batch Failover (`--timeout`, `--fallback-provider`):** Every live HTTP and Copilot SDK call enforces a bounded timeout (default `120s`, configured via `--timeout <seconds>`, `SBA_PROVIDER_TIMEOUT_SECONDS`, or `backlog config --timeout <seconds>`). Pressing `Ctrl+C` cancels active requests cleanly and restores terminal cursor visibility with exit code `130`. In `process all`, passing `--fallback-provider <offline|manual|gemini|copilot-sdk|openai|grok|azure|claude>` activates a batch circuit breaker (`SBA_CIRCUIT_BREAKER_THRESHOLD`, default `2`) so consecutive eligible outages route items to the fallback target and bypass the stalled primary for remaining files.
* **SRE Telemetry & Run Audit Manifests (`--metrics`, `--audit-out <path>`):** Pass `--metrics` (or `-V`/`--verbose`) to display per-stage timings (`Collect`, `Ground`, `Expand`, `Generate`, `FormatSave`), provider-reported token counts, and reference USD cost estimates; pass `--audit-out <path>` to persist a secret-redacted JSON manifest matching [`schemas/run-audit.schema.json`](../../schemas/run-audit.schema.json) without storing raw credentials or note text.

```bash
# Preview all queued ./in discovery files without writing to disk
backlog process all --dry-run --offline

# Extract multiple prioritized (P0-P3) stories from a discovery transcript
backlog process sprint-discovery.txt --multi --json --offline

# Process a specific file with Copilot SDK, OpenAI Gateway, or xAI Grok and dual .md + .json output
backlog process raw-notes.txt -t 01 --provider copilot-sdk --json
backlog process raw-notes.txt -t 01 --provider openai --gateway-url https://api.openai.com/v1 --wire-api chat
backlog process raw-notes.txt -t 01 --provider grok --offline

# Enforce request timeout and automatic batch circuit-breaker failover to offline synthesis
backlog process all --provider gemini --timeout 45 --fallback-provider offline

# Emit SRE stage metrics and persist a secret-redacted run audit manifest
backlog draft "Harden CI Telemetry" --metrics --audit-out ./out/run-audit.json --offline

# Enforce fail-closed pre-egress credential/size checks or override intentionally
backlog process all --provider openai --strict-egress
backlog process all --provider openai --strict-egress --allow-sensitive
```

## 3. Preview, Interactive Selection & Linux Piping (`preview` / `view`)

* **Unified Table & JSON Preview:** Read and render any saved `./out/*.md` or `./out/*.json` outcome (`latest`, filename, or `--json`) with paired `[.md + .json]` status badges shown in interactive pickers.
* **Clipboard & Field Copy (`--copy`):** Copy `simple` (`Title / --- / Description`), `clean` (unbordered plain text), `raw` (bordered table or JSON), `md` (Markdown), `json` (saved or paired `.json`), or individual Jira fields (`title`, `story`, `desc`, `ac`, `alt1..alt3`) via `wl-copy`, `xclip`, `xsel`, or ANSI `OSC 52` (`SBA_OSC52=1`).
* **Clean `stdout` Piping (`--select`):** Interactive prompts route to `stderr` so `stdout` can be piped directly into Linux CLI tools (`jq`, `xargs`, `gh issue create`) with `2>/dev/null`.

```bash
# Preview latest saved Markdown or JSON outcome and copy formats to clipboard
backlog preview latest
backlog preview --json latest
backlog preview latest --copy json
backlog preview latest --copy simple
backlog preview latest --copy title

# Interactive fuzzy selector with clean stdout piping (prompts go to stderr)
backlog preview --select
TITLE="$(backlog preview latest --copy title 2>/dev/null)"
```

## 4. Workspace Configuration (`config`)

* **Persisted Settings (`settings.json`):** Configure default JSON export, optional `jira-backlog-item.md` latest pointer (`--latest-pointer`), custom `./in` and `./out` directories, CLI theme (`agy`, `uv`, `kubectl`), active provider, default request timeout (`--timeout`), verbosity (`min`, `bal`, `det`), and log level.
* **Pretty-Print Inspection (`--show`):** Run `backlog config --show` (or `/config --show` in the REPL, or `[7] View settings.json` in Workspace & Settings) to print both the workspace configuration summary table and pretty-printed `settings.json` (showing effective defaults when the file has not yet been written).
* **Colorized JSON View:** `settings.json` and every JSON preview (`[3] Preview`, `/preview --json`, `backlog preview --json`) render inside a framed section with a status/path line and syntax colors (keys follow the theme accent, strings/`true` green, `false` yellow, numbers magenta, `null` and punctuation gray). Redirected or `TERM=dumb` output stays plain, indented JSON with no ANSI codes.

```bash
# Persist workspace settings in $SBA_WORKSPACE_ROOT/smart-backlog-assistant/settings.json
backlog config --json on --latest-pointer on --in ./in --out ./out --theme uv --provider copilot-sdk --verbosity bal --log-level info --log-format text
backlog config --provider grok --model grok-4.7 --timeout 60
backlog config --provider openai --gateway-url https://openai.vocareum.com/v1 --wire-api chat -m gpt-4o
backlog config --show
```

## 5. AI Provider API Key Management (`keys` / `key`)

* **Masked Key Lifecycle:** Enter keys interactively with `*` keystroke masking, validate format/prefix rules offline, verify live against provider endpoints (`--verify`), persist across CLI invocations with `--scope user` (Windows User env or encrypted Linux `tmpfs` RAM via [`LinuxUserMemoryKeyStore`](../../src/SmartBacklogAssistant/Services/LinuxUserMemoryKeyStore.cs)), or clear session/user keys (`--scope session|all`).

```bash
# Inspect masked key status across all 6 API-key providers (table or JSON)
backlog keys status
backlog keys status --json

# Set, validate, live-verify, or clear provider keys (works across CLI runs on Windows & Linux)
backlog keys set gemini
backlog keys set grok --verify
backlog keys set openai --verify --scope user
backlog keys set openai --gateway-url https://openai.vocareum.com/v1 --verify
backlog keys set azure --gateway-url https://<resource>.openai.azure.com --verify
backlog keys validate claude
backlog keys verify all
backlog keys clear openai --scope all
```

## 6. Diagnostic `stderr` Logging, Provider Badges & Pre-Flight Status (`status` / `doctor`)

* **`stderr` Isolation & Provider Badges:** All logs write to `stderr` (`--log-level <trace..none>`, `--log-format <text|json>`) with automatic secret redaction, while `stdout` diagnostic tables and `AI Provider Matrix:` rows display each provider's ANSI-colored icon or ASCII-fallback badge alongside bundled SVGs under `assets/badges/`.
* **Offline Diagnostics vs. Live Probes (`--verify`):** `backlog status` (and `doctor`) stays 100% offline by default while running `<1ms` key-format and cross-provider mismatch checks; pass `--verify` (and optional `--timeout <seconds>`) to probe configured providers live.

```bash
# Inspect workspace paths, bundled prompts, provider badges, and 7-provider AI readiness matrix (offline)
backlog status

# Run opt-in live authentication checks across configured AI providers (or a single --provider)
backlog status --verify --timeout 30

# Capture structured NDJSON debug telemetry to a file while keeping terminal stdout clean
backlog draft "Audit OAuth2 Flows" --preview --offline --log-level debug --log-format json 2> sba-debug.jsonl
SBA_LOG_LEVEL=debug SBA_LOG_FORMAT=json backlog status 2>> sba-debug.jsonl
```

## 7. Upstream Prompt Discovery & Dynamic Composition (`prompts` / `--prompt-source`)

* **Upstream Connector & ETag/TTL Cache:** `backlog prompts list` and `backlog prompts sync` inspect curated Markdown prompts from [`aleon1220/fde-AI-prompts`](https://github.com/aleon1220/fde-AI-prompts) (customizable via `--prompt-repo <owner/repo>` and `--prompt-branch <ref>`), parsing `<details><summary>`, `<fieldset><legend>`, `## Heading` fenced blocks, and blockquote templates while skipping `README`/`CATALOG`/empty stubs.
* **Dynamic Prompt Composition (`--prompt-source` & `--prompt-ref`):** Pass `--prompt-source <local|remote|auto>` (and optional `--prompt-ref <path>`) to `backlog process` or `backlog draft` to automatically route transcripts (`meetings/*`), PDFs (`pdfs/pdf-ops.md`), and migration specs (`software-development-lifecycle/*`) into `DynamicUserStoryPromptComposer`, blending domain instructions with Zero-Hallucination guardrails, `OutcomeVerbosity` word budgets, and `Type01`/`Type02` schemas — gracefully falling back to local `prompts/*.md` when offline or uncached.
* **Resilient Sync & Offline Fallback:** Cached prompt indexes live under `<workspace>/smart-backlog-assistant/prompt-cache/` with a 60m TTL and HTTP `If-None-Match` (`304 Not Modified`) revalidation; pass `--refresh-prompts` to revalidate immediately, `--offline` to read only local cache, and `--json` for machine-readable output.

```bash
# Sync and list cached prompts from aleon1220/fde-AI-prompts@main
backlog prompts sync --refresh-prompts
backlog prompts list --json

# Compose dynamically from matching upstream domain prompts (falls back cleanly when offline)
backlog process teams-transcript.txt --prompt-source auto --multi --json
backlog draft "Migrate Redis Cluster" --prompt-source remote --prompt-ref service-migration-analysis-prompts.md --type 01 --preview

# Inspect cached prompts completely offline or target a custom fork/branch
backlog prompts list --offline
backlog prompts sync --prompt-repo aleon1220/fde-AI-prompts --prompt-branch main
```

## 8. Semantic Exit Codes (CI/CD Automation)

* Headless subcommands emit deterministic process exit codes documented in `backlog --help`:
  * **`0`:** Success (`process`, `draft`, `preview`, `status`, `keys`, `config`, `models`, `prompts`, `version`).
  * **`1`:** Runtime, filesystem I/O, `--strict-egress` guard, or upstream AI provider / uncached sync failure (HTTP 4xx/5xx or request timeout).
  * **`2`:** Invalid CLI arguments, unknown flags, invalid option ranges (`--timeout`, `--log-level`, `--fallback-provider`, `--prompt-repo`, `--prompt-branch`, `--prompt-source`), or offline key-format validation failure.
  * **`3`:** Missing required AI provider API key or token in `--non-interactive` mode.
  * **`130`:** Interrupted by user (`Ctrl+C` / cooperative cancellation).

```bash
# Inspect semantic exit codes in CI scripts
set +e
backlog draft "Verify Auth Flow" --provider gemini --non-interactive
case $? in
  0) echo "Success" ;;
  2) echo "Fix invalid CLI syntax or configuration" ;;
  3) echo "Provide GEMINI_API_KEY or pass --offline" ;;
  130) echo "Interrupted" ;;
  *) echo "Runtime or upstream provider error" ;;
esac
```

## Aliases, Version & Per-Command Help

* **Aliases:** `run` (`process`), `add` (`draft`), `doctor` (`status`), `view` (`preview`), `key` (`keys`), `prompt` (`prompts`), `menu`/`tui`, and `version` (prints build version, `.NET` runtime, and OS architecture).
* **Command Help:** Run `backlog <command> --help` (e.g., `backlog draft --help`, `backlog keys --help`, `backlog preview --help`, `backlog status --help`, `backlog prompts --help`) for command-specific flags.

See also: [interactive-repl.md](interactive-repl.md) · [providers.md](../configuration/providers.md) · [logging-and-secrets.md](../configuration/logging-and-secrets.md) · [workspace.md](../configuration/workspace.md) · [archive.md](../archive.md)

