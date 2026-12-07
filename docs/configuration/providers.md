# Multi-Provider AI Orchestration

Configure, authenticate, discover models for, and verify all supported AI providers under strict Zero Hallucination and Type `01`/`02` formatting rules.

## Supported Providers

All `--provider` targets enforce strict **Zero Hallucination** prompt rules and Type `01`/`02` formatting parity:

* **1. `gemini` (Default — Google Gemini REST, `gemini-3.8-flash`):**
  * Resolves keys from `--api-key`, `GEMINI_API_KEY`, `GOOGLE_API_KEY`, `AI_API_KEY`, or masked interactive prompt (`*` keystrokes via `ReadKey`), defaulting to `gemini-3.8-flash` (with live model discovery fallback to `gemini-2.5-flash`).
  * Supports live Google Search grounding (`--search`), dynamic `/models` discovery, and deterministic offline drafting (`--offline` / `/live off`).
* **2. `copilot-sdk` (`Microsoft.Copilot.SDK` `2.0.1`):**
  * Uses `CopilotClient` (`CopilotClientMode.CodingAgent`) and `CreateSessionOptions` with strict prompt isolation (disabled config discovery, skills, repository hooks, host git, and built-in tools).
  * Supports in-process FFI, spawned stdio (`COPILOT_CLI_PATH` or `copilot` on `PATH`), and attached TCP (`COPILOT_CLI_URL`).
* **3. `openai` (OpenAI Direct / Custom Gateway API — Direct HTTP):**
  * Native HTTP client ([`OpenAiGatewayClient`](../../src/SmartBacklogAssistant/Services/OpenAiGatewayClient.cs)) defaulting to **OpenAI Direct** (`https://api.openai.com/v1`, `/v1/chat/completions` `chat` wire API), with `/v1/responses` (`responses`) also supported.
  * Supports custom OpenAI-compatible gateway URLs (for example `https://openai.vocareum.com/v1`, LiteLLM, OpenRouter, vLLM, or Ollama via **AI Providers Management -> `[4]` OpenAI Endpoint & Gateway API**, `OPENAI_BASE_URL`, `--gateway-url`, or `openAiBaseUrl`/`openAiWireApi` in `settings.json`), `/models` catalog discovery (including `vendor/model` gateway slugs), and inline custom-URL prompt recovery when pasting non-`sk-` gateway keys in `[2] Manage AI Provider API Keys`.
  * Prompts interactively with `*` keystroke masking (`Enter` for offline fallback) and falls back deterministically when `--offline` is set.
* **4. `grok` (xAI Grok API — Direct HTTP):**
  * First-class provider routing through [`OpenAiGatewayClient`](../../src/SmartBacklogAssistant/Services/OpenAiGatewayClient.cs) against `https://api.x.ai/v1` defaulting to the recommended Responses API (`/v1/responses`, with `--wire-api chat` / `XAI_WIRE_API=chat` still supported for `/v1/chat/completions`, plus `/v1/models` catalog discovery) with flagship `grok-4.7` (also supporting `grok-4.6`, `grok-4.5`, `grok-4.3`).
  * Resolves and sanitizes credentials from `--api-key`, `XAI_API_KEY` (alias `GROK_API_KEY`), or masked interactive entry (`xai-` prefix validation, stripping quotes/`Bearer ` wrappers and surfacing xAI Console diagnostics on failure) with custom base URL override via `XAI_BASE_URL` or `--gateway-url` persisted in `settings.json` (`xaiBaseUrl`).
  * Multi-provider support builds on and covers the older Gemini-only defaults and split Settings menus archived in [archive.md](../archive.md).
* **5. `azure` / `claude` (Direct HTTP / BYOK Live or Deterministic Mock):**
  * **Azure OpenAI / AI Foundry (`azure`):** Uses direct OpenAI Gateway HTTP deployment calls when `AZURE_OPENAI_ENDPOINT` + `AZURE_OPENAI_API_KEY` are configured without a Copilot CLI runtime, or routes through `Microsoft.Copilot.SDK` `SessionInferenceOptions` (`NamedProviderConfig` with CAPI disabled) when the Copilot runtime is active.
  * **Anthropic Claude (`claude`):** Supports live key verification and model discovery (`/v1/models`) via `ANTHROPIC_API_KEY` (and optional `ANTHROPIC_BASE_URL`), routing live generation through `Microsoft.Copilot.SDK` BYOK or deterministic fallback when offline.
* **6. `manual`:**
  * Renders the Type `01`/`02` Markdown prompt to the terminal alongside a deterministic baseline draft for manual copy/paste into any external LLM.
* **Official SVG & CLI Provider Badges:**
  * Official accessible SVG marks (`role="img"`, `aria-label`, `<title>`) live under `assets/badges/` with attribution in [`LICENSES.md`](../../assets/badges/LICENSES.md) and are embedded into the binary alongside ANSI-colored Unicode and plain ASCII-fallback terminal badges (`[Gemini]`, `[Grok]`, `[OpenAI]`, `[Copilot]`, `[Azure]`, `[Claude]`, `[Manual]`) displayed in `status`, `keys`, outcome headers, and interactive menus.

