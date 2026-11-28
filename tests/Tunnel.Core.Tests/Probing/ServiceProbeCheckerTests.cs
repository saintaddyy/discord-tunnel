using System.Diagnostics;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Probing;

namespace Tunnel.Core.Tests.Probing;

public sealed class ServiceProbeCheckerTests : IDisposable
{
    private readonly LocalProbeServer listener = new();

    public void Dispose() => listener.Dispose();

    private ProbeTarget T(string id, string path, long minBytes) => new(id, listener.Http(path), ProbeKind.HttpGet, minBytes, false, null);

    private ProbeTarget Ws(string id, string path) => new(id, listener.Ws(path), ProbeKind.WebSocketHello, 0, false, null);

    private static ServiceProbeChecker Checker(params ProbeTarget[] targets) => new(targets, TimeSpan.FromSeconds(8));

    [Fact] public void ClientKind_Service() => Assert.Equal("service", Checker().ClientKind);

    [Fact] public async Task Big_MeetsMinBytes() => Assert.True((await Checker(T("big", "/big", 32768)).RunAsync(["big"], default))[0].Ok);

    [Fact] public async Task Small_FailsMinBytes() => Assert.False((await Checker(T("s", "/small", 32768)).RunAsync(["s"], default))[0].Ok);

    [Fact]
    public async Task MinBytesZero_ReadsToEnd()
    {
        var r = (await Checker(T("b", "/big", 0)).RunAsync(["b"], default))[0];
        Assert.True(r.Ok);
        Assert.Equal(40_000, r.Bytes);
        Assert.NotNull(r.LatencyMs);
        Assert.Null(r.Error);
    }

    [Fact] public async Task Status500_Fails() => Assert.False((await Checker(T("e", "/500", 0)).RunAsync(["e"], default))[0].Ok);

    [Fact] public async Task Status404_Ok() => Assert.True((await Checker(T("n", "/nothing", 0)).RunAsync(["n"], default))[0].Ok);

    [Fact] public async Task Redirect_Followed() => Assert.True((await Checker(T("r", "/redirect", 32768)).RunAsync(["r"], default))[0].Ok);

    [Fact]
    public async Task EachCheck_NewConnection()
    {
        var c = Checker(T("a", "/small", 0), T("b", "/small", 0));
        await c.RunAsync(["a", "b"], default);
        Assert.Equal(2, listener.DistinctRemoteEndpoints.Count);
    }

    [Fact]
    public async Task SameTargetTwice_NewConnectionEachRun()
    {
        var c = Checker(T("a", "/small", 0));
        await c.RunAsync(["a"], default);
        await c.RunAsync(["a"], default);
        Assert.Equal(2, listener.DistinctRemoteEndpoints.Count);
    }

    [Fact] public async Task WebSocketHello_Op10() => Assert.True((await Checker(Ws("g", "/ws")).RunAsync(["g"], default))[0].Ok);

    [Fact] public async Task WebSocketHello_WrongOp_Fails() => Assert.False((await Checker(Ws("g", "/ws-bad")).RunAsync(["g"], default))[0].Ok);

    [Fact]
    public async Task Unreachable_ReportsError_DoesNotThrow()
    {
        var port = LocalProbeServer.FreePort();
        var c = new ServiceProbeChecker(
            [new("x", $"http://127.0.0.1:{port}/", ProbeKind.HttpGet, 0, false, null),
             new("w", $"ws://127.0.0.1:{port}/", ProbeKind.WebSocketHello, 0, false, null)],
            TimeSpan.FromSeconds(8));
        var r = await c.RunAsync(["x", "w"], default);
        Assert.All(r, x => { Assert.False(x.Ok); Assert.NotNull(x.Error); Assert.Null(x.LatencyMs); });
    }

    [Fact]
    public async Task UnknownTarget_Reported()
    {
        var r = await Checker(T("a", "/small", 0)).RunAsync(["zzz"], default);
        Assert.Equal(new CheckResult("zzz", false, null, 0, "unknown target"), r[0]);
    }

    [Fact]
    public async Task Results_InRequestedOrder()
    {
        var r = await Checker(T("a", "/small", 0), T("b", "/500", 0)).RunAsync(["b", "a"], default);
        Assert.Equal(["b", "a"], r.Select(x => x.TargetId));
    }

    [Fact]
    public async Task BigBody_StopsAtMinBytes()
    {
        // /huge: 5 MB in 64 KB chunks every 100 ms ≈ 8 s for the full body.
        var sw = Stopwatch.StartNew();
        var r = (await Checker(T("h", "/huge", 32768)).RunAsync(["h"], default))[0];
        sw.Stop();
        Assert.True(r.Ok, r.Error);
        Assert.True(r.Bytes >= 32768 && r.Bytes < 200_000, $"bytes {r.Bytes}");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Timeout_ReportsError()
    {
        // /huge with MinBytes 0 reads to the end, which takes ~8 s; a 1 s timeout must cut it.
        var c = new ServiceProbeChecker([T("h", "/huge", 0)], TimeSpan.FromSeconds(1));
        var sw = Stopwatch.StartNew();
        var r = (await c.RunAsync(["h"], default))[0];
        Assert.False(r.Ok);
        Assert.Equal("timeout", r.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task OuterCancellation_Throws()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Checker(T("h", "/huge", 0)).RunAsync(["h"], cts.Token));
    }
}
