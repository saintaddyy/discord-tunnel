using System.Collections.Concurrent;
using System.IO.Pipes;
using Microsoft.Extensions.Time.Testing;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;
using Tunnel.Platform.Pipes;
using static Tunnel.Platform.Tests.Pipes.PipeTestKit;

namespace Tunnel.Platform.Tests.Pipes;

public sealed class ControlPipeClientTests : IAsyncDisposable
{
    private sealed record Marker(string X);

    private readonly string name = NewPipeName();
    private readonly FakeAuthorizer auth = new() { Kind = ClientKind.App };
    private readonly EchoHandler handler = new();
    private readonly ControlPipeServer server;
    private readonly List<ControlPipeClient> clients = [];

    public ControlPipeClientTests() => server = NewServer(name, auth, handler, new FakeTimeProvider());

    public async ValueTask DisposeAsync()
    {
        foreach (var c in clients)
            await c.DisposeAsync();
        await server.DisposeAsync();
    }

    private async Task<ControlPipeClient> ConnectAsync(string? expectedImage = null)
    {
        await server.StartAsync(default);
        var c = new ControlPipeClient(name, expectedImage);
        clients.Add(c);
        await c.ConnectAsync(TimeSpan.FromSeconds(5), default);
        return c;
    }

    [Fact]
    public async Task Send_ReturnsResult()
    {
        var c = await ConnectAsync();
        var r = await c.SendAsync("getStatus", null, default);
        Assert.Equal("getStatus", r!.Value.GetProperty("echo").GetString());
    }

    [Fact]
    public async Task Send_ArgsAndIncrementingIds()
    {
        var ids = new ConcurrentQueue<int>();
        handler.Override = (req, _) =>
        {
            ids.Enqueue(req.Id);
            return Task.FromResult<object?>(new Marker(req.Args!.Value.GetProperty("enabled").GetBoolean().ToString()));
        };
        var c = await ConnectAsync();
        var r = await c.SendAsync("setEnabled", new SetEnabledArgs(true), default);
        Assert.Equal("True", r!.Value.GetProperty("x").GetString());
        await c.SendAsync("getStatus", new SetEnabledArgs(false), default);
        Assert.Equal([1, 2], ids);
    }

    [Fact]
    public async Task Send_NoResult_ReturnsNull()
    {
        handler.Override = (_, _) => Task.FromResult<object?>(null);
        var c = await ConnectAsync();
        Assert.Null(await c.SendAsync("getStatus", null, default));
    }

    [Fact]
    public async Task Send_ErrorThrowsCommandException()
    {
        var c = await ConnectAsync();
        var e = await Assert.ThrowsAsync<CommandException>(() => c.SendAsync("installUpdate", null, default));
        Assert.Equal("notAllowed", e.Code);
    }

    [Fact]
    public async Task Send_HandlerRefusal_KeepsCodeAndMessage()
    {
        handler.Override = (_, _) => throw new CommandException("discordNotRunning", "Discord is not running");
        var c = await ConnectAsync();
        var e = await Assert.ThrowsAsync<CommandException>(() => c.SendAsync("setEnabled", new SetEnabledArgs(true), default));
        Assert.Equal("discordNotRunning", e.Code);
        Assert.Equal("Discord is not running", e.Message);
    }

    [Fact]
    public async Task ConcurrentSends_EachGetsItsOwnReply()
    {
        handler.Override = async (req, _) =>
        {
            await Task.Delay(req.Id % 3 * 20);
            return new Marker(req.Id.ToString());
        };
        var c = await ConnectAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => c.SendAsync("getStatus", null, default)));
        Assert.Equal(Enumerable.Range(1, 8).Select(i => i.ToString()), results.Select(r => r!.Value.GetProperty("x").GetString()).Order());
    }

    [Fact]
    public async Task Events_Raised()
    {
        var c = await ConnectAsync();
        var got = new TaskCompletionSource<PipeEvent>();
        c.EventReceived += e => got.TrySetResult(e);
        await WaitUntilAsync(() => server.Clients.Count == 1);
        await server.BroadcastAsync("status", new Marker("Андрей"));
        var ev = await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("status", ev.Event);
        Assert.Equal("Андрей", ev.Data.GetProperty("x").GetString());
    }

    [Fact]
    public async Task RightServerImage_Accepted()
    {
        var c = await ConnectAsync(Environment.ProcessPath!.ToUpperInvariant());
        Assert.NotNull(await c.SendAsync("getStatus", null, default));
    }

    [Fact]
    public async Task WrongServerImage_Throws()
    {
        await server.StartAsync(default);
        await using var c = new ControlPipeClient(name, @"C:\nope.exe");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => c.ConnectAsync(TimeSpan.FromSeconds(5), default));
        Assert.Equal("pipe server is not Tunnel", e.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.SendAsync("getStatus", null, default));
    }

    [Fact]
    public async Task NoServer_ConnectTimesOut()
    {
        await using var c = new ControlPipeClient(NewPipeName());
        await Assert.ThrowsAsync<TimeoutException>(() => c.ConnectAsync(TimeSpan.FromMilliseconds(200), default));
    }

    [Fact]
    public async Task NotConnected_SendThrows()
    {
        await using var c = new ControlPipeClient(name);
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.SendAsync("getStatus", null, default));
    }

    [Fact]
    public async Task NoReply_TimesOut()
    {
        handler.Override = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };
        var c = await ConnectAsync();
        c.ReplyTimeout = TimeSpan.FromMilliseconds(200);
        await Assert.ThrowsAsync<TimeoutException>(() => c.SendAsync("getStatus", null, default));
    }

    [Fact]
    public async Task ServerGone_RaisesDisconnected_AndFailsPending()
    {
        handler.Override = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };
        var c = await ConnectAsync();
        var gone = new TaskCompletionSource();
        c.Disconnected += () => gone.TrySetResult();
        var pending = c.SendAsync("getStatus", null, default);
        await WaitUntilAsync(() => handler.Calls.Count == 1);
        await server.DisposeAsync();
        await gone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<IOException>(() => pending);
        await Assert.ThrowsAsync<IOException>(() => c.SendAsync("getStatus", null, default));
    }

    [Fact]
    public async Task ServerCanOnlyIdentifyTheClient()
    {
        // Whoever owns the pipe name must not be able to act as the (possibly elevated) client: Identification level only.
        var rawName = NewPipeName();
        await using var raw = new NamedPipeServerStream(rawName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var accept = raw.WaitForConnectionAsync();
        await using var c = new ControlPipeClient(rawName);
        await c.ConnectAsync(TimeSpan.FromSeconds(5), default);
        await accept;
        c.ReplyTimeout = TimeSpan.FromSeconds(10);
        _ = c.SendAsync("getStatus", null, default);
        Assert.NotNull(await new NdjsonReader(raw).ReadLineAsync(default));   // impersonation needs data read first

        System.Security.Principal.TokenImpersonationLevel level = default;
        raw.RunAsClient(() => level = System.Security.Principal.WindowsIdentity.GetCurrent().ImpersonationLevel);
        Assert.Equal(System.Security.Principal.TokenImpersonationLevel.Identification, level);
    }
}
