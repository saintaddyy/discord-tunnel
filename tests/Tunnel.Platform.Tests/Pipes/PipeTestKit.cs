using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;
using Tunnel.Platform.Pipes;

namespace Tunnel.Platform.Tests.Pipes;

/// <summary>Returns a configurable <see cref="ClientInfo"/> (default: Discord) for every connection.</summary>
internal sealed class FakeAuthorizer : IClientAuthorizer
{
    public ClientKind? Kind { get; set; } = ClientKind.Discord;
    public List<int> Pids { get; } = [];

    public ClientInfo? Authorize(string connectionId, int pid)
    {
        lock (Pids)
            Pids.Add(pid);
        return Kind is { } k ? new ClientInfo(connectionId, pid, k, "S-1-5-21-test") : null;
    }
}

/// <summary>Returns <c>{ "echo": cmd }</c>; can block or throw on chosen commands.</summary>
internal sealed class EchoHandler : ICommandHandler
{
    public ConcurrentQueue<string> Calls { get; } = new();
    public ConcurrentQueue<ClientInfo> Connected { get; } = new();
    public ConcurrentQueue<ClientInfo> Disconnected { get; } = new();
    public Func<PipeRequest, CancellationToken, Task<object?>>? Override { get; set; }

    public async Task<object?> HandleAsync(ClientInfo client, PipeRequest request, CancellationToken ct)
    {
        Calls.Enqueue(request.Cmd);
        if (Override is { } o)
            return await o(request, ct);
        return new { echo = request.Cmd };
    }

    public void OnConnected(ClientInfo client) => Connected.Enqueue(client);
    public void OnDisconnected(ClientInfo client) => Disconnected.Enqueue(client);
}

/// <summary>Raw test client: writes lines, reads lines.</summary>
internal sealed class RawClient : IAsyncDisposable
{
    public NamedPipeClientStream Pipe { get; }
    private readonly NdjsonReader reader;

    private RawClient(NamedPipeClientStream pipe)
    {
        Pipe = pipe;
        reader = new NdjsonReader(pipe);
    }

    public static async Task<RawClient> ConnectAsync(string name)
    {
        var p = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await p.ConnectAsync(5000);
        return new RawClient(p);
    }

    public async Task SendLineAsync(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await Pipe.WriteAsync(bytes);
        await Pipe.FlushAsync();
    }

    public async Task<string?> ReadLineAsync(int timeoutMs = 5000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        return await reader.ReadLineAsync(cts.Token);
    }

    public async Task<JsonElement> ReadJsonAsync(int timeoutMs = 5000)
    {
        var line = await ReadLineAsync(timeoutMs) ?? throw new EndOfStreamException("server closed the pipe");
        return JsonDocument.Parse(line).RootElement.Clone();
    }

    public async Task<JsonElement> RequestAsync(int id, string cmd, string? argsJson = null)
    {
        await SendLineAsync(argsJson is null ? $"{{\"id\":{id},\"cmd\":\"{cmd}\"}}" : $"{{\"id\":{id},\"cmd\":\"{cmd}\",\"args\":{argsJson}}}");
        return await ReadJsonAsync();
    }

    public ValueTask DisposeAsync() => Pipe.DisposeAsync();
}

internal static class PipeTestKit
{
    public static string NewPipeName() => "Tunnel-test-" + Guid.NewGuid().ToString("N");

    /// <summary>Production ACL plus FullControl for the (non-admin) test user so the test server may create further instances.</summary>
    public static PipeSecurity TestAcl()
    {
        var me = WindowsIdentity.GetCurrent().User!;
        var s = PipeAcl.Create([me]);
        s.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Allow));
        return s;
    }

    public static ControlPipeServer NewServer(string name, IClientAuthorizer auth, ICommandHandler handler, TimeProvider? time = null,
        Func<PipeSecurity>? security = null) =>
        new(name, security ?? TestAcl, auth, handler, new RestartRateLimiter(time ?? TimeProvider.System), NullLogger<ControlPipeServer>.Instance);

    public static string? ErrorCode(JsonElement reply) =>
        reply.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;

    public static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > until)
                throw new TimeoutException("condition not met");
            await Task.Delay(20);
        }
    }

    public static string Serialize(object o) => JsonSerializer.Serialize(o, TunnelJson.Options);
}
