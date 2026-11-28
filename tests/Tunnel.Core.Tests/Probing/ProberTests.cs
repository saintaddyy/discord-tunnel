using System.Net;
using Microsoft.Extensions.Time.Testing;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Probing;
using Tunnel.Core.Tests.Fakes;

namespace Tunnel.Core.Tests.Probing;

public class ProberTests
{
    private readonly FakeTimeProvider time = new();
    private readonly FakeWinwsRunner runner = new();
    private readonly FakeDnsCheck dns = new();
    private readonly ScriptedChecker primary;
    private readonly ScriptedChecker fallback;
    private readonly Prober prober;
    private readonly List<ProbeProgress> progress = [];

    private static readonly string[] DiscordIds = [.. ProbeTargets.Discord.Select(t => t.Id)];

    public ProberTests()
    {
        primary = new ScriptedChecker(runner, "mod");
        fallback = new ScriptedChecker(runner, "service");
        prober = new Prober(runner, dns, time, new ProbingOptions());
        // Typical DPI block: Discord fails without a working strategy, control always passes.
        Func<string?, string, bool> blocked = (running, target) => target.StartsWith("control") || running is not null;
        primary.Ok = blocked;
        fallback.Ok = blocked;
    }

    private sealed class SyncProgress(List<ProbeProgress> list) : IProgress<ProbeProgress>
    {
        public void Report(ProbeProgress value) => list.Add(value);
    }

