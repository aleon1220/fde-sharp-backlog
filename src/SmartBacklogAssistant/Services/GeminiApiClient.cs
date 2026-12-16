using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SmartBacklogAssistant.Domain;

namespace SmartBacklogAssistant.Services;

public sealed record GeminiModel(
    string ModelId,
    string DisplayName,
    string Description);

public sealed record GeminiModelCatalogResult(
    IReadOnlyList<GeminiModel> SupportedModels,
    IReadOnlyDictionary<string, IReadOnlyList<string>> UnsupportedModelMethods);

public sealed record GeminiWebSource(
    string Title,
    string Uri);

public sealed record GeminiWebGroundingResult(
    string Summary,
    IReadOnlyList<GeminiWebSource> Sources,
    bool Succeeded,
    string? Warning = null);

public sealed record GeminiGenerationPayload(
    string Text,
    TokenUsageMetrics? TokenUsage);

public sealed class GeminiApiClient
{
    private const string ApiRoot = "https://generativelanguage.googleapis.com/v1beta/";
    private readonly HttpClient _httpClient;
    private readonly ILogger<GeminiApiClient> _logger;
    private readonly AiHttpResiliencePolicy _resiliencePolicy;

    public GeminiApiClient(
        HttpClient? httpClient = null,
        ILogger<GeminiApiClient>? logger = null,
        AiHttpResiliencePolicy? resiliencePolicy = null)
    {
        _httpClient = httpClient ?? AiHttpClientFactory.SharedClient;
        _logger = logger ?? NullLogger<GeminiApiClient>.Instance;
        _resiliencePolicy = resiliencePolicy ?? AiHttpResiliencePolicy.Default;
    }

    public IReadOnlyList<GeminiModel> ListGenerateContentModels(
        string apiKey,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null) =>
        ListModelCatalog(apiKey, cancellationToken, requestTimeout).SupportedModels;

    public GeminiModelCatalogResult ListModelCatalog(
        string apiKey,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);

        var models = new List<GeminiModel>();
        var unsupportedMethods = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        string? pageToken = null;

