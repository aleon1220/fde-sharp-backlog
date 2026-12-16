# Configurable Logging & Secret Hygiene

Diagnostic `stderr` logging, secret redaction rules, and interactive `*`-masked API key management.

## Configurable Logging (`stderr` & Secret Redaction)

Diagnostic telemetry uses `Microsoft.Extensions.Logging` (`LogLevel`: `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`, `None`/`Quiet`), routed exclusively to `stderr` so `stdout` artifacts and piped selections (`preview --select`) stay uncorrupted:

* **Precedence Order:** `--log-level` → `--verbose`/`-V` (`Debug`) or `--quiet`/`-q` (`None`) → `SBA_LOG_LEVEL` → `settings.json` (`logLevel`) → `Warning` (default).
* **Output Formats:** Timestamped `text` (default) or structured NDJSON (`--log-format json` / `SBA_LOG_FORMAT=json` / `settings.json`).
* **Automatic Secret Redaction ([`SecretRedactor`](../../src/SmartBacklogAssistant/Services/SecretRedactor.cs)):**
  * Masks Gemini keys (`AIza...`), OpenAI Gateway keys (`OPENAI_API_KEY` / `sk-...`), xAI Grok keys (`XAI_API_KEY` / `GROK_API_KEY` / `xai-...`), and Anthropic keys (`sk-ant-...`).
  * Masks GitHub/Copilot tokens (`ghp_`, `gho_`, `github_pat_`) and GitHub Project tokens (`PROJECT_TOKEN`, `GH_PROJECT_TOKEN`).
  * Masks NuGet feed tokens (`NUGET_AUTH_TOKEN`, `VSS_NUGET_ACCESSTOKEN`), Azure keys, `Authorization: Bearer` / `Basic`, standalone `Bearer <token>`, `Ocp-Apim-Subscription-Key`, and `api-key` headers via `GeminiSecretProvider.MaskKey` (`****<last4>`) across `stderr` logs (including nested `InnerException`s), `TerminalUx.WriteActionableError` (`error:` + `hint:`), REPL warnings, and upstream HTTP error responses.

```bash
# 1. Stream Debug logs as timestamped text to stderr during a draft preview
backlog draft "Audit OAuth2 Flows" --preview --offline --log-level debug

# 2. Capture structured NDJSON trace telemetry to a file while keeping stdout clean
SBA_LOG_LEVEL=debug SBA_LOG_FORMAT=json backlog status 2> sba-debug.jsonl
backlog preview latest --copy title --log-level trace --log-format json 2>> sba-debug.jsonl

# 3. Inspect captured NDJSON diagnostic lines
cat sba-debug.jsonl
```

## Interactive Secret Entry, Validation & Keystroke Masking ([Issue #64](https://github.com/aleon1220/fde-sharp-backlog/issues/64) · [Issue #44](https://github.com/aleon1220/fde-sharp-backlog/issues/44))

When API credentials (`gemini`, `openai`, `grok`, `azure`, `claude`, `copilot-sdk`) are entered via **Workspace & Settings -> `[1]` AI Providers Management -> `[2]` Manage AI Provider API Keys** (covering the legacy Settings `[K]` shortcut archived in [archive.md](../archive.md)), `/keys`, or `backlog keys`:

* **TTY Keystroke Masking:**
  * Intercepts characters via `Console.ReadKey(intercept: true)` on interactive TTY sessions and echoes `*` to prevent shoulder-surfing or screen-recording leaks.
  * Supports `Backspace` (`\b \b`) and `Escape` (clears buffer) during entry, and falls back to `TextReader.ReadLine()` when `stdin` is redirected in pipes or tests.
* **Offline Syntax, Custom Gateway Recovery & Cross-Provider Validation:**
  * Rejects empty values, placeholders (`YOUR_API_KEY`, `****...`), `Bearer ` or `ENV_VAR=` prefixes, URLs, and surrounding quotes before saving or making live HTTP requests.
  * Detects cross-provider key mismatches (e.g., `AIza...` entered for `openai`, `xai-...` entered for `gemini`, or `sk-ant-...` entered for `grok`) with actionable portal and prefix hints, and offers an inline custom-gateway URL prompt when pasting non-`sk-` proxy keys (e.g. `https://openai.vocareum.com/v1`).
  * Applies `<1ms` offline key-format pre-flight (`AiProviderOrchestrator.ValidateRuntimeKeyPreflight`) across live HTTP providers (`gemini`, `openai`, `grok`, `azure` direct HTTP, `claude` models) and `backlog models` while preserving non-`sk-` proxy tokens on custom gateway URLs and keyless `copilot login` sessions.
  * `backlog status` (`doctor`, `/status`) stays strictly offline by default while surfacing `<1ms` key-format and cross-provider mismatch warnings; pass `--verify` (`backlog status --verify`, `/status --verify`) for opt-in live endpoint authentication checks.