## Credentials

Pick one provider or pass `--offline` for zero-credential deterministic drafting (`backlog keys set <provider> --scope user` persists across CLI runs in Windows User env or encrypted Linux User Memory `tmpfs` RAM; see [logging-and-secrets.md](logging-and-secrets.md)):

* **Gemini (`gemini`, default):** `GEMINI_API_KEY` (or `--api-key` from [Google AI Studio](https://aistudio.google.com/api-keys)).
* **OpenAI Direct / Custom Gateway (`openai`):** `OPENAI_API_KEY` (or `--api-key`) plus optional `OPENAI_BASE_URL` (`--gateway-url`, defaults to OpenAI Direct `https://api.openai.com/v1`; custom gateway URLs such as `https://openai.vocareum.com/v1` also accept non-`sk-` proxy tokens), `OPENAI_WIRE_API` (`chat` or `responses`), and `OPENAI_MODEL` (defaults to `gpt-4o`). Compatible with OpenAI, Vocareum, Azure OpenAI/Foundry, LiteLLM, OpenRouter, vLLM, and Ollama `/v1` gateways.
* **xAI Grok (`grok`):** Obtain an API key starting with `xai-` from the [xAI Console](https://console.x.ai), then set `XAI_API_KEY` (or `GROK_API_KEY`, `--api-key`, or `backlog keys set grok`). Optional overrides: `XAI_BASE_URL` (defaults to `https://api.x.ai/v1`) and `XAI_MODEL` / `GROK_MODEL` (defaults to `grok-4.7`; model docs at [docs.x.ai](https://docs.x.ai/developers/models)).
* **Copilot SDK (`copilot-sdk`):** GitHub Copilot CLI (`copilot` on `PATH` or `COPILOT_CLI_PATH`), remote runtime (`COPILOT_CLI_URL`), or bundled runtime (`-p:CopilotSkipCliDownload=false`) + auth (`copilot login`, `COPILOT_GITHUB_TOKEN`, `GITHUB_TOKEN`, or `GH_TOKEN`).
* **Azure (`azure`):** `AZURE_OPENAI_ENDPOINT` + `AZURE_OPENAI_API_KEY` (and optional `AZURE_OPENAI_DEPLOYMENT`, `AZURE_OPENAI_API_VERSION`).
* **Anthropic Claude (`claude`):** `ANTHROPIC_API_KEY` (and optional `ANTHROPIC_BASE_URL`, defaults to `https://api.anthropic.com`).

## Provider Selection & Verification Commands

* **Gemini & Copilot SDK Verification:**

```bash
# Verify Gemini (default) or Copilot SDK readiness and discover available models
backlog status --provider gemini
backlog models --provider gemini

backlog config --provider copilot-sdk
backlog status --provider copilot-sdk
backlog models --provider copilot-sdk
backlog draft "Implement OAuth2 PKCE Login" --type 01 --provider copilot-sdk --preview --offline
```

* **OpenAI Direct (`api.openai.com/v1`) & Custom Gateway (e.g. `https://openai.vocareum.com/v1`) Verification:**

```bash
# 1. OpenAI Direct default endpoint (https://api.openai.com/v1)
backlog config --provider openai --gateway-url default --wire-api chat
backlog keys set openai --verify
backlog status --provider openai
backlog draft "Implement OAuth2 PKCE Login" --type 01 --provider openai --wire-api responses --preview

# 2. Custom OpenAI-compatible gateway URL (e.g. Vocareum)
backlog keys set openai --gateway-url https://openai.vocareum.com/v1 --verify
backlog config --provider openai --gateway-url https://openai.vocareum.com/v1 --wire-api chat --model gpt-4o
backlog models --provider openai
backlog draft "Implement OAuth2 PKCE Login" --type 01 --provider openai --preview --offline
```

* **xAI Grok (`grok`) Setup & Verification:**

```bash
# Save and verify XAI_API_KEY (from https://console.x.ai), list Grok models, and draft
backlog keys set grok --verify
backlog config --provider grok --model grok-4.7
backlog status --provider grok
backlog models --provider grok
backlog draft "Add API Rate Limiter" --type 01 --provider grok --preview --offline
```

* **Azure OpenAI / AI Foundry (`azure`) & Anthropic Claude (`claude`) Verification:**

```bash
# Configure & verify Azure OpenAI / Foundry endpoint + key (masked prompt or env vars)
export AZURE_OPENAI_ENDPOINT="https://<resource>.openai.azure.com"
backlog keys set azure --gateway-url "$AZURE_OPENAI_ENDPOINT" --verify
backlog status --provider azure
backlog models --provider azure
backlog draft "Migrate Session Store to Redis" -t 02 --provider azure --preview --offline

# Configure & verify Anthropic Claude key, model catalog, and draft execution
backlog keys set claude --verify
backlog status --provider claude
backlog models --provider claude
backlog draft "Audit Webhook Signature Verification" -t 01 --provider claude --preview --offline
```

See also: [environment-variables.md](environment-variables.md) · [logging-and-secrets.md](logging-and-secrets.md) · [build-from-source.md](../getting-started/build-from-source.md) · [archive.md](../archive.md)
