using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text.Json;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;

namespace Tunnel.Core.Probing;

/// <summary>
/// Service-side checks (.NET HttpClient / ClientWebSocket). Fallback when no Discord is running. Every check opens a new
/// connection (new handler per check, no pooling), so a kept-alive connection can never pass a check under a broken strategy.
/// </summary>
public sealed class ServiceProbeChecker(IReadOnlyList<ProbeTarget> targets, TimeSpan checkTimeout) : IProbeChecker
{
    private const int MaxHelloBytes = 64 * 1024;

    public string ClientKind => "service";

    public async Task<IReadOnlyList<CheckResult>> RunAsync(IReadOnlyList<string> targetIds, CancellationToken ct)
    {
        var tasks = targetIds.Select(id => CheckAsync(id, ct)).ToArray();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<CheckResult> CheckAsync(string id, CancellationToken ct)
    {
        var target = targets.FirstOrDefault(t => t.Id == id);
        if (target is null)
            return new CheckResult(id, false, null, 0, "unknown target");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(checkTimeout);
        var sw = Stopwatch.StartNew();
        long bytes = 0;
        try
        {
            var (ok, error) = target.Kind == ProbeKind.WebSocketHello
                ? await WebSocketHelloAsync(target, b => bytes = b, timeout.Token).ConfigureAwait(false)
                : await HttpGetAsync(target, b => bytes = b, timeout.Token).ConfigureAwait(false);
            sw.Stop();
            return new CheckResult(id, ok, ok ? (int)sw.ElapsedMilliseconds : null, bytes, error);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new CheckResult(id, false, null, bytes, "timeout");
        }
        catch (Exception e) when (e is HttpRequestException or WebSocketException or IOException or JsonException
                                      or InvalidOperationException or ObjectDisposedException)
        {
            return new CheckResult(id, false, null, bytes, Describe(e));
        }
    }

    private static async Task<(bool Ok, string? Error)> HttpGetAsync(ProbeTarget target, Action<long> setBytes, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = 1,
            PooledConnectionLifetime = TimeSpan.Zero,
            UseCookies = false,
        };
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, target.Url);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        var status = (int)response.StatusCode;
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        long total = 0;
        try
        {
            while (target.MinBytes == 0 || total < target.MinBytes)
            {
                var want = target.MinBytes == 0 ? buffer.Length : (int)Math.Min(buffer.Length, target.MinBytes - total);
                var n = await body.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                if (n == 0)
                    break;
                total += n;
                setBytes(total);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        // Disposing the response (using) aborts the rest of a large body; the handler is disposed with the connection.

        if (status >= 500)
            return (false, $"HTTP {status}");
        if (total < target.MinBytes)
            return (false, $"body {total} < {target.MinBytes} bytes");
        return (true, null);
    }

    private static async Task<(bool Ok, string? Error)> WebSocketHelloAsync(ProbeTarget target, Action<long> setBytes, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Cache-Control", "no-cache");
        await ws.ConnectAsync(new Uri(target.Url), ct).ConfigureAwait(false);

        var buffer = new byte[MaxHelloBytes];
        var total = 0;
        while (true)
        {
            if (total == buffer.Length)
                return (false, "hello too large");
            var r = await ws.ReceiveAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close)
                return (false, "closed before hello");
            total += r.Count;
            setBytes(total);
            if (r.EndOfMessage)
                break;
        }
        ws.Abort();

        using var doc = JsonDocument.Parse(buffer.AsMemory(0, total));
        var ok = doc.RootElement.ValueKind == JsonValueKind.Object
                 && doc.RootElement.TryGetProperty("op", out var op)
                 && op.ValueKind == JsonValueKind.Number
                 && op.TryGetInt32(out var opValue)
                 && opValue == 10;
        return ok ? (true, null) : (false, "no op 10 hello");
    }

    private static string Describe(Exception e)
    {
        var inner = e;
        while (inner.InnerException is not null)
            inner = inner.InnerException;
        return inner == e ? e.Message : $"{e.Message} ({inner.Message})";
    }
}
