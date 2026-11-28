using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace Tunnel.Core.Tests.Probing;

/// <summary>
/// HttpListener on http://127.0.0.1:&lt;free port&gt;/ (no admin needed): /big 40 000 bytes, /small 10 bytes, /500 status 500,
/// /huge 5 MB streamed slowly, /redirect → /big, /ws websocket that sends {"op":10,...}, /ws-bad websocket that sends {"op":0}.
/// </summary>
public sealed class LocalProbeServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();

    public LocalProbeServer()
    {
        Port = FreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    public int Port { get; }

    public ConcurrentDictionary<string, byte> DistinctRemoteEndpoints { get; } = new();

    public string Http(string path) => $"http://127.0.0.1:{Port}{path}";

    public string Ws(string path) => $"ws://127.0.0.1:{Port}{path}";

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { return; }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        try
        {
            DistinctRemoteEndpoints.TryAdd(ctx.Request.RemoteEndPoint.ToString(), 0);
            var path = ctx.Request.Url!.AbsolutePath;
            switch (path)
            {
                case "/big": await Body(ctx, 40_000); break;
                case "/small": await Body(ctx, 10); break;
                case "/500": ctx.Response.StatusCode = 500; await Body(ctx, 100); break;
                case "/redirect": ctx.Response.Redirect(Http("/big")); ctx.Response.Close(); break;
                case "/huge": await Huge(ctx); break;
                case "/ws": await WebSocket(ctx, "{\"t\":null,\"s\":null,\"op\":10,\"d\":{\"heartbeat_interval\":41250}}"); break;
                case "/ws-bad": await WebSocket(ctx, "{\"op\":0}"); break;
                default: ctx.Response.StatusCode = 404; ctx.Response.Close(); break;
            }
        }
        catch
        {
            // client aborted (early stop on /huge) — expected
            try { ctx.Response.Abort(); } catch { }
        }
    }

    private static async Task Body(HttpListenerContext ctx, int size)
    {
        var data = new byte[size];
        ctx.Response.ContentLength64 = size;
        await ctx.Response.OutputStream.WriteAsync(data);
        ctx.Response.Close();
    }

    private async Task Huge(HttpListenerContext ctx)
    {
        ctx.Response.SendChunked = true;
        var chunk = new byte[64 * 1024];
        for (var sent = 0; sent < 5 * 1024 * 1024 && !_cts.IsCancellationRequested; sent += chunk.Length)
        {
            await ctx.Response.OutputStream.WriteAsync(chunk);
            await ctx.Response.OutputStream.FlushAsync();
            await Task.Delay(100);
        }
        ctx.Response.Close();
    }

    private static async Task WebSocket(HttpListenerContext ctx, string hello)
    {
        if (!ctx.Request.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = 400;
            ctx.Response.Close();
            return;
        }
        var wsCtx = await ctx.AcceptWebSocketAsync(null);
        using var ws = wsCtx.WebSocket;
        await ws.SendAsync(Encoding.UTF8.GetBytes(hello), WebSocketMessageType.Text, true, CancellationToken.None);
        var buf = new byte[1024];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, CancellationToken.None);
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                    break;
                }
            }
        }
        catch (WebSocketException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        _listener.Close();
        _cts.Dispose();
    }
}
