# Containers & Podman Kubernetes

Build and run `SmartBacklogAssistant` inside a hardened OCI container on Linux using [`Containerfile`](../../Containerfile), [`.dockerignore`](../../.dockerignore), and [`k8s/smart-backlog-pod.yaml`](../../k8s/smart-backlog-pod.yaml).

## Hardened OCI Image ([`Containerfile`](../../Containerfile))

* **Clean Build Context ([`.dockerignore`](../../.dockerignore)):** Excludes `.git`, `.github`, `docs/`, `k8s/`, `tests/`, `bin/`, `obj/`, `.env*`, and local `settings.json` files so build layers stay small and never absorb developer secrets.
* **Deterministic Build & Publish:** Copies `nuget.config`, `Directory.Build.props`, and `packages.lock.json` first to run `dotnet restore --locked-mode` with NuGet HTTP retry enabled, followed by `dotnet publish -c Release --no-restore -p:TreatWarningsAsErrors=true`.
* **Optional Copilot FFI Bundling (`COPILOT_SKIP_CLI_DOWNLOAD`):** Defaults to `true` for lean images. Pass `--build-arg COPILOT_SKIP_CLI_DOWNLOAD=false` to bundle the native Copilot CLI runtime inside the image when needed.
* **Pre-Created Non-Root Workspace (`SBA_WORKSPACE_ROOT=/workspace`):** Pre-creates `/workspace/smart-backlog-assistant/in` and `/workspace/smart-backlog-assistant/out` owned by user `app` (`UID 1654` / `USER $APP_UID`), satisfies Kubernetes `runAsNonRoot: true` checks, includes OCI metadata labels (`org.opencontainers.image.*`), and defaults `CMD` to `process all --offline --non-interactive`.

## Building & Running on Linux (Podman / Docker)

```bash
# 1. Build the OCI container image with Podman (or substitute 'docker')
podman build -t localhost/smart-backlog-assistant:v1 -f Containerfile .

#    Optional: include Git/version OCI metadata or bundle the Copilot native CLI runtime
podman build \
  --build-arg COPILOT_SKIP_CLI_DOWNLOAD=true \
  --build-arg IMAGE_VERSION=1.2.0 \
  --build-arg IMAGE_REVISION="$(git rev-parse --short HEAD)" \
  --build-arg IMAGE_CREATED="$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
  -t localhost/smart-backlog-assistant:v1 -f Containerfile .

# 2. Run a hardened read-only offline container pass (non-root UID 1654, dropped capabilities)
mkdir -p "$HOME/workspace/smart-backlog-assistant/in" "$HOME/workspace/smart-backlog-assistant/out"
# Note: Use ':Z,U' on Podman (or chown 1654:1654) when host UID != 1654 under Docker/SELinux.
podman run --rm \
  --read-only \
  --cap-drop ALL \
  --security-opt no-new-privileges:true \
  --tmpfs /tmp \
  -e SBA_WORKSPACE_ROOT=/workspace \
  -v "$HOME/workspace/smart-backlog-assistant/in:/workspace/smart-backlog-assistant/in:Z" \
  -v "$HOME/workspace/smart-backlog-assistant/out:/workspace/smart-backlog-assistant/out:Z" \
  localhost/smart-backlog-assistant:v1 \
  draft "Container Smoke Check" --type 02 --offline --non-interactive

# 3. Inspect generated Markdown artifacts on the Linux host
ls -la "$HOME/workspace/smart-backlog-assistant/out"
```

* **Runtime Secret Injection:** Inject live provider keys only at runtime via `-e GEMINI_API_KEY`, `-e OPENAI_API_KEY`, `-e XAI_API_KEY`, `-e AZURE_OPENAI_API_KEY`, `-e ANTHROPIC_API_KEY`, or Kubernetes `secretKeyRef`; never bake secrets into image layers or build args.

## Hardened Kubernetes & Podman Kube Manifest

[`k8s/smart-backlog-pod.yaml`](../../k8s/smart-backlog-pod.yaml) pairs a non-secret `ConfigMap` (`smart-backlog-config`) with a hardened `Pod` (`smart-backlog-assistant`):

* **Least-Privilege Pod & Container `securityContext`:** Enforces `automountServiceAccountToken: false`, `runAsNonRoot: true`, numeric `runAsUser: 1654` / `runAsGroup: 1654` / `fsGroup: 1654`, `allowPrivilegeEscalation: false`, `readOnlyRootFilesystem: true`, `capabilities.drop: ["ALL"]`, and `seccompProfile.type: RuntimeDefault`.
* **Bounded Resources & Explicit Writable Mounts:** Sets `requests` (`100m` CPU / `128Mi` memory) and `limits` (`500m` CPU / `512Mi` memory), mounting writable volumes at `/workspace/smart-backlog-assistant/in`, `/workspace/smart-backlog-assistant/out`, and `/tmp`.
* **ConfigMap + Secret (`secretKeyRef`) Injection:** Reads non-sensitive runtime configuration (`SBA_WORKSPACE_ROOT`, `SBA_LOG_FORMAT`, `SBA_LOG_LEVEL`, `SBA_PROVIDER_TIMEOUT_SECONDS`, `NO_COLOR`) from `smart-backlog-config` and optional AI API keys from `smart-backlog-secrets`.

```bash
# Optional: create the Kubernetes Secret consumed via valueFrom.secretKeyRef (never commit plaintext secrets)
kubectl create secret generic smart-backlog-secrets \
  --from-literal=GEMINI_API_KEY="<your-key>" \
  --from-literal=OPENAI_API_KEY="<your-key>"

# Apply ConfigMap + Pod to Kubernetes
kubectl apply -f k8s/smart-backlog-pod.yaml

# Or replay locally with Podman
podman kube play k8s/smart-backlog-pod.yaml
podman logs smart-backlog-assistant-assistant
podman kube down k8s/smart-backlog-pod.yaml
```

## Automated CI Container Verification

* The `container-smoke` job in [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) builds `Containerfile` on every PR and push, asserts non-root user `app` (`UID 1654`), `SBA_WORKSPACE_ROOT=/workspace`, and OCI labels, then runs `status`, `draft`, and `process all --offline --non-interactive` under `--read-only --cap-drop ALL --security-opt no-new-privileges:true --tmpfs /tmp`.

See also: [build-from-source.md](../getting-started/build-from-source.md) · [workspace.md](../configuration/workspace.md) · [logging-and-secrets.md](../configuration/logging-and-secrets.md) · [releases.md](releases.md) · [Containerfile](../../Containerfile) · [.dockerignore](../../.dockerignore) · [k8s/smart-backlog-pod.yaml](../../k8s/smart-backlog-pod.yaml)

