# Documentation Index

Reference guides, configuration references, operational runbooks, and project architecture for `SmartBacklogAssistant`.

## Quick Start & Linux Dogfood Testing

* **Run from Source (.NET 10 SDK):** `dotnet run --project src/SmartBacklogAssistant` (see [build-from-source.md](getting-started/build-from-source.md) and run `./scripts/test.sh` / `.\scripts\test.ps1` for grouped test summaries).
* **1. Install & Configure Workspace:** Start with [install-binary.md](getting-started/install-binary.md) (or [build-from-source.md](getting-started/build-from-source.md)) and set `export SBA_WORKSPACE_ROOT="$HOME/workspace"` per [workspace.md](configuration/workspace.md).
* **2. Configure Providers & Keys:** Review [providers.md](configuration/providers.md) and [logging-and-secrets.md](configuration/logging-and-secrets.md) to set masked API keys (`backlog keys`) or run `--offline`.
* **3. Run Headless CLI & Interactive REPL:** Follow copy-pasteable `bash` workflows in [cli.md](usage/cli.md) and [interactive-repl.md](usage/interactive-repl.md).

```bash
export SBA_WORKSPACE_ROOT="$HOME/workspace"
backlog status
backlog draft "Verify Linux Dogfood Setup" -t 02 --preview --offline
```

## Full Documentation Map

| Section | Page | What's inside |
|---|---|---|
| Getting Started | [install-binary.md](getting-started/install-binary.md) | Download, verify checksums/attestation, configure Linux clipboard/workspace, and run dogfood checks |
| Getting Started | [build-from-source.md](getting-started/build-from-source.md) | .NET 10 prerequisites, hardened NuGet restore, lockfile troubleshooting, grouped test summaries (`./scripts/test.sh`), and UAT build checks |
| Usage | [cli.md](usage/cli.md) | Headless `uv`-style CLI subcommands (`process`, `draft`, `config`, `preview`, `keys`, `status`), piping, and logging |
| Usage | [interactive-repl.md](usage/interactive-repl.md) | Zero-arg REPL/TUI menu (`[0-4]`), **AI Providers Management** (`Workspace & Settings -> [1]`), Backlog Assisted Orchestrator, simplified Outcome & `[4/5 Review Decision]` -> `[5/5 Process Completion]`, `/slash` commands, and `@filename` mentions |
| Configuration | [providers.md](configuration/providers.md) | Multi-provider AI orchestration (`gemini`, `copilot-sdk`, `openai` Direct & custom gateway URLs such as Vocareum, `grok`, `azure`, `claude`, `manual`), SVG/CLI badges, and credentials |
| Configuration | [environment-variables.md](configuration/environment-variables.md) | Complete runtime, workspace, clipboard, AI provider, logging, NuGet, and Project V2 environment variables |
| Configuration | [logging-and-secrets.md](configuration/logging-and-secrets.md) | `stderr` diagnostic logging, secret redaction, Linux User Memory (`tmpfs`) parity, and interactive `*`-masked API key management |
| Configuration | [workspace.md](configuration/workspace.md) | Native Linux (`SBA_WORKSPACE_ROOT`), WSL2, and Windows `./in` & `./out` mapping, untracked `settings.json` (`.gitignore`), and [`settings.schema.json`](../schemas/settings.schema.json) setup |
| Operations | [releases.md](operations/releases.md) | Maintainer release workflow, local packaging dry-runs, `SHA256SUMS.txt`, and SLSA provenance |
| Operations | [containers.md](operations/containers.md) | Rootless Linux Podman/OCI container build, volume mounts, and Kubernetes pod deployment |
| Operations | [github-project.md](operations/github-project.md) | GitHub Project V2 schema, custom fields, saved views, bootstrap scripts, and automated PR lifecycle sync |
| Project | [engineering-principles.md](project/engineering-principles.md) | Design philosophy, AI-First SDLC contract, Type01/Type02 output parity, and build/lockfile/security discipline |
| Project | [BACKLOG.md](project/BACKLOG.md) | Runtime findings (`Finding 1`–`Finding 9`), prioritized backlog (`SBA-101`–`SBA-129`), and `#14–#24` Baseline Capability Verification Inventory |
| Project | [PLAN.md](project/PLAN.md) | Problem definition, AI-First SDLC architecture, testing approach, and CLI/TUI standards |
| Reference | [archive.md](archive.md) | Historical archive of deprecated Tweaks 1.5 functionality (legacy filenames, Gemini-only defaults, flat `[4/5 Review Decision]` menu, legacy REPL redraws, split Settings AI entries, flat test output, `AsIsV1Workflow` naming, and export-only Linux key handling) |

See also: [Root README](../README.md) · [`LICENSES.md`](../assets/badges/LICENSES.md)
