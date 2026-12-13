using System.Net;
using System.Text;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests.Unit;

public sealed class GeminiApiClientTests
{
    [Fact]
    public void ListGenerateContentModels_FiltersModelsBySupportedMethod()
    {
        using var httpClient = CreateHttpClient(_ => JsonResponse("""
            {
              "models": [
                {
                  "name": "models/gemini-text",
                  "baseModelId": "gemini-text",
                  "displayName": "Gemini Text",
                  "description": "Text model",
                  "supportedGenerationMethods": ["generateContent"]
                },
                {
                  "name": "models/gemini-embed",
                  "baseModelId": "gemini-embed",
                  "displayName": "Gemini Embed",
                  "supportedGenerationMethods": ["embedContent"]
                }
              ]
            }
            """));

        var models = new GeminiApiClient(httpClient).ListGenerateContentModels("test-key");

        var model = Assert.Single(models);
        Assert.Equal("gemini-text", model.ModelId);
        Assert.Equal("Gemini Text", model.DisplayName);
    }

    [Fact]
    public void ListModelCatalog_CapturesSupportedAndUnsupportedGenerationMethods()
    {
        using var httpClient = CreateHttpClient(_ => JsonResponse("""
            {
              "models": [
                {
                  "name": "models/gemini-2.5-flash",
                  "baseModelId": "gemini-2.5-flash",
                  "displayName": "Gemini 2.5 Flash",
                  "supportedGenerationMethods": ["generateContent"]
                },
                {
                  "name": "models/gemini-embedding-001",
                  "baseModelId": "gemini-embedding-001",
                  "displayName": "Gemini Embedding",
                  "supportedGenerationMethods": ["embedContent"]
                }
              ]
            }
            """));

        var catalog = new GeminiApiClient(httpClient).ListModelCatalog("test-key");

        var supported = Assert.Single(catalog.SupportedModels);
        Assert.Equal("gemini-2.5-flash", supported.ModelId);
        Assert.True(catalog.UnsupportedModelMethods.TryGetValue("gemini-embedding-001", out var methods));
        Assert.Equal(["embedContent"], methods);
    }

    [Fact]
    public void GenerateContent_SendsSelectedModelAndReturnsCandidateText()
    {
        HttpMethod? capturedMethod = null;
        Uri? capturedUri = null;
        string? capturedApiKey = null;
        string? capturedRequestBody = null;
        using var httpClient = CreateHttpClient(request =>
        {
            capturedMethod = request.Method;
            capturedUri = request.RequestUri;
            capturedApiKey = request.Headers.GetValues("x-goog-api-key").Single();
            capturedRequestBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse("""
                {
                  "candidates": [
                    { "content": { "parts": [{ "text": "{\"title\":\"Generated\"}" }] } }
                  ]
                }
                """);
        });
        var generated = new GeminiApiClient(httpClient).GenerateContent("test-key", "gemini-text", "Draft this backlog item");

        Assert.Contains("Generated", generated);
        Assert.Equal(HttpMethod.Post, capturedMethod);
        Assert.EndsWith("/v1beta/models/gemini-text:generateContent", capturedUri!.AbsolutePath);
        Assert.Equal("test-key", capturedApiKey);
        Assert.Contains("Draft this backlog item", capturedRequestBody);
        Assert.Contains("application/json", capturedRequestBody);
    }

    [Fact]
    public void GatherWebGrounding_UsesGoogleSearchToolWithoutJsonMimeTypeAndDeduplicatesSources()
    {
        string? capturedRequestBody = null;
        using var httpClient = CreateHttpClient(request =>
        {
            capturedRequestBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonResponse("""
                {
                  "candidates": [{
                    "content": {
                      "parts": [{ "text": "- Official 2026 Geocaching theme covers cinema genres." }]
                    },
                    "groundingMetadata": {
                      "groundingChunks": [
                        { "web": { "title": "Geocaching Blog", "uri": "https://www.geocaching.com/blog/" } },
                        { "web": { "title": "Duplicate", "uri": "https://www.geocaching.com/blog/" } },
                        { "web": { "title": "HQ Rules", "uri": "https://www.geocaching.com/help/" } }
                      ]
                    }
                  }]
                }
                """);
        });

        var result = new GeminiApiClient(httpClient).GatherWebGrounding(
            "test-key",
            "gemini-2.5-flash",
            "Check Geocaching 2026 hiding movie theme");

        Assert.True(result.Succeeded);
        Assert.Contains("cinema genres", result.Summary);
        Assert.Equal(2, result.Sources.Count);
        Assert.Equal("Geocaching Blog", result.Sources[0].Title);
        Assert.Contains("google_search", capturedRequestBody);
        Assert.DoesNotContain("responseMimeType", capturedRequestBody);
    }

    [Fact]
    public void GatherWebGrounding_OnToolBadRequestReturnsGracefulFailure_WhileUnauthorizedThrows()
    {
        using var badRequestClient = CreateHttpClient(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            ReasonPhrase = "Bad Request",
            Content = new StringContent("""{"error":"tool unsupported"}""", Encoding.UTF8, "application/json")
        });

        var skipped = new GeminiApiClient(badRequestClient).GatherWebGrounding("test-key", "gemini-2.5-flash", "topic");
        Assert.False(skipped.Succeeded);
        Assert.Empty(skipped.Sources);
        Assert.Contains("HTTP 400", skipped.Warning);