        do
        {
            var path = "models?pageSize=1000";
            if (!string.IsNullOrWhiteSpace(pageToken))
            {
                path += $"&pageToken={Uri.EscapeDataString(pageToken)}";
            }

            var pathSnapshot = path;
            var response = Send(() => CreateRequest(HttpMethod.Get, pathSnapshot, apiKey), apiKey, cancellationToken, requestTimeout);
            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;

            if (root.TryGetProperty("models", out var modelElements) && modelElements.ValueKind == JsonValueKind.Array)
            {
                foreach (var modelElement in modelElements.EnumerateArray())
                {
                    var modelName = GetString(modelElement, "baseModelId");
                    if (string.IsNullOrWhiteSpace(modelName))
                    {
                        modelName = GetString(modelElement, "name");
                        if (modelName.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                        {
                            modelName = modelName["models/".Length..];
                        }
                    }

                    if (string.IsNullOrWhiteSpace(modelName))
                    {
                        continue;
                    }

                    var methods = ExtractGenerationMethods(modelElement);
                    if (!methods.Any(m => string.Equals(m, "generateContent", StringComparison.OrdinalIgnoreCase)))
                    {
                        unsupportedMethods.TryAdd(modelName, methods);
                        continue;
                    }

                    models.Add(new GeminiModel(
                        ModelId: modelName,
                        DisplayName: GetString(modelElement, "displayName"),
                        Description: GetString(modelElement, "description")));
                }
            }

            pageToken = GetString(root, "nextPageToken");
        }
        while (!string.IsNullOrWhiteSpace(pageToken));

        return new GeminiModelCatalogResult(
            SupportedModels: models
                .DistinctBy(model => model.ModelId, StringComparer.OrdinalIgnoreCase)
                .OrderBy(model => model.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(model => model.ModelId, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            UnsupportedModelMethods: unsupportedMethods);
    }

    public string GenerateContent(
        string apiKey,
        string modelId,
        string prompt,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null) =>
        GenerateContentWithUsage(apiKey, modelId, prompt, cancellationToken, requestTimeout).Text;

    public GeminiGenerationPayload GenerateContentWithUsage(
        string apiKey,
        string modelId,
        string prompt,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);

        var normalizedModelId = NormalizeAndValidateModelId(modelId);

        var requestBody = JsonSerializer.Serialize(new
        {
            contents = new[]
            {
                new { parts = new[] { new { text = prompt } } }
            },
            generationConfig = new { responseMimeType = "application/json" }
        });

        var path = $"models/{Uri.EscapeDataString(normalizedModelId)}:generateContent";
        var response = Send(() =>
        {
            var request = CreateRequest(HttpMethod.Post, path, apiKey);
            request.Content = new StringContent(requestBody, Encoding.UTF8, "application/json");
            return request;
        }, apiKey, cancellationToken, requestTimeout);
        using var document = JsonDocument.Parse(response);
        var text = ExtractCandidateText(document.RootElement);
        if (!string.IsNullOrWhiteSpace(text))
        {
            return new GeminiGenerationPayload(text, ExtractUsageMetadata(document.RootElement));
        }

        throw new InvalidOperationException("Gemini returned no text candidate. Check the prompt and model response feedback.");
    }

    /// <summary>
    /// Runs a dedicated Google Search grounded pass (without responseMimeType = application/json,
    /// avoiding known v1beta REST conflicts between structured output mode and Search grounding).
    /// </summary>
    public GeminiWebGroundingResult GatherWebGrounding(
        string apiKey,
        string modelId,
        string topic,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);

        var normalizedModelId = NormalizeAndValidateModelId(modelId);
        var searchPrompt =
            "Use Google Search to gather factual, current, and accurate information for the following backlog topic or verification goal. " +
            "Summarize key facts, official naming/themes, dates, rules, constraints, and items needing verification concisely in clear bullet points:\n\n" +
            topic.Trim();

        var requestBody = JsonSerializer.Serialize(new
        {
            contents = new[]
            {
                new { parts = new[] { new { text = searchPrompt } } }
            },
            tools = new[]
            {
                new { google_search = new { } }
            }
        });

        var path = $"models/{Uri.EscapeDataString(normalizedModelId)}:generateContent";
        var snapshot = SendSnapshot(
            () =>
            {
                var request = CreateRequest(HttpMethod.Post, path, apiKey);
                request.Content = new StringContent(requestBody, Encoding.UTF8, "application/json");
                return request;
            },
            out var method,
            out var endpointPath,
            cancellationToken,
            requestTimeout);

        if (!snapshot.IsSuccessStatusCode)
        {
            var diagnostics = ParseErrorDiagnostics(snapshot, apiKey);
            if (diagnostics.IsCredentialError)
            {
                LogEvents.GeminiHttpError(
                    _logger,
                    method,
                    endpointPath,
                    snapshot.StatusCodeValue,
                    snapshot.ReasonPhrase,
                    SecretRedactor.RedactWithSecret(TrimPreview(snapshot.Body), apiKey));
                throw new InvalidOperationException(diagnostics.FormattedMessage);
            }

            LogEvents.GeminiGroundingWarning(_logger, snapshot.StatusCodeValue, snapshot.ReasonPhrase);
            return new GeminiWebGroundingResult(
                Summary: string.Empty,
                Sources: [],
                Succeeded: false,
                Warning: $"HTTP {snapshot.StatusCodeValue} ({snapshot.ReasonPhrase})");
        }

        using var document = JsonDocument.Parse(snapshot.Body);
        var summary = ExtractCandidateText(document.RootElement) ?? string.Empty;
        var sources = ExtractGroundingSources(document.RootElement);

        return new GeminiWebGroundingResult(
            Summary: summary.Trim(),
            Sources: sources,
            Succeeded: !string.IsNullOrWhiteSpace(summary),
            Warning: string.IsNullOrWhiteSpace(summary) ? "No grounded summary text returned by model." : null);
    }

    private static string NormalizeAndValidateModelId(string modelId)
    {
        var normalizedModelId = modelId.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? modelId["models/".Length..]
            : modelId;
        if (normalizedModelId.Contains('/') || normalizedModelId.Contains('?') || normalizedModelId.Contains('#'))
        {
            throw new ArgumentException("Gemini model must be a model ID, not a URL or resource path.", nameof(modelId));
        }

        return normalizedModelId;
    }

