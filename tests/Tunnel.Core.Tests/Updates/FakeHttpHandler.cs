using System.Net;

namespace Tunnel.Core.Tests.Updates;

/// <summary>Serves canned responses by absolute URL; anything else is 404. Records every request.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> routes = new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public FakeHttpHandler Json(string url, string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        routes[url] = () => new HttpResponseMessage(status) { Content = new StringContent(json) };
        return this;
    }

    public FakeHttpHandler Bytes(string url, byte[] bytes)
    {
        routes[url] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        return this;
    }

    public FakeHttpHandler Status(string url, HttpStatusCode status)
    {
        routes[url] = () => new HttpResponseMessage(status);
        return this;
    }

    public FakeHttpHandler Throw(string url)
    {
        routes[url] = () => throw new HttpRequestException("network down");
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var url = request.RequestUri!.AbsoluteUri;
        return Task.FromResult(routes.TryGetValue(url, out var make) ? make() : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public HttpClient Client() => new(this);
}