        using var unauthorizedClient = CreateHttpClient(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            ReasonPhrase = "Unauthorized",
            Content = new StringContent("""{"error":"invalid api key"}""", Encoding.UTF8, "application/json")
        });

        Assert.Throws<InvalidOperationException>(() =>
            new GeminiApiClient(unauthorizedClient).GatherWebGrounding("bad-key", "gemini-2.5-flash", "topic"));
    }

    [Fact]
    public void SendWithRetry_OnTransient503And429WithRetryAfter_RetriesAndRecreatesPostPayload()
    {
        var attempts = 0;
        var delays = new List<TimeSpan>();
        var requestBodies = new List<string>();
        using var httpClient = CreateHttpClient(request =>
        {
            attempts++;
            requestBodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            if (attempts == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    ReasonPhrase = "Service Unavailable",
                    Content = new StringContent("""{"error":{"status":"UNAVAILABLE","message":"Try again"}}""", Encoding.UTF8, "application/json")
                };
            }

            if (attempts == 2)
            {
                var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    ReasonPhrase = "Too Many Requests",
                    Content = new StringContent("""{"error":{"status":"RESOURCE_EXHAUSTED","message":"Rate limit exceeded"}}""", Encoding.UTF8, "application/json")
                };
                rateLimited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
                return rateLimited;
            }

            return JsonResponse("""
                {
                  "candidates": [
                    { "content": { "parts": [{ "text": "{\"title\":\"Recovered After Retry\"}" }] } }
                  ]
                }
                """);
        });

        var policy = new AiHttpResiliencePolicy(sleep: delays.Add, nextJitterSample: () => 0.5);
        var client = new GeminiApiClient(httpClient, resiliencePolicy: policy);

        var result = client.GenerateContent("test-key", "gemini-2.5-flash", "Draft resilient story");

        Assert.Contains("Recovered After Retry", result);
        Assert.Equal(3, attempts);
        Assert.Equal([TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)], delays);
        Assert.All(requestBodies, body => Assert.Contains("Draft resilient story", body));
    }

    [Fact]
    public void SendWithRetry_OnPermanentQuota429OrExcessiveRetryAfter_FailsFastWithoutSleeping()
    {
        var quotaAttempts = 0;
        var quotaDelays = new List<TimeSpan>();
        using var quotaClient = CreateHttpClient(_ =>
        {
            quotaAttempts++;
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                ReasonPhrase = "Too Many Requests",
                Content = new StringContent(
                    """{"error":{"status":"RESOURCE_EXHAUSTED","message":"You exceeded your current quota, limit: 0"}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var quotaEx = Assert.Throws<InvalidOperationException>(() =>
            new GeminiApiClient(
                quotaClient,
                resiliencePolicy: new AiHttpResiliencePolicy(sleep: quotaDelays.Add))
                .GenerateContent("test-key", "gemini-2.5-flash", "Draft story"));

        Assert.Equal(1, quotaAttempts);
        Assert.Empty(quotaDelays);
        Assert.Contains("HTTP 429", quotaEx.Message);
        Assert.Contains("hint:", quotaEx.Message);
        Assert.Contains(GeminiSecretProvider.GeminiApiKeysUrl, quotaEx.Message);

        var retryAfterAttempts = 0;
        var retryAfterDelays = new List<TimeSpan>();
        using var retryAfterClient = CreateHttpClient(_ =>
        {
            retryAfterAttempts++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                ReasonPhrase = "Too Many Requests",
                Content = new StringContent(
                    """{"error":{"status":"RESOURCE_EXHAUSTED","message":"Too many requests"}}""",
                    Encoding.UTF8,
                    "application/json")
            };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return response;
        });

        var retryAfterEx = Assert.Throws<InvalidOperationException>(() =>
            new GeminiApiClient(
                retryAfterClient,
                resiliencePolicy: new AiHttpResiliencePolicy(sleep: retryAfterDelays.Add))
                .GenerateContent("test-key", "gemini-2.5-flash", "Draft story"));

        Assert.Equal(1, retryAfterAttempts);
        Assert.Empty(retryAfterDelays);
        Assert.Contains("Retry-After: 120s", retryAfterEx.Message);
    }

    [Fact]
    public void InvalidApiKey_400ApiKeyInvalid_FailsImmediatelyWithAiStudioHintInCatalogGenerateAndGrounding()
    {
        const string rpcInvalidKeyPayload = """
            {
              "error": {
                "code": 400,
                "message": "API key not valid. Please pass a valid API key.",
                "status": "INVALID_ARGUMENT",
                "details": [
                  {
                    "@type": "type.googleapis.com/google.rpc.ErrorInfo",
                    "reason": "API_KEY_INVALID",
                    "domain": "googleapis.com"
                  }
                ]
              }
            }
            """;

        var attempts = 0;
        var delays = new List<TimeSpan>();
        using var httpClient = CreateHttpClient(_ =>
        {
            attempts++;
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                ReasonPhrase = "Bad Request",
                Content = new StringContent(rpcInvalidKeyPayload, Encoding.UTF8, "application/json")
            };
        });

        var client = new GeminiApiClient(
            httpClient,
            resiliencePolicy: new AiHttpResiliencePolicy(sleep: delays.Add));

        var catalogEx = Assert.Throws<InvalidOperationException>(() => client.ListGenerateContentModels("bad-key"));
        var generateEx = Assert.Throws<InvalidOperationException>(() => client.GenerateContent("bad-key", "gemini-2.5-flash", "prompt"));
        var groundingEx = Assert.Throws<InvalidOperationException>(() => client.GatherWebGrounding("bad-key", "gemini-2.5-flash", "topic"));

        Assert.Equal(3, attempts);
        Assert.Empty(delays);
        foreach (var ex in new[] { catalogEx, generateEx, groundingEx })
        {
            Assert.Contains("HTTP 400", ex.Message);
            Assert.Contains("API_KEY_INVALID", ex.Message);
            Assert.Contains("hint:", ex.Message);
            Assert.Contains(GeminiSecretProvider.GeminiApiKeysUrl, ex.Message);
        }
    }

    private static HttpClient CreateHttpClient(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) =>
        new(new StubHttpMessageHandler(responseFactory));

    private static HttpResponseMessage JsonResponse(string json) => TestHttp.Json(json);
}