    private static string? ExtractCandidateText(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var candidate in candidates.EnumerateArray())
        {
            if (!candidate.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var text = string.Join("", parts.EnumerateArray()
                .Select(part => GetString(part, "text"))
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        return null;
    }

    internal static TokenUsageMetrics? ExtractUsageMetadata(JsonElement root)
    {
        if (!root.TryGetProperty("usageMetadata", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var metrics = new TokenUsageMetrics(
            InputTokens: TryGetInt32(usage, "promptTokenCount"),
            OutputTokens: TryGetInt32(usage, "candidatesTokenCount"),
            CacheReadTokens: TryGetInt32(usage, "cachedContentTokenCount"),
            ReasoningTokens: TryGetInt32(usage, "thoughtsTokenCount"),
            TotalTokens: TryGetInt32(usage, "totalTokenCount"));

        return metrics.HasAnyCount ? metrics : null;
    }

    private static int? TryGetInt32(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static IReadOnlyList<GeminiWebSource> ExtractGroundingSources(JsonElement root)
    {
        var sources = new List<GeminiWebSource>();
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array)
        {
            return sources;
        }

        foreach (var candidate in candidates.EnumerateArray())
        {
            if (!candidate.TryGetProperty("groundingMetadata", out var metadata) ||
                !metadata.TryGetProperty("groundingChunks", out var chunks) ||
                chunks.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var chunk in chunks.EnumerateArray())
            {
                if (!chunk.TryGetProperty("web", out var web) || web.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var uri = GetString(web, "uri");
                if (string.IsNullOrWhiteSpace(uri))
                {
                    continue;
                }

                var title = GetString(web, "title");
                sources.Add(new GeminiWebSource(
                    Title: string.IsNullOrWhiteSpace(title) ? uri : title,
                    Uri: uri));
            }
        }

        return sources
            .DistinctBy(s => s.Uri, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<string> ExtractGenerationMethods(JsonElement model)
    {
        if (!model.TryGetProperty("supportedGenerationMethods", out var methods) ||
            methods.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return methods.EnumerateArray()
            .Where(m => m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString()))
            .Select(m => m.GetString()!)
            .ToArray();
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string path, string apiKey)
    {
        var request = new HttpRequestMessage(method, new Uri(new Uri(ApiRoot), path));
        request.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private string Send(
        Func<HttpRequestMessage> requestFactory,
        string? apiKey = null,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null)
    {
        var snapshot = SendSnapshot(requestFactory, out var method, out var endpointPath, cancellationToken, requestTimeout);
        if (!snapshot.IsSuccessStatusCode)
        {
            var diagnostics = ParseErrorDiagnostics(snapshot, apiKey);
            LogEvents.GeminiHttpError(
                _logger,
                method,
                endpointPath,
                snapshot.StatusCodeValue,
                snapshot.ReasonPhrase,
                SecretRedactor.RedactWithSecret(TrimPreview(snapshot.Body), apiKey));
            throw new InvalidOperationException(diagnostics.FormattedMessage);
        }

        return snapshot.Body;
    }

    private AiHttpResponseSnapshot SendSnapshot(
        Func<HttpRequestMessage> requestFactory,
        out string method,
        out string endpointPath,
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null)
    {
        var lastMethod = "GET";
        var lastEndpoint = "gemini";
        var effectiveTimeout = requestTimeout is { } explicitTimeout && explicitTimeout > TimeSpan.Zero
            ? explicitTimeout
            : TimeSpan.FromSeconds(AiHttpClientFactory.DefaultProviderTimeoutSeconds);
        using var timeoutCts = AiHttpClientFactory.CreateTimeoutLinkedTokenSource(cancellationToken, effectiveTimeout);

        try
        {
            var snapshot = _resiliencePolicy.SendWithRetry(
                _httpClient,
                requestFactory,
                providerLabel: "Gemini",
                _logger,
                onAttemptStart: (attemptMethod, attemptEndpoint) =>
                {
                    lastMethod = attemptMethod;
                    lastEndpoint = attemptEndpoint;
                    LogEvents.GeminiHttpRequest(_logger, attemptMethod, attemptEndpoint);
                },
                onAttemptResponse: (attemptMethod, attemptEndpoint, statusCode, responseLength, elapsedMs) =>
                    LogEvents.GeminiHttpResponse(_logger, attemptMethod, attemptEndpoint, statusCode, responseLength, elapsedMs),
                cancellationToken: timeoutCts.Token);

            method = lastMethod;
            endpointPath = lastEndpoint;
            return snapshot;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            LogEvents.ProviderRequestTimedOut(_logger, "Gemini", (long)effectiveTimeout.TotalMilliseconds);
            throw new TimeoutException(
                $"Gemini API request timed out after {AiHttpClientFactory.FormatTimeout(effectiveTimeout)}.",
                ex);
        }
    }

    internal sealed record GeminiErrorDiagnostics(
        int StatusCode,
        string ReasonPhrase,
        bool IsCredentialError,
        string? ErrorStatus,
        string? ErrorReason,
        string DetailMessage,
        string FormattedMessage);

    internal static GeminiErrorDiagnostics ParseErrorDiagnostics(AiHttpResponseSnapshot snapshot, string? apiKey = null)
    {
        string? errorStatus = null;
        string? errorReason = null;
        string? errorMessage = null;

        if (!string.IsNullOrWhiteSpace(snapshot.Body))
        {
            try
            {
                using var doc = JsonDocument.Parse(snapshot.Body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("error", out var errorElement))
                {
                    if (errorElement.ValueKind == JsonValueKind.Object)
                    {
                        errorStatus = GetString(errorElement, "status");
                        errorMessage = GetString(errorElement, "message");
                        if (errorElement.TryGetProperty("details", out var details) &&
                            details.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var detailItem in details.EnumerateArray())
                            {
                                var reason = GetString(detailItem, "reason");
                                if (!string.IsNullOrWhiteSpace(reason))
                                {
                                    errorReason = reason;
                                    break;
                                }
                            }
                        }
                    }
                    else if (errorElement.ValueKind == JsonValueKind.String)
                    {
                        errorMessage = errorElement.GetString();
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        if (string.IsNullOrWhiteSpace(errorStatus))
        {
            errorStatus = null;
        }

        if (string.IsNullOrWhiteSpace(errorReason))
        {
            errorReason = null;
        }

        var rawDetail = !string.IsNullOrWhiteSpace(errorMessage)
            ? errorMessage!
            : !string.IsNullOrWhiteSpace(snapshot.Body)
                ? TrimPreview(snapshot.Body, 400)
                : snapshot.ReasonPhrase;
        var detail = SecretRedactor.RedactWithSecret(rawDetail, apiKey);

        var isCredentialError =
            snapshot.StatusCodeValue is 401 or 403 ||
            (!string.IsNullOrWhiteSpace(errorReason) &&
             errorReason.StartsWith("API_KEY_", StringComparison.OrdinalIgnoreCase)) ||
            (snapshot.StatusCodeValue == 400 &&
             (snapshot.Body.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase) ||
              detail.Contains("API key not valid", StringComparison.OrdinalIgnoreCase)));

        var codeTag = !string.IsNullOrWhiteSpace(errorReason) ? errorReason : errorStatus;
        var sb = new StringBuilder();
        sb.Append($"Gemini API request failed with HTTP {snapshot.StatusCodeValue} ({snapshot.ReasonPhrase})");
        if (!string.IsNullOrWhiteSpace(codeTag))
        {
            sb.Append($" [{codeTag}]");
        }

        if (!string.IsNullOrWhiteSpace(detail))
        {
            sb.Append($": {detail}");
        }

        if (snapshot.StatusCodeValue == 429 && snapshot.RetryAfter is { } retryAfter && retryAfter > TimeSpan.Zero)
        {
            sb.Append($" (Retry-After: {(int)Math.Ceiling(retryAfter.TotalSeconds)}s)");
        }

        if (isCredentialError)
        {
            sb.Append($" hint: Verify GEMINI_API_KEY at {GeminiSecretProvider.GeminiApiKeysUrl} (or run 'backlog keys set gemini' / 'backlog keys verify gemini').");
        }
        else if (snapshot.StatusCodeValue == 429 && AiHttpResiliencePolicy.IsPermanentQuotaOrBillingError(snapshot.Body))
        {
            sb.Append($" hint: Gemini quota or billing limit reached ({GeminiSecretProvider.GeminiApiKeysUrl}); check project quota or switch models/providers ('-m' / '--provider').");
        }
        else if (snapshot.StatusCodeValue == 429)
        {
            sb.Append(" hint: Gemini rate limit persisted; wait briefly, switch models with '-m <model>', or pass '--offline'.");
        }

        return new GeminiErrorDiagnostics(
            StatusCode: snapshot.StatusCodeValue,
            ReasonPhrase: snapshot.ReasonPhrase,
            IsCredentialError: isCredentialError,
            ErrorStatus: errorStatus,
            ErrorReason: errorReason,
            DetailMessage: detail,
            FormattedMessage: sb.ToString());
    }

    private static string TrimPreview(string text, int maxLength = 240)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return singleLine.Length <= maxLength
            ? singleLine
            : singleLine[..maxLength] + "...";
    }
}