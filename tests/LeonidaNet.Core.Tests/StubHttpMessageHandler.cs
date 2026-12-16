using System.Net;
using System.Text;
using System.Net.Http.Json;

namespace LeonidaNet.Core.Tests;

/// <summary>Заглушка HttpMessageHandler: детерминированные ответы без реальной сети.</summary>
internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

    /// <summary>Снимок каждого запроса (метод, URI, заголовки) — для проверок в тестах.</summary>
    public List<RecordedRequest> Requests { get; } = [];

    /// <summary>Тело каждого запроса (string) — для проверок POST /profile.</summary>
    public List<string> Bodies { get; } = [];

    public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers
            .Where(h => h.Key is "User-Agent" or "Accept")
            .ToDictionary(h => h.Key, h => string.Join(", ", h.Value));
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, headers));
        Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
        return _responder(request);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Text(string text, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };

    public static HttpResponseMessage Bytes(byte[] bytes, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new ByteArrayContent(bytes) };
}

/// <summary>Снимок HTTP-запроса для проверок в тестах.</summary>
internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers);