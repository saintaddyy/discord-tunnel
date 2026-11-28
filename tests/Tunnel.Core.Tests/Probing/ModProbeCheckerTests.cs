using Microsoft.Extensions.Time.Testing;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Probing;

namespace Tunnel.Core.Tests.Probing;

public class ModProbeCheckerTests
{
    private readonly FakeTimeProvider time = new();

    private ModProbeChecker Make(Action<ProbeRequestDto> onSend, bool reuse = false) =>
        new(r => { onSend(r); return Task.CompletedTask; }, time, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(30), reuse);

    [Fact] public void ClientKind_Mod() => Assert.Equal("mod", Make(_ => { }).ClientKind);

    [Fact]
    public async Task Mod_RelaysAndCompletes()
    {
        ProbeRequestDto? sent = null; var mod = new ModProbeChecker(r => { sent = r; return Task.CompletedTask; }, time, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(30));
        var task = mod.RunAsync(["api"], default);
        mod.Complete(new ProbeResultArgs(sent!.ProbeId, [new("api", true, 80, 100, null), new("evil", true, 1, 1, null)]));
        var res = await task;
        Assert.Single(res); Assert.Equal("api", res[0].TargetId);
    }

    [Fact]
    public async Task Request_Shape()
    {
        ProbeRequestDto? sent = null;
        var mod = Make(r => sent = r, reuse: true);
        var task = mod.RunAsync(["api", "cdn"], default);
        Assert.NotNull(sent);
        Assert.Equal(32, sent!.ProbeId.Length);
        Assert.Equal(["api", "cdn"], sent.TargetIds);
        Assert.Equal(8000, sent.TimeoutMs);
        Assert.True(sent.ReuseSession);
        mod.Complete(new ProbeResultArgs(sent.ProbeId, []));
        await task;
    }

    [Fact]
    public async Task Mod_Timeout_Throws()
    {
        var mod = Make(_ => { });
        var task = mod.RunAsync(["api"], default);
        time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(task.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<ProbeCheckerUnavailableException>(() => task);
    }

    [Fact]
    public async Task Disconnected_Throws()
    {
        var mod = Make(_ => { });
        var task = mod.RunAsync(["api"], default);
        mod.Disconnected();
        await Assert.ThrowsAsync<ProbeCheckerUnavailableException>(() => task);
    }

    [Fact]
    public async Task SendFails_Throws()
    {
        var mod = new ModProbeChecker(_ => throw new IOException("pipe broken"), time, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<ProbeCheckerUnavailableException>(() => mod.RunAsync(["api"], default));
    }

    [Fact]
    public async Task UnknownProbeId_Ignored()
    {
        ProbeRequestDto? sent = null;
        var mod = Make(r => sent = r);
        var task = mod.RunAsync(["api"], default);
        mod.Complete(new ProbeResultArgs("other", [new("api", true, 1, 1, null)]));
        Assert.False(task.IsCompleted);
        mod.Complete(new ProbeResultArgs(sent!.ProbeId, [new("api", false, null, 0, "x")]));
        Assert.False((await task)[0].Ok);
    }

    [Fact]
    public async Task MissingTarget_CountsFailed_NullEntriesDropped()
    {
        ProbeRequestDto? sent = null;
        var mod = Make(r => sent = r);
        var task = mod.RunAsync(["api", "cdn"], default);
        mod.Complete(new ProbeResultArgs(sent!.ProbeId, [null!, new("cdn", true, 5, 10, null)]));
        var res = await task;
        Assert.Equal(["api", "cdn"], res.Select(r => r.TargetId));
        Assert.Equal(new CheckResult("api", false, null, 0, "no result"), res[0]);
        Assert.True(res[1].Ok);
    }

    [Fact]
    public async Task LateResult_AfterCompletion_Ignored()
    {
        ProbeRequestDto? sent = null;
        var mod = Make(r => sent = r);
        var task = mod.RunAsync(["api"], default);
        mod.Complete(new ProbeResultArgs(sent!.ProbeId, [new("api", true, 1, 1, null)]));
        await task;
        mod.Complete(new ProbeResultArgs(sent.ProbeId, [new("api", false, 1, 1, null)])); // no throw
    }

    [Fact]
    public async Task Cancellation_Throws()
    {
        using var cts = new CancellationTokenSource();
        var mod = Make(_ => { });
        var task = mod.RunAsync(["api"], cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }
}
