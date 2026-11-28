using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;
using Tunnel.Platform.Pipes;
using static Tunnel.Platform.Tests.Pipes.PipeTestKit;

namespace Tunnel.Platform.Tests.Pipes;

public sealed class ControlPipeServerTests : IAsyncDisposable
{
    private sealed record Marker(string X);

    private readonly string name = NewPipeName();
    private readonly FakeAuthorizer auth = new();
    private readonly EchoHandler handler = new();
    private readonly FakeTimeProvider time = new(DateTimeOffset.Parse("2026-11-27T12:00:00Z"));
    private readonly ControlPipeServer server;

    public ControlPipeServerTests() => server = NewServer(name, auth, handler, time);

    public async ValueTask DisposeAsync() => await server.DisposeAsync();

    private async Task<RawClient> StartAndConnectAsync()
    {
        await server.StartAsync(default);
        return await RawClient.ConnectAsync(name);
    }

    [Fact]
    public async Task Request_GetsReplyWithSameId()
    {
        await using var c = await StartAndConnectAsync();
        var r = await c.RequestAsync(7, "getStatus");
        Assert.Equal("""{"id":7,"ok":true,"result":{"echo":"getStatus"}}""", r.GetRawText());
    }

    [Fact]
    public async Task NullResult_HasNoResultMember()
    {
        handler.Override = (_, _) => Task.FromResult<object?>(null);
        await using var c = await StartAndConnectAsync();
        var r = await c.RequestAsync(2, "reportVoice", """{"state":"connected"}""");
        Assert.Equal("""{"id":2,"ok":true}""", r.GetRawText());
    }

    [Fact]
    public async Task Handler_GetsArgsAndClient()
    {
        PipeRequest? seen = null;
        handler.Override = (req, _) => { seen = req; return Task.FromResult<object?>(null); };
        await using var c = await StartAndConnectAsync();
        await c.RequestAsync(3, "setEnabled", """{"enabled":true}""");
        Assert.Equal(3, seen!.Id);
        Assert.True(seen.Args!.Value.GetProperty("enabled").GetBoolean());
        var client = Assert.Single(handler.Connected);
        Assert.Equal(ClientKind.Discord, client.Kind);
        Assert.Equal(Environment.ProcessId, client.Pid);   // GetNamedPipeClientProcessId: the test host is the client
    }

