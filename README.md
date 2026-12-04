# fde-sharp-backlog (`SmartBacklogAssistant`)

.NET 10 hybrid CLI & interactive REPL/TUI assistant for transforming unstructured engineering discovery notes into standardized Jira backlog items using an **AI-First SDLC** workflow.

## Quick start

* when `/mnt/c/workspace` present in Windows and linux

```bash
dotnet run --project src/SmartBacklogAssistant
```

## Highlights

* **Headless `uv`-Style Subcommands:** Verb-driven commands (`process`, `draft`, `preview`, `status`, `config`, `keys`, `models`) with step timers, actionable `error:`/`hint:` diagnostics, and per-command `--help`.
* **Interactive REPL & Unified Orchestrator:** Zero-arg execution opens a boxed workspace header (`[0-4]`), shortcuts (`[w/g/d/p/v/s/c/?/q]`), `/slash` commands, `@filename` mentions, and fuzzy OSC 52 copy.
* **Multi-Provider AI & Key Lifecycle:** Orchestrates Google Gemini REST, OpenAI Direct / custom gateway endpoints (`/v1/chat/completions` & `/v1/responses`), xAI Grok (`https://api.x.ai/v1`, `grok-4.7`), `Microsoft.Copilot.SDK` `2.0.1`, Azure/Claude BYOK, and `manual` (`--offline`) with `*`-masked API key management (`backlog keys`, `AI Providers Management`, `/keys`) and ANSI/ASCII + embedded official SVG provider badges (`assets/badges/`).
* **Type01 / Type02 Parity & Zero Hallucination:** Deterministic C# handles ingestion, secret redaction, standardized `yyyy-MM-dd_HHmm-<concise-name>-goal.md` output naming, formatting, and validation while LLMs synthesize requirements without inventing owners, IDs, or dates.
* **Green-Gated Releases:** Self-contained single-file binaries for `linux-x64`, `win-x64`, and `osx-arm64` with `SHA256SUMS.txt` and SLSA provenance attestations.

### Details

* **From tested GitHub binary (Linux / WSL2 / macOS / Windows)** — see [docs/getting-started/install-binary.md](docs/getting-started/install-binary.md) to download, verify `SHA256SUMS.txt`, and configure your workspace root:

* Linux execution

```bash
# Native Linux hosts without /mnt/c/workspace: point workspace to $HOME/workspace
export SBA_WORKSPACE_ROOT="$HOME/workspace"

backlog --version
backlog status
backlog draft "Implement OAuth2 PKCE Login" --type 01 --preview --offline
backlog
```

* **From source (.NET 10 SDK)** — see [docs/getting-started/build-from-source.md](docs/getting-started/build-from-source.md) for hardened NuGet restore, proxy/fallback feeds, and Linux UAT verification (`./scripts/test.sh` / `./scripts/test.ps1` list each test title with `[PASS]`/`[FAIL]`):

```bash
export SBA_WORKSPACE_ROOT="$HOME/workspace"
./scripts/restore-nuget.sh --locked-mode
./scripts/test.sh
dotnet run --project src/SmartBacklogAssistant -- status
dotnet run --project src/SmartBacklogAssistant -- draft "Implement OAuth2 PKCE Login" --type 01 --preview --offline
```

## Documentation

Browse the full [docs/README.md](docs/README.md) index or jump directly to a guide:

| Area | Guide | Summary |
| --- | --- | --- |
| Getting Started | [install-binary.md](docs/getting-started/install-binary.md) | Download, verify, install, and upgrade standalone GitHub binaries |
| Getting Started | [build-from-source.md](docs/getting-started/build-from-source.md) | .NET 10 SDK, hardened NuGet restore, lockfiles, grouped test summaries (`./scripts/test.sh`), and UAT checks |
| Usage | [cli.md](docs/usage/cli.md) | Headless subcommands, aliases, piping, and `--log-level` flags |
| Usage | [interactive-repl.md](docs/usage/interactive-repl.md) | Interactive menu (`[0-4]`), **AI Providers Management**, Orchestrator, simplified Outcome & `[4/5 Review Decision]` -> `[5/5 Process Completion]`, `/slash` commands, and `@filename` |
| Configuration | [providers.md](docs/configuration/providers.md) | Gemini, Copilot SDK, OpenAI Direct / custom gateways (e.g. Vocareum), xAI Grok, Azure/Claude, badges, and verification commands |
| Configuration | [environment-variables.md](docs/configuration/environment-variables.md) | Runtime, provider, logging, NuGet, and Project V2 environment variables |
| Configuration | [logging-and-secrets.md](docs/configuration/logging-and-secrets.md) | `stderr` telemetry, secret redaction, Linux User Memory (`tmpfs`) parity, and `*`-masked API key management |
| Configuration | [workspace.md](docs/configuration/workspace.md) | Windows/WSL2 `./in` & `./out` paths, untracked `settings.json` (`.gitignore`), and [`settings.schema.json`](schemas/settings.schema.json) |
| Operations | [releases.md](docs/operations/releases.md) | Tag-driven release pipeline, local packaging, checksums, and attestation |
| Operations | [containers.md](docs/operations/containers.md) | Podman OCI build and Kubernetes pod deployment (`Containerfile`) |
| Operations | [github-project.md](docs/operations/github-project.md) | GitHub Project V2 schema, saved views, bootstrap, and lifecycle sync |
| Project | [engineering-principles.md](docs/project/engineering-principles.md) | Design philosophy, AI-First SDLC contract, formats, and build/secret rules |
| Project | [BACKLOG.md](docs/project/BACKLOG.md) | Runtime findings (`Finding 1`–`Finding 9`) and backlog (`SBA-101`–`SBA-124`) |
| Project | [PLAN.md](docs/project/PLAN.md) | Architecture blueprint, testing approach, and CLI/TUI standards |
| Reference | [archive.md](docs/archive.md) | Historical archive of Tweaks 1.5 deprecated functionality (legacy filenames, Gemini-only defaults, flat `[4/5 Review Decision]`, legacy redraws, split Settings AI entries, flat test output, `AsIsV1Workflow` naming, and export-only Linux key handling) |

## Project links

* [Repository](https://github.com/aleon1220/fde-sharp-backlog) · [Releases](https://github.com/aleon1220/fde-sharp-backlog/releases) · [Issues](https://github.com/aleon1220/fde-sharp-backlog/issues) · [Milestones](https://github.com/aleon1220/fde-sharp-backlog/milestones) · [UAT Gate (#6)](https://github.com/aleon1220/fde-sharp-backlog/issues/6)

## Findings & iteration backlog

See [BACKLOG.md](docs/project/BACKLOG.md) and [PLAN.md](docs/project/PLAN.md) for architecture notes, runtime findings (`SBA-101`–`SBA-124`), and CLI/TUI UX standards.
