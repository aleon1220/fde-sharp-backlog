using System.Net;
using System.Text;
using SmartBacklogAssistant.Services;

namespace SmartBacklogAssistant.Tests;

internal static class TestPaths
{
    public static string RepositoryRoot { get; } =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
}

internal static class TestHttp
{
    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
}

internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> _responder;

    public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        _responder = (req, _) => responder(req);

    public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder) =>
        _responder = responder;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(_responder(request, cancellationToken));
}

internal sealed class TestClipboardService(bool succeeds = true, string method = "test-clipboard") : IClipboardService
{
    public List<string> CopiedTexts { get; } = [];
    public List<string> CopiedPayloads => CopiedTexts;

    public ClipboardCopyResult CopyText(string text)
    {
        if (succeeds)
        {
            CopiedTexts.Add(text);
            return new ClipboardCopyResult(true, method, $"Copied via {method}.");
        }

        return new ClipboardCopyResult(false, method, "Clipboard unavailable in test.");
    }
}