    /// <summary>Advances fake time until the task completes (settle delays, per-strategy timeouts).</summary>
    private async Task<T> Drive<T>(Task<T> task)
    {
        // Bounded by real time, not by a number of yields: 10 000 yields can pass in milliseconds while a busy runner has not
        // yet run the prober's continuations, and the old loop then fell through to an await that never ended.
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Yield();
        }
        Assert.True(task.IsCompleted, "the probe did not finish within 10 s");
        return await task;
    }

    private Task<ProbeRun> Run(params StrategyInfo[] strategies) =>
        Drive(prober.RunAsync(strategies, "1.9.0", primary, fallback, new SyncProgress(progress), CancellationToken.None));

    private static StrategyInfo S(string id, bool supported = true) => FakeWinwsRunner.Strategy(id, supported);

    [Fact]
    public async Task PicksFastestWorking()
    {
        primary.Ok = (running, target) => target.StartsWith("control") || running is "B" or "C" || (running == "A" && target == "api");
        primary.Latency = (running, _) => running == "B" ? 300 : 90;
        var run = await Run(S("A"), S("B"), S("C"));
        Assert.Equal("C", run.Best);
        Assert.Null(run.Abort);
        Assert.Equal(ProbeOutcome.Partial, run.Report.Results[0].Outcome);
        Assert.Equal(["A", "B", "C"], run.Report.Results.Select(r => r.StrategyId));
        Assert.Equal("1.9.0", run.Report.Version);
        Assert.Equal(time.GetUtcNow(), run.Report.At);
    }

    [Fact]
    public async Task OneAtATime_StopsBetween()
    {
        await Run(S("A"), S("B"));
        Assert.Equal("stop", runner.Log[0]);
        Assert.Equal(["start A", "stop", "start B", "stop"], runner.Log.Skip(1));
        Assert.False(runner.IsRunning);
    }

    [Fact]
    public async Task ChecksRunOnlyDiscordTargets_WhileStrategyRunning()
    {
        await Run(S("A"));
        var strategyCalls = primary.Calls.Where(c => c.Running == "A").ToList();
        Assert.Single(strategyCalls);
        Assert.Equal(DiscordIds, strategyCalls[0].Targets);
    }

    [Fact]
    public async Task Baseline_RecordedWithoutWinws()
    {
        var run = await Run(S("A"));
        Assert.Null(primary.Calls[0].Running);
        Assert.Equal(ProbeTargets.All.Select(t => t.Id), primary.Calls[0].Targets);
        Assert.True(run.Report.Baseline.ControlOk);
        Assert.True(run.Report.Baseline.DnsOk);
        Assert.False(run.Report.Baseline.DiscordOkWithoutBypass);
        Assert.Contains("discord.com", dns.Queries);
        Assert.Contains("gateway.discord.gg", dns.Queries);
    }

    [Fact]
    public async Task SettleDelay_BeforeChecks()
    {
        var task = prober.RunAsync([S("A")], "v", primary, fallback, null, CancellationToken.None);
        await Task.Yield();
        Assert.Equal("start A", runner.Log.Last());
        Assert.DoesNotContain(primary.Calls, c => c.Running == "A");
        time.Advance(TimeSpan.FromMilliseconds(1400));
        Assert.DoesNotContain(primary.Calls, c => c.Running == "A");
        time.Advance(TimeSpan.FromMilliseconds(200));
        await Drive(task);
        Assert.Contains(primary.Calls, c => c.Running == "A");
    }

    [Fact]
    public async Task NoControl_AbortsNoInternet()
    {
        primary.Ok = (_, _) => false;
        var run = await Run(S("A"), S("B"));
        Assert.Equal(StatusReason.NoInternet, run.Abort);
        Assert.DoesNotContain(runner.Log, l => l.StartsWith("start"));
        Assert.Empty(run.Report.Results);
        Assert.Null(run.Best);
        Assert.False(run.Report.Baseline.ControlOk);
    }

    [Fact]
    public async Task OneControlOk_IsEnough()
    {
        primary.Ok = (running, target) => target == "control-ya" || running is not null;
        var run = await Run(S("A"));
        Assert.Null(run.Abort);
        Assert.Equal("A", run.Best);
    }

    [Fact]
    public async Task PoisonedDns_AbortsDnsProblem()
    {
        dns.Answers["gateway.discord.gg"] = [IPAddress.Parse("0.0.0.0")];
        var run = await Run(S("A"));
        Assert.Equal(StatusReason.DnsProblem, run.Abort);
        Assert.False(run.Report.Baseline.DnsOk);
        Assert.DoesNotContain(runner.Log, l => l.StartsWith("start"));
    }

    [Fact]
    public async Task NoInternet_WinsOverDns()
    {
        primary.Ok = (_, _) => false;
        dns.Default = [];
        Assert.Equal(StatusReason.NoInternet, (await Run(S("A"))).Abort);
    }

    [Fact]
    public async Task Probe_FilesMissing_AbortsWithReason()
    {
        runner.Script["B"] = StartFailure.FilesMissing;
        var run = await Run(S("A"), S("B"), S("C"));
        Assert.Equal(StatusReason.FilesMissing, run.Abort);
        Assert.DoesNotContain("start C", runner.Log);
        Assert.False(runner.IsRunning);
        Assert.Equal("stop", runner.Log.Last());
        Assert.Null(run.Best);
        Assert.Equal(new ProbeProgress(false, 3, 3, null), progress.Last());
    }

    [Fact]
    public async Task ExitedEarly_FailsThatStrategy_Continues()
    {
        runner.Script["A"] = StartFailure.ExitedEarly;
        runner.Script["B"] = StartFailure.LaunchError;
        var run = await Run(S("A"), S("B"), S("C"));
        Assert.Null(run.Abort);
        Assert.Equal([ProbeOutcome.Fail, ProbeOutcome.Fail, ProbeOutcome.Ok], run.Report.Results.Select(r => r.Outcome));
        Assert.Equal("C", run.Best);
        Assert.DoesNotContain(primary.Calls, c => c.Running is "A" or "B");
    }

    [Fact]
    public async Task UnsupportedSkipped_NotStarted()
    {
        var run = await Run(S("A"), S("U", supported: false), S("C"));
        Assert.DoesNotContain("start U", runner.Log);
        Assert.Equal(ProbeOutcome.Unsupported, run.Report.Results[1].Outcome);
        Assert.Equal("U", run.Report.Results[1].StrategyId);
    }

    [Fact]
    public async Task NoneWorks_BestNull_NoAbort()
    {
        primary.Ok = (_, target) => target.StartsWith("control");
        var run = await Run(S("A"), S("B"));
        Assert.Null(run.Abort);
        Assert.Null(run.Best);
        Assert.All(run.Report.Results, r => Assert.Equal(ProbeOutcome.Fail, r.Outcome));
    }

    [Fact]
    public async Task ModGone_FallsBackToService()
    {
        primary.UnavailableFromCall = 3; // baseline = call 1, A = call 2, B = call 3 → fallback from B on
        var run = await Run(S("A"), S("B"), S("C"));
        Assert.Equal(["A", "B"], primary.Calls.Where(c => c.Running is not null).Select(c => c.Running!)); // B attempted, threw; C never
        Assert.Contains(fallback.Calls, c => c.Running == "B");
        Assert.Contains(fallback.Calls, c => c.Running == "C");
        Assert.All(run.Report.Results, r => Assert.Equal(ProbeOutcome.Ok, r.Outcome));
        Assert.Equal("service", run.Report.Client); // 2 of 3 strategies by the service
        Assert.Equal(["stop", "start A", "stop", "start B", "stop", "start C", "stop"], runner.Log);
    }

    [Fact]
    public async Task ModAllTheWay_ClientMod()
    {
        primary.UnavailableFromCall = 4; // only C falls back
        var run = await Run(S("A"), S("B"), S("C"));
        Assert.Equal("mod", run.Report.Client);
    }

    [Fact]
    public async Task ModGoneAtBaseline_ServiceDoesEverything()
    {
        primary.UnavailableFromCall = 1;
        var run = await Run(S("A"));
        Assert.Equal("service", run.Report.Client);
        Assert.Equal("A", run.Best);
    }

    [Fact]
    public async Task HangingChecker_PerStrategyTimeout_Fail()
    {
        // checks hang only while A runs; the 25 s per-strategy timeout must turn that into Fail and move on
        var hanging = new HangOn(primary, runner, "A");
        var res = await Drive(prober.RunAsync([S("A"), S("B")], "v", hanging, fallback, null, CancellationToken.None));
        Assert.Equal(ProbeOutcome.Fail, res.Report.Results[0].Outcome);
        Assert.Equal(ProbeOutcome.Ok, res.Report.Results[1].Outcome);
        Assert.Equal("B", res.Best);
    }

    private sealed class HangOn(ScriptedChecker inner, FakeWinwsRunner r, string strategy) : IProbeChecker
    {
        public string ClientKind => inner.ClientKind;

        public async Task<IReadOnlyList<CheckResult>> RunAsync(IReadOnlyList<string> targetIds, CancellationToken ct)
        {
            if (r.Running == strategy)
                await Task.Delay(Timeout.Infinite, ct);
            return await inner.RunAsync(targetIds, ct);
        }
    }

    [Fact]
    public async Task Progress_ReportsEachStrategy()
    {
        await Run(S("A"), S("U", supported: false), S("C"));
        Assert.Equal(
            [new ProbeProgress(true, 0, 3, "A"), new(true, 1, 3, "U"), new(true, 2, 3, "C"), new(false, 3, 3, null)],
            progress);
    }

    [Fact]
    public async Task Cancellation_StopsWinws_Rethrows()
    {
        using var cts = new CancellationTokenSource();
        var task = prober.RunAsync([S("A"), S("B")], "v", primary, fallback, null, cts.Token);
        await Task.Yield();
        Assert.Equal("start A", runner.Log.Last());
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal("stop", runner.Log.Last());
        Assert.False(runner.IsRunning);
        Assert.DoesNotContain("start B", runner.Log);
    }

    [Fact]
    public async Task CheckOne_StartSettleChecksStop()
    {
        var r = await Drive(prober.CheckOneAsync(S("A"), primary, CancellationToken.None));
        Assert.Equal(ProbeOutcome.Ok, r.Outcome);
        Assert.Equal(["start A", "stop"], runner.Log);
    }

    [Fact]
    public async Task CheckOne_StartFailure_Fail()
    {
        runner.Script["A"] = StartFailure.ExitedEarly;
        var r = await Drive(prober.CheckOneAsync(S("A"), primary, CancellationToken.None));
        Assert.Equal(ProbeOutcome.Fail, r.Outcome);
        Assert.False(runner.IsRunning);
    }

    [Fact]
    public async Task CheckRunning_DoesNotTouchRunner()
    {
        var r = await Drive(prober.CheckRunningAsync("A", primary, CancellationToken.None));
        Assert.Empty(runner.Log);
        Assert.Equal("A", r.StrategyId);
        Assert.Equal(DiscordIds, primary.Calls.Single().Targets);
    }
}