* **Bounded HTTP Resilience, Fast Quota Fail & Remediation Hints ([`AiHttpResiliencePolicy`](../../src/SmartBacklogAssistant/Services/AiHttpResiliencePolicy.cs), [`TerminalUx`](../../src/SmartBacklogAssistant/Services/TerminalUx.cs)):**
  * Direct HTTP clients (`GeminiApiClient`, `OpenAiGatewayClient` covering OpenAI Direct, custom gateways, xAI Grok, and Azure direct HTTP, plus `ApiKeyManagementService.ListAnthropicModelsAsync`) retry transient `408`/`429`/`500`/`502`/`503`/`504`/`529` responses with `Retry-After` (capped at `15s`) or jittered exponential backoff (`LogEvents.AiHttpRetryScheduled`) while failing immediately on permanent quota/billing exhaustion (`insufficient_quota`, `billing_hard_limit_reached`, `credit balance is too low`, `limit: 0`) and keeping `GitHubCopilotSdkGateway` JSON-RPC outside HTTP retry loops.
  * [`TerminalUx.ResolveActionableHint`](../../src/SmartBacklogAssistant/Services/TerminalUx.cs) emits distinct guidance for invalid/blocked credentials (`400 API_KEY_INVALID`, `401`, `403`), transient rate limits (including `tokens per min` TPM errors), and permanent quota/billing exhaustion.
* **Optional Live Endpoint Verification (`--verify`):**
  * Tests connectivity against Google Gemini, OpenAI Direct / custom gateway (`/models`, surfacing a `/chat/completions` fallback hint on custom gateways that return HTTP `404`/`405`), xAI Grok (`https://api.x.ai/v1/models`), Azure OpenAI / Foundry (`/models`), Anthropic Claude (`/v1/models`), or GitHub Copilot SDK / `api.github.com/user` with `SecretRedactor`-scrubbed error messages.
* **Session-First Storage, `.NET User Secrets`, Linux User Memory (`tmpfs`) & Windows Parity:**
  * Precedence: CLI `--api-key` -> Session / OS Environment Variables (`Process` / Windows `User` & `Machine` / Linux `tmpfs`) -> **`.NET User Secrets`** ([`DotNetUserSecretsReader`](../../src/SmartBacklogAssistant/Services/DotNetUserSecretsReader.cs), `secrets.json` for `<UserSecretsId>smart-backlog-assistant-fde-sba-v1</UserSecretsId>`; disable with `SBA_USER_SECRETS=off`).
  * Stores keys in [`SessionEnvironmentStore`](../../src/SmartBacklogAssistant/Services/SessionEnvironmentStore.cs) (`session` runtime overlay by default) and NEVER writes plaintext secrets to `settings.json` (additionally excluded from git via `.gitignore`, with schema validation in [`schemas/settings.schema.json`](../../schemas/settings.schema.json) per [workspace.md](workspace.md)).
  * With `--scope user`, Windows persists to `EnvironmentVariableTarget.User` and Linux persists in **Linux User Memory** ([`LinuxUserMemoryKeyStore`](../../src/SmartBacklogAssistant/Services/LinuxUserMemoryKeyStore.cs)) — AES-256-GCM encrypted RAM (`$XDG_RUNTIME_DIR/smart-backlog-assistant/keys.v1.enc` when `0700` owner-only, else `/dev/shm/sba-user-keyring-<uid>/keys.v1.enc`) bound to real UID (`/proc/self/status`) and kernel boot ID (`/proc/sys/kernel/random/boot_id`) with `0700`/`0600` permissions, symlink rejection, and zero persistent disk fallback.
  * Set `SBA_LINUX_KEY_STORE=off` on Linux (or run on other POSIX hosts such as macOS) to keep `--scope user` session-only with POSIX `export` hints (legacy export-only Linux behavior archived in [archive.md](../archive.md)).

```bash
# 1. View masked key status across all 6 API-key providers (table or JSON)
backlog keys status
backlog keys status --json

# 2. Check status offline (with format warnings) or run opt-in live endpoint verification
backlog status
backlog status --verify

# 3. Prompt for a masked key in the terminal, validate format, and optionally verify live
backlog keys set gemini
backlog keys set grok --verify
backlog keys set openai --verify

# 4. Validate currently configured keys offline or verify live connectivity across all providers
backlog keys validate all
backlog keys verify all

# 5. Clear a provider key from active session / environment scopes
backlog keys clear gemini --scope all

# 6. Local development via .NET User Secrets (no secrets committed in repo)
dotnet user-secrets set GEMINI_API_KEY "<your-key>" --project src/SmartBacklogAssistant
dotnet user-secrets set OPENAI_API_KEY "<your-key>" --project src/SmartBacklogAssistant

# 7. Operational secret injection via 1Password CLI (`op run`), GCP Secret Manager, or Kubernetes
op run --env-file=.env.tpl -- backlog process all --provider openai
export XAI_API_KEY="$(gcloud secrets versions access latest --secret=xai-api-key)"
kubectl create secret generic smart-backlog-secrets --from-literal=GEMINI_API_KEY="<your-key>" --from-literal=OPENAI_API_KEY="<your-key>"
```

