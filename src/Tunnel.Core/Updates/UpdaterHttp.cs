using System.Net.Http.Headers;
using System.Text;

namespace Tunnel.Core.Updates;

/// <summary>Shared request plumbing: only Tunnel's own User-Agent is sent (no user data), responses are size-capped.</summary>
internal static class UpdaterHttp
{
    /// <summary>Cap for the small JSON documents (release API, approved list).</summary>
    public const int MaxJsonBytes = 1_000_000;

    public static string UserAgentValue { get; } = "Tunnel-Updater/" + (typeof(UpdaterHttp).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

    public static HttpRequestMessage Get(Uri uri, string? accept = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.UserAgent.Clear();
        req.Headers.UserAgent.Add(ProductInfoHeaderValue.Parse(UserAgentValue));
        if (accept is not null)
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        return req;
    }

    /// <summary>GET a small text document; throws on non-success or when it is larger than <paramref name="maxBytes"/>.</summary>
    public static async Task<string> GetStringAsync(HttpClient http, Uri uri, string? accept, int maxBytes, CancellationToken ct)
    {
        using var req = Get(uri, accept);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}", null, resp.StatusCode);
        if (resp.Content.Headers.ContentLength > maxBytes)
            throw new InvalidDataException("Response too large");

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                throw new InvalidDataException("Response too large");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}
