# fde-sharp-backlog (`SmartBacklogAssistant`)

[![CI Build, Test & Smoke Verification](https://github.com/aleon1220/fde-sharp-backlog/actions/workflows/ci.yml/badge.svg)](https://github.com/aleon1220/fde-sharp-backlog/actions/workflows/ci.yml)

.NET 10 CLI & interactive REPL/TUI assistant for turning unstructured engineering notes into standardized Jira backlog items (`Type01` / `Type02`) using an AI-First SDLC workflow.

## Quick start

Run from source (.NET 10 SDK):

```bash
./scripts/setup-dev-env.sh   # or .\scripts\setup-dev-env.ps1 on Windows
dotnet run --project src/SmartBacklogAssistant
```

Or install a pre-built release binary — see [docs/getting-started/install-binary.md](docs/getting-started/install-binary.md).

### Run in a Container (Podman / Docker)

Build and run a non-root (`app`, UID `1654`), read-only offline pass with zero Linux capabilities:

```bash
podman build -t localhost/smart-backlog-assistant:v1 -f Containerfile .
mkdir -p ./workspace/in ./workspace/out
podman run --rm --read-only --cap-drop ALL --security-opt no-new-privileges:true --tmpfs /tmp \
  -v "$(pwd)/workspace/in:/workspace/smart-backlog-assistant/in:Z" \
  -v "$(pwd)/workspace/out:/workspace/smart-backlog-assistant/out:Z" \
  localhost/smart-backlog-assistant:v1 process all --offline --non-interactive
```

See [docs/operations/containers.md](docs/operations/containers.md) and [k8s/smart-backlog-pod.yaml](k8s/smart-backlog-pod.yaml) for rootless `:Z,U` host permissions, Kubernetes `securityContext` hardening, and secret injection (`smart-backlog-secrets`).

## Documentation

Start at the **[Documentation Index (`docs/README.md`)](docs/README.md)**:

* **Getting Started:** [Install Binary](docs/getting-started/install-binary.md) · [Build from Source](docs/getting-started/build-from-source.md)
* **Usage:** [CLI Subcommands](docs/usage/cli.md) · [Interactive REPL](docs/usage/interactive-repl.md)
* **Configuration:** [AI Providers](docs/configuration/providers.md) · [Workspace & `settings.json`](docs/configuration/workspace.md) · [Logging & Secrets](docs/configuration/logging-and-secrets.md) · [Environment Variables](docs/configuration/environment-variables.md)
* **Operations:** [Releases](docs/operations/releases.md) · [Containers](docs/operations/containers.md) · [GitHub Project V2](docs/operations/github-project.md)
* **Project & Reference:** [Engineering Principles](docs/project/engineering-principles.md) · [Plan](docs/project/PLAN.md) · [Backlog](docs/project/BACKLOG.md) · [Archive](docs/archive.md)

## Links

[Releases](https://github.com/aleon1220/fde-sharp-backlog/releases) · [Issues](https://github.com/aleon1220/fde-sharp-backlog/issues) · [Milestones](https://github.com/aleon1220/fde-sharp-backlog/milestones) · [License](LICENSE)
