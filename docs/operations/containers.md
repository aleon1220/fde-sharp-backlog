# Containers & Podman Kubernetes

Build and run `SmartBacklogAssistant` inside an OCI container on Linux using [`Containerfile`](../../Containerfile) and [`k8s/smart-backlog-pod.yaml`](../../k8s/smart-backlog-pod.yaml).

## Building & Running on Linux (Podman / Docker)

* **Deterministic Multi-Stage Build ([`Containerfile`](../../Containerfile)):**
  * Copies `nuget.config`, `Directory.Build.props`, and `packages.lock.json` first to run a reproducible `dotnet restore --locked-mode` with `NUGET_ENABLE_ENHANCED_HTTP_RETRY=true`, followed by `dotnet publish -c Release --no-restore`.
  * Optional upstream proxy arguments (`--build-arg NUGET_PROXY_FEED_URL=...`) are supported at build time.
* **Rootless Linux Volume Mounts (`SBA_WORKSPACE_ROOT`):**
  * Mount a host workspace directory into `/workspace` (using `:Z` on SELinux-enabled distros such as Fedora/RHEL) and set `-e SBA_WORKSPACE_ROOT=/workspace` so `./in` and `./out` artifacts persist on the host.
* **Runtime Secret Injection:**
  * Pass API keys at runtime via `-e GEMINI_API_KEY`, `-e OPENAI_API_KEY`, or `-e XAI_API_KEY` (or Kubernetes `Secret` references); never bake secrets into image layers.

```bash
# 1. Build the OCI container image with Podman (or substitute 'docker')
podman build -t localhost/smart-backlog-assistant:v1 -f Containerfile .

# 2. Run a headless Linux container pass with host volume mount (:Z for rootless SELinux)
mkdir -p "$HOME/workspace/smart-backlog-assistant/in" "$HOME/workspace/smart-backlog-assistant/out"
podman run --rm \
  -e SBA_WORKSPACE_ROOT=/workspace \
  -v "$HOME/workspace/smart-backlog-assistant:/workspace/smart-backlog-assistant:Z" \
  localhost/smart-backlog-assistant:v1 \
  draft "Container Smoke Check" --type 02 --offline --non-interactive

# 3. Inspect generated Markdown artifact on the Linux host
ls -la "$HOME/workspace/smart-backlog-assistant/out"
```

## Podman Kubernetes Pod Deployment

* Replay the declarative Kubernetes pod manifest ([`k8s/smart-backlog-pod.yaml`](../../k8s/smart-backlog-pod.yaml)) with optional `secretKeyRef` injection from `smart-backlog-secrets`:

```bash
# Optional: create the Kubernetes Secret consumed via valueFrom.secretKeyRef (never commit plaintext secrets)
kubectl create secret generic smart-backlog-secrets \
  --from-literal=GEMINI_API_KEY="<your-key>" \
  --from-literal=OPENAI_API_KEY="<your-key>"

# Apply to Kubernetes or replay locally with Podman
podman kube play k8s/smart-backlog-pod.yaml
podman logs smart-backlog-assistant-assistant
podman kube down k8s/smart-backlog-pod.yaml
```

See also: [build-from-source.md](../getting-started/build-from-source.md) · [workspace.md](../configuration/workspace.md) · [logging-and-secrets.md](../configuration/logging-and-secrets.md) · [releases.md](releases.md) · [Containerfile](../../Containerfile) · [k8s/smart-backlog-pod.yaml](../../k8s/smart-backlog-pod.yaml)
