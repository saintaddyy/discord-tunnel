using System.Collections.Concurrent;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;
using Tunnel.Core.Diagnostics;
using Tunnel.Platform.Pipes;
using Tunnel.Service.Tests.Fakes;

namespace Tunnel.Service.Tests;

public sealed class PipeRoundTripTests : IAsyncLifetime
{
    private readonly Harness h = new();
    private readonly string pipeName = "Tunnel-test-" + Guid.NewGuid().ToString("N");
    private ControlPipeServer server = null!;

    public async Task InitializeAsync()
    {
        h.Config = h.Config with { SelectedStrategy = "s1" };
        h.State = h.State with { LastProbe = Harness.Probe("s1"), LastWorkingStrategy = "s1" };
        await h.StartAsync();
        var handler = new CommandHandler(h.C, new DiagnosticsBuilder(h.Paths, new FakeDiagnosticsSource(), h.Time));
        var me = WindowsIdentity.GetCurrent().User!;
        server = new ControlPipeServer(pipeName, () => PipeAcl.Create(TunnelWorker.UserSids([new UserRegistration(me.Value, "me", "", "", [])], NullLogger.Instance)),
            new InstallerAuthorizer(), handler, new RestartRateLimiter(TimeProvider.System), NullLogger<ControlPipeServer>.Instance);
        TunnelWorker.WireStatus(h.C, server, NullLogger.Instance);
        await server.StartAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await server.DisposeAsync();
        await h.DisposeAsync();
    }

    [Fact]
    public async Task GetStatus_OverRealPipe()
    {
        await using var client = new ControlPipeClient(pipeName);
        var events = new ConcurrentQueue<PipeEvent>();
        client.EventReceived += events.Enqueue;
        await client.ConnectAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

        var status = (await client.SendAsync(Commands.GetStatus, null, CancellationToken.None))!.Value.Deserialize<StatusDto>(TunnelJson.Options)!;
        Assert.Equal("zapret", status.Mode);
        Assert.Equal(BypassState.Off, status.State);

        await h.DiscordAsync(1);
        await client.SendAsync(Commands.SetEnabled, new SetEnabledArgs(false), CancellationToken.None);
        await h.AdvanceAsync(TimeSpan.FromMilliseconds(200));

        // The event travels through the debounce, the server's broadcast and the real pipe: poll for it with a generous deadline.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !events.Any(e => e.Event == Events.Status))
            await Task.Delay(20);
        Assert.Contains(events, e => e.Event == Events.Status);
        var pushed = events.Last(e => e.Event == Events.Status).Data.Deserialize<StatusDto>(TunnelJson.Options)!;
        Assert.Equal((BypassState.Off, StatusReason.ManualOff, false), (pushed.State, pushed.Reason, pushed.ManualOverride));
    }

    [Fact]
    public void UserSids_SkipsUnparsableEntries()
    {
        var sids = TunnelWorker.UserSids(
            [new UserRegistration("S-1-5-21-1-2-3-1001", "a", "", "", []), new UserRegistration("not a sid", "b", "", "", []), null!],
            NullLogger.Instance);
        Assert.Equal(["S-1-5-21-1-2-3-1001"], sids.Select(s => s.Value));
    }

    private sealed class InstallerAuthorizer : IClientAuthorizer
    {
        public ClientInfo? Authorize(string connectionId, int pid) => new(connectionId, pid, ClientKind.Installer, null);
    }
}
