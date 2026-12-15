# Environment Variables

Reference for workspace paths, Linux clipboard overrides, AI provider credentials, diagnostic logging, NuGet proxy/fallback feeds, and GitHub Project V2 automation.

## Native Linux Quick Exports (`~/.bashrc` / `~/.zshrc`)

* Export `SBA_WORKSPACE_ROOT` on native Linux hosts (where `/mnt/c/workspace` is not used) and `SBA_OSC52=1` on SSH/headless terminals:

```bash
export SBA_WORKSPACE_ROOT="$HOME/workspace"
export SBA_OSC52=1
export SBA_LOG_LEVEL="Warning"
```

## Authentication, Workspace, NuGet Restore & Runtime Environment Variables

| Variable | Purpose | Notes |
| --- | --- | --- |
| `SBA_WORKSPACE_ROOT` | Workspace root directory override | Overrides default `/mnt/c/workspace` (WSL2) and `c:\workspace` (Windows); creates `<root>/smart-backlog-assistant/{in,out}`; overridden by `-w, --workspace` |
| `SBA_MAX_INPUT_BYTES` | Ingestion size guardrail | Caps per-input discovery reads (`RawDataCollector`) at `262144` bytes (`256 KB`) by default (minimum `1024` bytes; accepts plain bytes or `KB`/`MB` suffix such as `512KB`, `2MB`) |
| `SBA_OSC52` | ANSI OSC 52 terminal clipboard toggle | Set `1`/`on`/`true` to force OSC 52 clipboard output (auto-wraps for `tmux` when `TMUX` is set) or `0`/`off`/`false` to disable |
| `GEMINI_API_KEY` | Google Gemini REST API key | Primary Gemini key (aliases: `GOOGLE_API_KEY`, `AI_API_KEY`); managed via `keys` / AI Providers Management or `--api-key`; never written to `settings.json` |
| `OPENAI_API_KEY` | OpenAI Direct / custom gateway API key | Sent as `Authorization: Bearer` (or Azure `api-key` on Azure hosts); overridden by `--api-key`; never written to `settings.json` |
| `OPENAI_BASE_URL` | Custom OpenAI Gateway base URL | Defaults to OpenAI Direct `https://api.openai.com/v1`; supports custom OpenAI-compatible endpoints (e.g. `https://openai.vocareum.com/v1`), custom subpaths, and Azure endpoints; overridden by `--gateway-url` (`--base-url`) |
| `OPENAI_WIRE_API` | OpenAI Gateway wire protocol | `chat` (`/v1/chat/completions`, default) or `responses` (`/v1/responses`); alias `OPENAI_API_MODE`; overridden by `--wire-api` |
| `OPENAI_MODEL` | Default OpenAI Gateway model ID | Defaults to `gpt-4o`; supports standard IDs (`gpt-4.1-mini`) and `vendor/model` gateway slugs |
| `XAI_API_KEY` / `GROK_API_KEY` | xAI Grok REST API key | Sent as `Authorization: Bearer` against `https://api.x.ai/v1`; auto-strips outer quotes/`Bearer `; managed via `keys set grok` or `--api-key`; obtain from `https://console.x.ai`; never written to `settings.json` |
| `XAI_BASE_URL` | Custom xAI Grok base URL | Defaults to `https://api.x.ai/v1`; overridden by `--gateway-url` or persisted `xaiBaseUrl` in `settings.json` |
| `XAI_WIRE_API` | xAI Grok wire protocol | `responses` (`/v1/responses`, default per xAI docs) or `chat` (`/v1/chat/completions`, legacy); overridden by `--wire-api` |
| `XAI_MODEL` / `GROK_MODEL` | Default xAI Grok model ID | Defaults to `grok-4.7`; supports recommended IDs (`grok-4.7`, `grok-4.6`, `grok-4.5`, `grok-4.3`) |
| `COPILOT_GITHUB_TOKEN` / `GITHUB_TOKEN` / `GH_TOKEN` | GitHub auth for Copilot SDK | Evaluated in listed order; falls back to `copilot login` keychain auth when unset (`GITHUB_TOKEN` also authenticates GitHub Packages NuGet proxies) |
| `COPILOT_CLI_PATH` | Explicit Copilot CLI / runtime path | Uses in-process FFI when native runtime (`libcopilot_runtime.*` / `runtime.node`) is adjacent; otherwise spawns `--stdio` |
| `COPILOT_CLI_URL` | Attached remote runtime over TCP | Accepts `host:port`, `http://host:port`, or `[::1]:port` (`RuntimeConnection.ForTcp`) |
| `COPILOT_SDK_DEFAULT_CONNECTION` | Default local transport | `inprocess` (SDK v2 default) or `stdio` |
| `COPILOT_MODEL` / `GEMINI_MODEL` | Copilot / Gemini model ID override | Defaults: `gpt-5-mini` (`copilot-sdk`), `gemini-3.8-flash` (`gemini`) |
| `AZURE_OPENAI_API_KEY` / `AZURE_OPENAI_ENDPOINT` | Azure OpenAI / AI Foundry key & endpoint | Managed via AI Providers Management / `keys set azure` or env vars; supports direct HTTP & BYOK Copilot SDK modes |
| `ANTHROPIC_API_KEY` / `ANTHROPIC_BASE_URL` | Anthropic Claude API key & optional base URL | Managed via AI Providers Management / `keys set claude` or env vars; supports live verification & model listing |
| `SBA_LOG_LEVEL` | Diagnostic `stderr` log severity | `Trace`, `Debug`, `Information`, `Warning` (default), `Error`, `Critical`, `None` (`Quiet`) |
| `SBA_LOG_FORMAT` | Diagnostic `stderr` log format | `text` (default timestamped) or `json` (structured NDJSON); always routed to `stderr` |
| `SBA_PROVIDER_TIMEOUT_SECONDS` | Per-provider HTTP / SDK request timeout | Integer seconds `1`–`3600` (default: `120`); overridden by CLI `--timeout <seconds>`; takes precedence over persisted `providerTimeoutSeconds` in `settings.json` |
| `SBA_CIRCUIT_BREAKER_THRESHOLD` | Batch circuit-breaker failure threshold | Consecutive eligible upstream failures (`1`–`20`, default: `2`) before `process all --fallback-provider <target>` trips open and skips primary calls for remaining files |
| `NUGET_PROXY_FEED_URL` | Upstream NuGet caching proxy URL | HTTPS feed URL (GitHub Packages, Azure Artifacts, Artifactory); set `NUGET_PROXY_ONLY=true` to disable direct `nuget.org` fallback |
| `NUGET_AUTH_TOKEN` / `VSS_NUGET_ACCESSTOKEN` | Ephemeral token-scoped NuGet feed auth | Supplied by CI OIDC / workload identity (`NUGET_AUTH_USER` defaults to `x-access-token` on GitHub Packages or `azdo`); redacted in `stderr` logs |
| `NUGET_FALLBACK_FEED_DIR` / `NUGET_FALLBACK_PACKAGES_DIR` | Local NuGet fallback feed or cache dir | Auto-detected by [`Directory.Build.props`](../../Directory.Build.props) and restore scripts only when directory exists on disk (also auto-uses `.nuget/fallback`) |
| `NUGET_ENABLE_ENHANCED_HTTP_RETRY` | Transient NuGet HTTP retry toggle | Set to `true` (`NUGET_ENHANCED_MAX_NETWORK_TRY_COUNT=6`, `NUGET_RETRY_HTTP_429=true`, `NUGET_OBSERVE_RETRY_AFTER=true`) on pre-production runners |
| `SBA_LINUX_KEY_STORE` | Linux User Memory key store toggle | Default enabled on Linux `tmpfs` RAM (`$XDG_RUNTIME_DIR` or `/dev/shm`) for `--scope user`; set `off`/`false`/`0`/`disabled` to stay session-only + show `export` hints |
| `SBA_USER_SECRETS` | `.NET User Secrets` fallback toggle | Default enabled (`secrets.json` for `<UserSecretsId>smart-backlog-assistant-fde-sba-v1</UserSecretsId>`); set `off`/`false`/`0`/`disabled` to ignore local `secrets.json` |
| `SBA_USER_SECRETS_ID` | Override `.NET User Secrets` ID | Defaults to `smart-backlog-assistant-fde-sba-v1` (must not contain path separators or `..`) |
| `XDG_RUNTIME_DIR` | Linux owner-only `tmpfs` runtime dir | Checked first by [`LinuxUserMemoryKeyStore`](../../src/SmartBacklogAssistant/Services/LinuxUserMemoryKeyStore.cs) when non-symlink and `0700` owner-only; falls back to `/dev/shm/sba-user-keyring-<uid>` |
| `PROJECT_TOKEN` / `GH_PROJECT_TOKEN` | GitHub Project V2 GraphQL auto-sync secret | `project`-scoped token used by [`.github/workflows/project-sync.yml`](../../.github/workflows/project-sync.yml) & [`scripts/setup-github-project.sh`](../../scripts/setup-github-project.sh); redacted in `stderr` logs |

See also: [workspace.md](workspace.md) · [providers.md](providers.md) · [logging-and-secrets.md](logging-and-secrets.md) · [build-from-source.md](../getting-started/build-from-source.md) · [github-project.md](../operations/github-project.md) · [archive.md](../archive.md)