## Ingestion Guardrails, Prompt Delimiter Isolation & Pre-Egress Secret Scanning ([Issue #45](https://github.com/aleon1220/fde-sharp-backlog/issues/45))

Untrusted discovery notes and transcripts in `./in` pass through three deterministic boundary defenses before reaching terminal rendering or external AI providers:

* **Bounded Input Reads (`SBA_MAX_INPUT_BYTES`):** [`RawDataCollector`](../../src/SmartBacklogAssistant/Services/RawDataCollector.cs) caps reads at `256 KB` (`262144` bytes) by default (configurable via `SBA_MAX_INPUT_BYTES`, minimum `1024` bytes, supporting `KB`/`MB` suffixes) with UTF-8-safe truncation and warning telemetry (`EventId = 2004`).
* **Terminal Escape & Control-Character Sanitization ([`InputSanitizer`](../../src/SmartBacklogAssistant/Services/InputSanitizer.cs)):** Strips ANSI/VT escape sequences (CSI, OSC, DCS/PM/APC), C0/C1 controls, DEL, and Unicode bidirectional override characters (preserving `\t`, `\n`, `\r`) from ingested inputs and live AI outputs (`EventId = 2005`).
* **Untrusted-Data Prompt Fencing ([`PromptTemplateService`](../../src/SmartBacklogAssistant/Services/PromptTemplateService.cs)):** Wraps `{{RAW_DATA}}` inside `<<<BEGIN UNTRUSTED INPUT DATA>>>` / `<<<END UNTRUSTED INPUT DATA>>>` markers, neutralizing spoofed delimiters (`[removed-delimiter]`) and triple-backtick code-fence breakouts (`'''`), paired with data-only analysis instructions across `prompts/*.md`.
* **Pre-Egress Secret Scanner ([`EgressSecretScanner`](../../src/SmartBacklogAssistant/Services/EgressSecretScanner.cs)):** Scans outbound content for private keys, AWS/Google/GitHub/OpenAI/Anthropic/xAI/Slack keys, JWTs, bearer tokens, connection-string passwords, and credentialed URLs before contacting any live AI provider (`EventId = 2006`, reporting only kind and line number):
  * Default live runs emit a warning when credentials or `SBA_MAX_INPUT_BYTES` truncation occur.
  * `--strict-egress` fails closed (`EgressBlockedException`, exit code `1`) before any external HTTP/SDK egress.
  * `--allow-sensitive` overrides blocking intentionally; `--offline` and `manual` prompt generation never trigger egress blocking.

```bash
# 1. Fail closed before calling live AI if credentials or size truncation are detected
backlog process all --provider openai --strict-egress

# 2. Keep processing safely offline with deterministic drafting
backlog process all --strict-egress --offline

# 3. Override strict blocking intentionally after redacting or reviewing warnings, or raise input cap
SBA_MAX_INPUT_BYTES=512KB backlog process discovery.txt --provider openai --strict-egress --allow-sensitive
```

## SRE Telemetry, Token Usage & Run Audit Manifests ([Issue #46](https://github.com/aleon1220/fde-sharp-backlog/issues/46))

Operational runs can capture machine-readable latency, provider token usage, and secret-free provenance without polluting default terminal output:

* **Per-Stage Timings & Quiet Defaults (`--metrics` / `--verbose`):** Tracks UTC timestamps, duration in milliseconds, and status (`ok`, `skipped`, `fallback`, `failed`, `cancelled`) across `Collect`, `Ground`, `Expand`, `Generate`, and `FormatSave`.
* **Provider-Reported Token Usage (Zero Local Estimation):** Extracts `usageMetadata` in [`GeminiApiClient`](../../src/SmartBacklogAssistant/Services/GeminiApiClient.cs) and `usage` (Chat Completions + Responses API) in [`OpenAiGatewayClient`](../../src/SmartBacklogAssistant/Services/OpenAiGatewayClient.cs); leaves `tokenUsage` and `estimatedCostUsd` as `null` when omitted by a backend or in offline runs.
* **Correlated `runId` & Redacted JSON Manifest (`--audit-out <path>`):** Shares the same `runId` across `stderr` diagnostic logs (`EventId = 4025` / `4026`) and the JSON manifest validated against [`schemas/run-audit.schema.json`](../../schemas/run-audit.schema.json). Manifests record only sanitized prompt paths, SHA-256 `promptHash`, and character lengths—never plaintext credentials, prompt bodies, or discovery notes—and are also persisted on runtime failures (`exit 1`) or `Ctrl+C` cancellations (`exit 130`).

See also: [providers.md](providers.md) · [environment-variables.md](environment-variables.md) · [workspace.md](workspace.md) · [containers.md](../operations/containers.md) · [engineering-principles.md](../project/engineering-principles.md) · [archive.md](../archive.md)
