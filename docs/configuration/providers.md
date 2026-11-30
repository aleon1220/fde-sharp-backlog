# Multi-Provider AI Orchestration (`Gemini` & `Microsoft.Copilot.SDK`)

Configure, authenticate, discover models for, and verify all supported AI providers under strict Zero Hallucination and Type `01`/`02` formatting rules.

## Supported Providers

All `--provider` targets enforce strict **Zero Hallucination** prompt rules and Type `01`/`02` formatting parity:

* **1. `gemini` (Default — Google Gemini REST):**
  * Resolves keys from `--api-key`, `GEMINI_API_KEY`, `GOOGLE_API_KEY`, `AI_API_KEY`, or masked interactive prompt (`*` keystrokes via `ReadKey`).
  * Supports live Google Search grounding (`--search`), dynamic `/models` discovery, and deterministic offline drafting (`--offline` / `/live off`).
* **2. `copilot-sdk` (`Microsoft.Copilot.SDK` `2.0.1`):**
  * Uses `CopilotClient` (`CopilotClientMode.CodingAgent`) and `CreateSessionOptions` with strict prompt isolation (disabled config discovery, skills, repository hooks, host git, and built-in tools).
  * Supports in-process FFI, spawned stdio (`COPILOT_CLI_PATH` or `copilot` on `PATH`), and attached TCP (`COPILOT_CLI_URL`).
* **3. `openai` (OpenAI Gateway API — Direct HTTP):**
  * Native HTTP client ([`OpenAiGatewayClient`](../../src/SmartBacklogAssistant/Services/OpenAiGatewayClient.cs)) supporting `/v1/chat/completions` (`chat`, default) and `/v1/responses` (`responses`).
  * Supports custom OpenAI-compatible gateway URLs (`OPENAI_BASE_URL`, `--gateway-url`, or `openAiBaseUrl`/`openAiWireApi` in `settings.json`), `/models` catalog discovery (including `vendor/model` gateway slugs), and Bearer or Azure `api-key` auth.
  * Prompts interactively with `*` keystroke masking (`Enter` for offline fallback) and falls back deterministically when `--offline` is set.
* **4. `azure` / `claude` (Direct HTTP / BYOK Live or Deterministic Mock):**
  * **Azure OpenAI / AI Foundry (`azure`):** Uses direct OpenAI Gateway HTTP deployment calls when `AZURE_OPENAI_ENDPOINT` + `AZURE_OPENAI_API_KEY` are configured without a Copilot CLI runtime, or routes through `Microsoft.Copilot.SDK` `SessionInferenceOptions` (`NamedProviderConfig` with CAPI disabled) when the Copilot runtime is active.
  * **Anthropic Claude (`claude`):** Supports live key verification and model discovery (`/v1/models`) via `ANTHROPIC_API_KEY` (and optional `ANTHROPIC_BASE_URL`), routing live generation through `Microsoft.Copilot.SDK` BYOK or deterministic fallback when offline.
* **5. `manual`:**
  * Renders the Type `01`/`02` Markdown prompt to the terminal alongside a deterministic baseline draft for manual copy/paste into any external LLM.

## Credentials

Pick one provider or pass `--offline` for zero-credential deterministic drafting:

* **Gemini (`gemini`, default):** `GEMINI_API_KEY` (or `--api-key` from [Google AI Studio](https://aistudio.google.com/api-keys)).
* **OpenAI Gateway API (`openai`):** `OPENAI_API_KEY` (or `--api-key`) plus optional `OPENAI_BASE_URL` (`--gateway-url`, defaults to `https://api.openai.com/v1`), `OPENAI_WIRE_API` (`chat` or `responses`), and `OPENAI_MODEL` (defaults to `gpt-4o`). Compatible with OpenAI, Azure OpenAI/Foundry, LiteLLM, OpenRouter, vLLM, and Ollama `/v1` gateways.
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

* **OpenAI Gateway (`/chat/completions` & `/responses`) Verification:**

```bash
# Configure OpenAI Gateway URL & wire protocol, inspect status, list models, and draft
backlog config --provider openai --gateway-url https://api.openai.com/v1 --wire-api chat
backlog status --provider openai
backlog models --provider openai --gateway-url https://api.openai.com/v1
backlog draft "Implement OAuth2 PKCE Login" --type 01 --provider openai --wire-api responses --preview
backlog draft "Implement OAuth2 PKCE Login" --type 01 --provider openai --preview --offline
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

See also: [environment-variables.md](environment-variables.md) · [logging-and-secrets.md](logging-and-secrets.md) · [build-from-source.md](../getting-started/build-from-source.md)