    [Fact]
    public async Task UnknownCommand_Error()
    {
        await using var c = await StartAndConnectAsync();
        var r = await c.RequestAsync(4, "runShell");
        Assert.Equal(4, r.GetProperty("id").GetInt32());
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.Equal("unknownCommand", ErrorCode(r));
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task BadJson_ErrorAndConnectionStays()
    {
        await using var c = await StartAndConnectAsync();
        await c.SendLineAsync("{not json");
        var r = await c.ReadJsonAsync();
        Assert.Equal(0, r.GetProperty("id").GetInt32());
        Assert.Equal("badRequest", ErrorCode(r));
        var ok = await c.RequestAsync(5, "getStatus");
        Assert.True(ok.GetProperty("ok").GetBoolean());
    }

    [Theory]
    [InlineData("{\"id\":1}", 1)]
    [InlineData("{\"cmd\":\"getStatus\"}", 0)]
    [InlineData("{\"id\":1,\"cmd\":\"getStatus\",\"cmd\":\"installUpdate\"}", 1)]
    [InlineData("{\"id\":\"9\",\"cmd\":\"getStatus\"}", 0)]
    [InlineData("{\"id\":1.5,\"cmd\":\"getStatus\"}", 0)]
    [InlineData("{\"id\":6,\"cmd\":null}", 6)]
    [InlineData("{\"id\":6,\"cmd\":7}", 6)]
    [InlineData("[1,2]", 0)]
    [InlineData("null", 0)]
    [InlineData("", 0)]
    public async Task MalformedRequest_BadRequest_HandlerNotCalled(string line, int expectedId)
    {
        await using var c = await StartAndConnectAsync();
        await c.SendLineAsync(line);
        var r = await c.ReadJsonAsync();
        Assert.Equal("badRequest", ErrorCode(r));
        Assert.Equal(expectedId, r.GetProperty("id").GetInt32());
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task UnauthorizedClient_DisconnectedWithoutReply()
    {
        auth.Kind = null;
        await using var c = await StartAndConnectAsync();
        try
        {
            await c.SendLineAsync("{\"id\":1,\"cmd\":\"getStatus\"}");
        }
        catch (IOException)
        {
            // already disconnected
        }
        Assert.Null(await c.ReadLineAsync());
        Assert.Empty(handler.Calls);
        Assert.Empty(handler.Connected);
        Assert.Empty(server.Clients);
    }

    [Fact]
    public async Task SecondServerSameName_Throws()
    {
        await server.StartAsync(default);
        await using var second = NewServer(name, new FakeAuthorizer(), new EchoHandler());
        await Assert.ThrowsAsync<PipeNameTakenException>(() => second.StartAsync(default));
    }

    [Fact]
    public async Task ForeignFirstInstance_Throws()
    {
        using var foreign = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await Assert.ThrowsAsync<PipeNameTakenException>(() => server.StartAsync(default));
    }

    [Fact]
    public async Task NameStaysTaken_AfterClientsComeAndGo()
    {
        await server.StartAsync(default);
        for (var i = 0; i < 3; i++)
        {
            await using (var c = await RawClient.ConnectAsync(name))
                await c.RequestAsync(1, "getStatus");
        }
        auth.Kind = null;
        await using (var refused = await RawClient.ConnectAsync(name))
            Assert.Null(await refused.ReadLineAsync());
        await WaitUntilAsync(() => handler.Disconnected.Count == 3);
        Assert.Throws<UnauthorizedAccessException>(() =>
            new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.FirstPipeInstance).Dispose());
        auth.Kind = ClientKind.Discord;
        await using var again = await RawClient.ConnectAsync(name);
        Assert.True((await again.RequestAsync(2, "getStatus")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task SixteenClients_AllServed_SeventeenthWaitsForASlot()
    {
        await server.StartAsync(default);
        var clients = new List<RawClient>();
        try
        {
            for (var i = 0; i < 16; i++)
                clients.Add(await RawClient.ConnectAsync(name));
            foreach (var (c, i) in clients.Select((c, i) => (c, i)))
                Assert.True((await c.RequestAsync(i, "getStatus")).GetProperty("ok").GetBoolean());
            Assert.Equal(16, server.Clients.Count);

            var extra = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await Assert.ThrowsAsync<TimeoutException>(() => extra.ConnectAsync(500));
            extra.Dispose();

            await clients[0].DisposeAsync();
            clients.RemoveAt(0);
            await using var late = await RawClient.ConnectAsync(name);
            Assert.True((await late.RequestAsync(99, "getStatus")).GetProperty("ok").GetBoolean());
        }
        finally
        {
            foreach (var c in clients)
                await c.DisposeAsync();
        }
    }

    [Fact]
    public async Task Broadcast_ReachesAllClients()
    {
        await using var a = await StartAndConnectAsync();
        await using var b = await RawClient.ConnectAsync(name);
        await WaitUntilAsync(() => server.Clients.Count == 2);
        await server.BroadcastAsync("status", new { mode = "zapret" });
        foreach (var c in new[] { a, b })
            Assert.Equal("""{"event":"status","data":{"mode":"zapret"}}""", (await c.ReadJsonAsync()).GetRawText());
    }

    [Fact]
    public async Task Send_ReachesOnlyThatClient()
    {
        await using var a = await StartAndConnectAsync();
        await WaitUntilAsync(() => server.Clients.Count == 1);
        var first = server.Clients[0].ConnectionId;
        await using var b = await RawClient.ConnectAsync(name);
        await WaitUntilAsync(() => server.Clients.Count == 2);
        await server.SendAsync(first, "probeRequest", new Marker("1"));
        await server.SendAsync("no-such-connection", "probeRequest", new Marker("2"));
        Assert.Equal("probeRequest", (await a.ReadJsonAsync()).GetProperty("event").GetString());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b.ReadLineAsync(300));
    }

    [Fact]
    public async Task RateLimited_SecondSetEnabled()
    {
        await using var c = await StartAndConnectAsync();
        Assert.True((await c.RequestAsync(1, "setEnabled", """{"enabled":true}""")).GetProperty("ok").GetBoolean());
        var r = await c.RequestAsync(2, "setEnabled", """{"enabled":false}""");
        Assert.Equal("rateLimited", ErrorCode(r));
        Assert.Equal(2, r.GetProperty("id").GetInt32());
        Assert.Single(handler.Calls);
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.True((await c.RequestAsync(3, "setEnabled", """{"enabled":false}""")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task RateLimited_BuildDiagnosticsTwice()
    {
        await using var c = await StartAndConnectAsync();
        Assert.True((await c.RequestAsync(1, "buildDiagnostics")).GetProperty("ok").GetBoolean());
        Assert.Equal("rateLimited", ErrorCode(await c.RequestAsync(2, "buildDiagnostics")));
        Assert.True((await c.RequestAsync(3, "checkUpdate")).GetProperty("ok").GetBoolean());
        Assert.Equal("rateLimited", ErrorCode(await c.RequestAsync(4, "checkUpdate")));
    }

    [Fact]
    public async Task RateLimit_IsGlobalAcrossClients()
    {
        await using var a = await StartAndConnectAsync();
        await using var b = await RawClient.ConnectAsync(name);
        Assert.True((await a.RequestAsync(1, "selectStrategy", """{"id":"general"}""")).GetProperty("ok").GetBoolean());
        Assert.Equal("rateLimited", ErrorCode(await b.RequestAsync(1, "startProbe")));
    }

    [Fact]
    public async Task AppClient_OnlyAppAllowedCommands()
    {
        auth.Kind = ClientKind.App;
        await using var c = await StartAndConnectAsync();
        Assert.True((await c.RequestAsync(1, "getStatus")).GetProperty("ok").GetBoolean());
        foreach (var (cmd, i) in new[] { "installUpdate", "startProbe", "selectStrategy", "setSetting", "checkUpdate", "stopConflict", "hello", "reportVoice", "reportProbeResult" }
                     .Select((c, i) => (c, i)))
            Assert.Equal("notAllowed", ErrorCode(await c.RequestAsync(10 + i, cmd)));
        Assert.True((await c.RequestAsync(2, "setEnabled", """{"enabled":true}""")).GetProperty("ok").GetBoolean());
        Assert.True((await c.RequestAsync(3, "buildDiagnostics")).GetProperty("ok").GetBoolean());
        Assert.Equal(["getStatus", "setEnabled", "buildDiagnostics"], handler.Calls);
    }

    [Fact]
    public async Task NotAllowed_DoesNotUseRateBudget()
    {
        auth.Kind = ClientKind.App;
        await using var c = await StartAndConnectAsync();
        Assert.Equal("notAllowed", ErrorCode(await c.RequestAsync(1, "startProbe")));
        Assert.True((await c.RequestAsync(2, "setEnabled", """{"enabled":true}""")).GetProperty("ok").GetBoolean());
    }

    [Theory, InlineData("hello"), InlineData("reportVoice"), InlineData("reportProbeResult")]
    public async Task InstallerClient_DiscordOnly_NotAllowed(string cmd)
    {
        auth.Kind = ClientKind.Installer;
        await using var c = await StartAndConnectAsync();
        Assert.Equal("notAllowed", ErrorCode(await c.RequestAsync(1, cmd)));
        Assert.True((await c.RequestAsync(2, "installUpdate")).GetProperty("ok").GetBoolean());
        Assert.Equal(["installUpdate"], handler.Calls);
    }

    [Fact]
    public async Task HandlerThrows_InternalWithoutMessage()
    {
        handler.Override = (_, _) => throw new InvalidOperationException(@"secret C:\Users\x path");
        await using var c = await StartAndConnectAsync();
        var r = await c.RequestAsync(8, "getStatus");
        Assert.Equal("internal", ErrorCode(r));
        Assert.DoesNotContain("secret", r.GetRawText());
        Assert.True(c.Pipe.IsConnected);
    }

    [Fact]
    public async Task CommandException_CodeAndMessage()
    {
        handler.Override = (_, _) => throw new CommandException("discordNotRunning", "Discord is not running");
        await using var c = await StartAndConnectAsync();
        var r = await c.RequestAsync(9, "getStatus");
        Assert.Equal("""{"id":9,"ok":false,"error":{"code":"discordNotRunning","message":"Discord is not running"}}""", r.GetRawText());
    }

    [Fact]
    public async Task CommandException_UnknownCode_BecomesInternal()
    {
        handler.Override = (_, _) => throw new CommandException("pwned", "x");
        await using var c = await StartAndConnectAsync();
        Assert.Equal("internal", ErrorCode(await c.RequestAsync(9, "getStatus")));
    }

    [Fact]
    public async Task SlowCommand_DoesNotBlockOtherRequestsOfTheSameClient()
    {
        var release = new TaskCompletionSource();
        handler.Override = async (req, ct) =>
        {
            if (req.Cmd == "startProbe")
                await release.Task.WaitAsync(ct);
            return new { echo = req.Cmd };
        };
        await using var c = await StartAndConnectAsync();
        await c.SendLineAsync("{\"id\":1,\"cmd\":\"startProbe\"}");
        var r = await c.RequestAsync(2, "reportProbeResult", "{}");
        Assert.Equal(2, r.GetProperty("id").GetInt32());
        release.SetResult();
        Assert.Equal(1, (await c.ReadJsonAsync()).GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task TooManyInFlight_Busy()
    {
        var release = new TaskCompletionSource();
        handler.Override = async (req, ct) => { await release.Task.WaitAsync(ct); return null; };
        await using var c = await StartAndConnectAsync();
        for (var i = 1; i <= ControlPipeServer.MaxInFlightPerClient; i++)
            await c.SendLineAsync($"{{\"id\":{i},\"cmd\":\"getStatus\"}}");
        await WaitUntilAsync(() => handler.Calls.Count == ControlPipeServer.MaxInFlightPerClient);
        var r = await c.RequestAsync(100, "getStatus");
        Assert.Equal("busy", ErrorCode(r));
        release.SetResult();
    }

    [Fact]
    public async Task OversizedLine_DisconnectsThatClientOnly()
    {
        await using var bad = await StartAndConnectAsync();
        await using var good = await RawClient.ConnectAsync(name);
        await WaitUntilAsync(() => server.Clients.Count == 2);
        try
        {
            await bad.SendLineAsync("{\"id\":1,\"cmd\":\"" + new string('x', 70000) + "\"}");
        }
        catch (IOException)
        {
        }
        Assert.Null(await bad.ReadLineAsync());
        await WaitUntilAsync(() => handler.Disconnected.Count == 1);
        Assert.True((await good.RequestAsync(1, "getStatus")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task ClientGone_OnDisconnectedAndRemoved()
    {
        var c = await StartAndConnectAsync();
        await WaitUntilAsync(() => server.Clients.Count == 1);
        await c.DisposeAsync();
        await WaitUntilAsync(() => handler.Disconnected.Count == 1);
        Assert.Empty(server.Clients);
        Assert.Equal(Assert.Single(handler.Connected), Assert.Single(handler.Disconnected));
    }

    [Fact]
    public async Task ProductionAcl_UserCanConnectWithReadWrite_ButCannotCreateInstances()
    {
        if (ProcessIdentity.IsElevatedAdmin(Environment.ProcessId))
            return;   // an administrator may create instances: nothing to show
        var me = WindowsIdentity.GetCurrent().User!;
        var prodName = NewPipeName();
        await using var prod = NewServer(prodName, auth, handler, time, () => PipeAcl.Create([me]));
        await prod.StartAsync(default);

        // A registered user connects with the production rights (read/write, no FILE_CREATE_PIPE_INSTANCE) ...
        await using (var c = await RawClient.ConnectAsync(prodName))
            Assert.True((await c.RequestAsync(1, "getStatus")).GetProperty("ok").GetBoolean());
        // ... but may not add an instance (it could otherwise answer Discord's connections itself).
        Assert.Throws<UnauthorizedAccessException>(() =>
            new NamedPipeServerStream(prodName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous).Dispose());
        // The server process (a normal user here, SYSTEM in production) could not create the spare instance either,
        // so it recycled the first one: the next client still gets in.
        await WaitUntilAsync(() => handler.Disconnected.Count == 1);
        await using var again = await RawClient.ConnectAsync(prodName);
        Assert.True((await again.RequestAsync(2, "getStatus")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Dispose_ClosesClients_AndFreesName()
    {
        await using var c = await StartAndConnectAsync();
        await WaitUntilAsync(() => server.Clients.Count == 1);
        await server.DisposeAsync();
        Assert.Null(await c.ReadLineAsync());
        using var again = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.FirstPipeInstance);
    }

    [Fact]
    public async Task Event_Serialization_UsesTunnelJson()
    {
        await using var c = await StartAndConnectAsync();
        await WaitUntilAsync(() => server.Clients.Count == 1);
        await server.BroadcastAsync("status", new PipeError("x", "Андрей"));
        var e = await c.ReadJsonAsync();
        Assert.Equal("Андрей", e.GetProperty("data").GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Undefined, e.TryGetProperty("Data", out _) ? JsonValueKind.Object : JsonValueKind.Undefined);
    }
}
