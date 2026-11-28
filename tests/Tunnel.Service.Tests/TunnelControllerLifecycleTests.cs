using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Control;
using Tunnel.Platform.Services;
using Tunnel.Service.Tests.Fakes;

namespace Tunnel.Service.Tests;

public sealed class TunnelControllerLifecycleTests : IAsyncLifetime
{
    private readonly Harness h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await h.DisposeAsync();

    private static readonly ConflictInfo Gdpi = new("service:GoodbyeDPI", "service", "GoodbyeDPI");

    private void Selected(string id, string client = "mod")
    {
        h.Config = h.Config with { SelectedStrategy = id };
        h.State = h.State with { LastProbe = Harness.Probe(id, client), LastWorkingStrategy = id };
    }

    [Fact]
    public async Task DiscordStart_StartsSelectedStrategy()
    {
        Selected("s2");
        await h.StartAsync();
        await h.DiscordAsync(3);

        Assert.Equal("s2", h.Runner.Running);
        Assert.Equal(1, h.Runner.Starts);
        var s = h.C.Status;
        Assert.Equal((BypassState.On, Health.Green, StatusReason.Ok), (s.State, s.Health, s.Reason));
        Assert.True(s.Enabled);
        Assert.True(s.DiscordRunning);
        Assert.Equal("s2", s.Strategy);
    }

    [Fact]
    public async Task DiscordStart_NoProbeYet_ProbesThenStartsBest()
    {
        h.Net.Working.Add("s3");
        await h.StartAsync();
        await h.DiscordAsync(1);

        Assert.Equal("s3", h.Runner.Running);
        Assert.Equal("s3", h.SavedConfig.SelectedStrategy);
        var st = h.SavedState;
        Assert.Equal("s3", st.LastWorkingStrategy);
        Assert.Equal("service", st.LastProbe!.Client);   // no mod connected
        Assert.Equal(Harness.Version, st.LastProbe.Version);
        Assert.Equal(StatusReason.Ok, h.C.Status.Reason);
        Assert.Equal(ProbeOutcome.Ok, h.C.Status.Strategies.Single(x => x.Id == "s3").LastResult!.Outcome);
    }

    /// <summary>winws did not start, so nothing counts as running, but the attempt may have loaded the driver: it is stopped when
    /// Discord is gone, not left behind until some later session.</summary>
    [Fact]
    public async Task FailedStart_StillStopsWinDivert_WhenDiscordIsGone()
    {
        Selected("s1");
        h.Runner.Script["s1"] = StartFailure.LaunchError;
        await h.StartAsync();
        await h.DiscordAsync(1);
        Assert.False(h.Runner.IsRunning);
        h.Services.Status["WinDivert"] = SvcStatus.Running;
        Assert.Empty(h.Services.Stops);

        await h.DiscordAsync(0);
        await h.AdvanceAsync(TimeSpan.FromSeconds(12));
        Assert.Contains("WinDivert", h.Services.Stops);
    }

    /// <summary>No start was attempted: a WinDivert that someone else loaded is not Tunnel's to stop.</summary>
    [Fact]
    public async Task NoStartAttempt_LeavesAForeignWinDivertAlone()
    {
        Selected("s1");
        h.Config = h.Config with { AutoOn = false };
        h.Services.Status["WinDivert"] = SvcStatus.Running;
        await h.StartAsync();
        await h.DiscordAsync(1);
        Assert.Equal(0, h.Runner.Starts);
        await h.DiscordAsync(0);
        await h.AdvanceAsync(TimeSpan.FromSeconds(12));
        Assert.Empty(h.Services.Stops);
    }

    [Fact]
    public async Task LastExit_StopsAfterGrace_AndStopsWinDivert()
    {
        Selected("s1");
        h.Services.Status["WinDivert"] = SvcStatus.Running;
        await h.StartAsync();
        await h.DiscordAsync(1);
        Assert.True(h.Runner.IsRunning);

        await h.DiscordAsync(0);
        await h.AdvanceAsync(TimeSpan.FromSeconds(5));
        Assert.True(h.Runner.IsRunning);   // grace

        await h.AdvanceAsync(TimeSpan.FromSeconds(6));
        Assert.False(h.Runner.IsRunning);
        Assert.Contains("WinDivert", h.Services.Stops);
        Assert.Equal((BypassState.Off, StatusReason.DiscordNotRunning), (h.C.Status.State, h.C.Status.Reason));
    }

    [Fact]
    public async Task DiscordRestartWithinGrace_DoesNotRestartWinws()
    {
        Selected("s1");
        await h.StartAsync();
        await h.DiscordAsync(1);
        await h.DiscordAsync(0);
        await h.AdvanceAsync(TimeSpan.FromSeconds(4));
        await h.DiscordAsync(2);
        await h.AdvanceAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(1, h.Runner.Starts);
        Assert.True(h.Runner.IsRunning);
    }

    [Fact]
    public async Task Conflict_BlocksStart_ThenStopConflictStarts()
    {
        Selected("s1");
        h.Scanner.Current.Add(Gdpi);
        await h.StartAsync();
        await h.DiscordAsync(1);

        Assert.Equal(0, h.Runner.Starts);
        Assert.Equal((BypassState.Error, StatusReason.Conflict), (h.C.Status.State, h.C.Status.Reason));

        var s = await h.C.StopConflictAsync(Gdpi.Id);
        Assert.Equal([Gdpi.Id], h.Scanner.Stopped);
        Assert.Empty(s.Conflicts);
        Assert.Equal("s1", h.Runner.Running);
        Assert.Equal(StatusReason.Ok, s.Reason);
    }

    [Fact]
    public async Task Conflict_GoneByItself_StartsWithoutACommand()
    {
        Selected("s1");
        h.Scanner.Current.Add(Gdpi);
        await h.StartAsync();
        await h.DiscordAsync(1);
        Assert.Equal(StatusReason.Conflict, h.C.Status.Reason);

        await h.AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, h.Runner.Starts);   // still there: only rescans

        lock (h.Scanner.Current)
            h.Scanner.Current.Clear();      // the user closed the other program by hand
        await h.AdvanceAsync(TimeSpan.FromSeconds(11));
        Assert.Equal("s1", h.Runner.Running);
        Assert.Equal((BypassState.On, StatusReason.Ok), (h.C.Status.State, h.C.Status.Reason));
        Assert.Empty(h.C.Status.Conflicts);
    }

    [Fact]
    public async Task Conflict_SetEnabledTrue_ReportsConflict_AndStartsOnceItIsStopped()
    {
        // Spec 7.1: "don't start, report the conflict to the panel with a Stop-it action". The switch stays wanted, so
        // stopping the conflict is all the user has to do.
        Selected("s1");
        await h.StartAsync();
        await h.DiscordAsync(1);
        await h.C.SetEnabledAsync(false);
        h.Scanner.Current.Add(Gdpi);

        var e = await Assert.ThrowsAsync<CommandException>(() => h.C.SetEnabledAsync(true));
        Assert.Equal(ErrorCodes.Conflict, e.Code);
        Assert.False(h.Runner.IsRunning);
        Assert.True(h.C.Status.Enabled);
        Assert.Equal((BypassState.Error, StatusReason.Conflict), (h.C.Status.State, h.C.Status.Reason));

        await h.C.StopConflictAsync(Gdpi.Id);
        Assert.Equal("s1", h.Runner.Running);
    }

    [Fact]
    public async Task FilesMissing_NoRetryLoop()
    {
        Selected("s1");
        h.Runner.Script["s1"] = StartFailure.FilesMissing;
        await h.StartAsync();
        await h.DiscordAsync(1);
        await h.AdvanceAsync(TimeSpan.FromMinutes(10));

        Assert.Equal(1, h.Runner.Starts);
        Assert.Equal((BypassState.Error, Health.Red, StatusReason.FilesMissing), (h.C.Status.State, h.C.Status.Health, h.C.Status.Reason));
    }

    [Fact]
    public async Task QuarantinedList_IsFilesMissing_NotACrash()
    {
        Selected("s1");
        File.Delete(Path.Combine(h.Root, "zapret", Harness.Version, "lists", "list-general.txt"));
        await h.StartAsync();
        await h.DiscordAsync(1);

        Assert.Equal(0, h.Runner.Starts);
        Assert.Equal(StatusReason.FilesMissing, h.C.Status.Reason);
    }

    [Fact]
    public async Task WinwsCrash_RestartsOnce_ThenError()
    {
        Selected("s1");
        await h.StartAsync();
        await h.DiscordAsync(1);

        h.Runner.Crash();
        await h.C.SettleAsync();
        await h.AdvanceAsync(TimeSpan.FromSeconds(6));
        Assert.Equal(2, h.Runner.Starts);
        Assert.True(h.Runner.IsRunning);

        await h.AdvanceAsync(TimeSpan.FromSeconds(20));
        h.Runner.Crash();
        await h.C.SettleAsync();
        await h.AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(2, h.Runner.Starts);
        Assert.Equal((BypassState.Error, StatusReason.WinwsExited), (h.C.Status.State, h.C.Status.Reason));
    }

    [Fact]
    public async Task ServiceStart_KillsLeftovers()
    {
        await h.StartAsync();
        Assert.Equal(1, h.Kills);
        Assert.Equal(1, h.WatchdogStarts);
    }

    [Fact]
    public async Task DiscordProcessStart_TriggersWatchdogCheck()
    {
        await h.StartAsync();
        Assert.Equal(0, h.WatchdogChecks);
        await h.DiscordAsync(1);
        await h.WatchdogChecked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(h.WatchdogChecks >= 1);
    }

    [Fact]
    public async Task ModHelloAfterServiceProbe_RechecksViaMod_WithoutRestart_AndOnlyOnce()
    {
        Selected("s1", client: "service");
        h.Net.Working.Add("s1");
        await h.StartAsync();
        await h.DiscordAsync(1);
        Assert.Equal(1, h.Runner.Starts);

        h.C.OnModConnected("c1", Hello());
        await h.C.SettleAsync();
        Assert.Equal(1, h.Mod.StrategyChecks);
        Assert.Equal(1, h.Runner.Starts);
        Assert.Equal("mod", h.SavedState.LastProbe!.Client);

        h.C.OnModConnected("c1", Hello());
        await h.C.SettleAsync();
        Assert.Equal(1, h.Mod.StrategyChecks);
        Assert.Equal(1, h.Runner.Starts);
    }

    [Fact]
    public async Task ModHello_RecheckFails_RunsFullProbeViaMod()
    {
        Selected("s1", client: "service");
        h.Net.Working.Add("s2");
        await h.StartAsync();
        await h.DiscordAsync(1);

        h.C.OnModConnected("c1", Hello());
        await h.C.SettleAsync();

        Assert.Equal("s2", h.Runner.Running);
        Assert.Equal("mod", h.SavedState.LastProbe!.Client);
        Assert.Equal("s2", h.SavedConfig.SelectedStrategy);
    }

    [Fact]
    public async Task TcpTimestampsEnsuredBeforeStart()
    {
        Selected("s1");
        await h.StartAsync();
        Assert.Empty(h.Tcp.Sets);
        await h.DiscordAsync(1);

        Assert.Equal([TcpTimestampsMode.Enabled], h.Tcp.Sets);
        Assert.Equal(TcpTimestampsMode.Allowed, h.SavedState.TcpTimestampsPrevious);
        Assert.True(h.Runner.IsRunning);
    }

    [Fact]
    public async Task TcpTimestampsFailure_StillStarts()
    {
        Selected("s1");
        h.Tcp.Throw = true;
        await h.StartAsync();
        await h.DiscordAsync(1);
        Assert.True(h.Runner.IsRunning);
    }

    [Fact]
    public async Task TcpTimestampsFailure_NotRetriedOnEveryStart()
    {
        Selected("s1");
        h.Tcp.Throw = true;
        await h.StartAsync();
        await h.DiscordAsync(1);
        Assert.Equal(1, h.Tcp.SetCalls);
        // The value to put back at uninstall is on disk although the change itself reported a failure (it may have applied).
        Assert.Equal(TcpTimestampsMode.Allowed, h.SavedState.TcpTimestampsPrevious);

        await h.C.SetEnabledAsync(false);
        await h.C.SetEnabledAsync(true);
        await h.C.SelectStrategyAsync("s2");
        Assert.Equal("s2", h.Runner.Running);
        Assert.Equal(1, h.Tcp.SetCalls);   // netsh (up to 10 s on the loop) is not hammered

        await h.AdvanceAsync(TunnelController.TcpRetryInterval);
        await h.C.SelectStrategyAsync("s1");
        Assert.Equal(2, h.Tcp.SetCalls);
    }

    [Fact]
    public async Task GetStatus_WhileTheLoopIsBusy_AnswersWithTheLastStatus()
    {
        Selected("s1");
        await h.StartAsync();
        h.Runner.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Monitor.Set(1);   // the loop now waits inside the (slow) winws start

        var pending = h.C.GetStatusAsync();
        Assert.False(pending.IsCompleted);
        h.Time.Advance(TunnelController.StatusWait);
        var s = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(StatusDto.ZapretMode, s.Mode);
        Assert.NotEqual(BypassState.On, s.State);

        h.Runner.StartGate.SetResult();
        await h.C.SettleAsync();
        Assert.Equal(BypassState.On, (await h.C.GetStatusAsync()).State);
    }

    [Fact]
    public async Task SetEnabledTrue_NoDiscord_DiscordNotRunning_RunnerNeverStarted()
    {
        Selected("s1");
        await h.StartAsync();
        var e = await Assert.ThrowsAsync<CommandException>(() => h.C.SetEnabledAsync(true));
        Assert.Equal(ErrorCodes.DiscordNotRunning, e.Code);
        await h.AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, h.Runner.Starts);
    }

    [Fact]
    public async Task ManualOff_ThenOn_FollowsTheSwitch()
    {
        Selected("s1");
        await h.StartAsync();
        await h.DiscordAsync(1);

        var off = await h.C.SetEnabledAsync(false);
        Assert.False(h.Runner.IsRunning);
        Assert.Equal((BypassState.Off, StatusReason.ManualOff, false), (off.State, off.Reason, off.ManualOverride));

        var on = await h.C.SetEnabledAsync(true);
        Assert.Equal("s1", h.Runner.Running);
        Assert.Equal(BypassState.On, on.State);
    }

    [Fact]
    public async Task InstallerProbe_NoDiscord_PreparesListsAndEndsStopped()
    {
        h.Net.Working.Add("s2");
        await h.StartAsync();

        var s = await h.C.StartProbeAsync(false);
        Assert.Equal(BypassState.Probing, s.State);
        await h.C.SettleAsync();

        var lists = Path.Combine(h.Root, "zapret", Harness.Version, "lists");
        Assert.True(File.Exists(Path.Combine(lists, "tunnel-discord.txt")));
        Assert.True(File.Exists(Path.Combine(lists, "list-general-user.txt")));
        Assert.True(h.Runner.Starts >= 3);
        Assert.False(h.Runner.IsRunning);
        Assert.False(h.C.Status.Enabled);
        Assert.Equal("s2", h.SavedConfig.SelectedStrategy);
        Assert.Equal("service", h.SavedState.LastProbe!.Client);
        Assert.Equal(BypassState.Off, h.C.Status.State);
    }

    [Fact]
    public async Task ConflictAtServiceStart_VisibleInStatus_ProbeRefused()
    {
        h.Scanner.Current.Add(Gdpi);
        await h.StartAsync();

        var s = await h.C.GetStatusAsync();
        Assert.Equal([Gdpi], s.Conflicts);
        var e = await Assert.ThrowsAsync<CommandException>(() => h.C.StartProbeAsync(false));
        Assert.Equal(ErrorCodes.Conflict, e.Code);
        Assert.Equal(0, h.Runner.Starts);
    }

    [Fact]
    public async Task AutoProbe_NoBest_NotRepeatedInSameSession()
    {
        await h.StartAsync();
        await h.DiscordAsync(1);
        await h.AdvanceAsync(TimeSpan.FromMinutes(30));

        Assert.Equal(3, h.Runner.Starts);   // one probe: s1, s2, s3
        Assert.False(h.Runner.IsRunning);
        Assert.Equal((Health.Red, StatusReason.NoWorkingStrategy), (h.C.Status.Health, h.C.Status.Reason));
    }

    [Fact]
    public async Task AutoProbe_NoInternet_WithSelected_StartsSelected()
    {
        // Selected strategy known, but the last probe was of an older version → auto probe; the network is down.
        h.Config = h.Config with { SelectedStrategy = "s2" };
        h.State = h.State with { LastProbe = Harness.Probe("s2", version: "1.9.0") };
        h.Net.Internet = false;
        await h.StartAsync();
        await h.DiscordAsync(1);

        Assert.Equal("s2", h.Runner.Running);
        Assert.Equal(1, h.Runner.Starts);   // baseline failed: no strategy was probed
    }

    [Fact]
    public async Task AbortedProbe_KeepsTheLastCompleteReport()
    {
        // Discord autostarts before the network is up: the mod's re-check fails, the full probe aborts on the baseline.
        // The report of the earlier, complete probe must survive (failover ranking, panel list, pending mod re-check).
        Selected("s1", client: "service");
        h.Net.Internet = false;
        await h.StartAsync();
        await h.DiscordAsync(1);
        h.C.OnModConnected("c1", Hello());
        await h.C.SettleAsync();

        var saved = h.SavedState.LastProbe!;
        Assert.Equal("service", saved.Client);
        Assert.Equal(["s1"], saved.Results.Select(r => r.StrategyId));
        Assert.Equal("s1", h.Runner.Running);   // the known strategy runs anyway
        Assert.Equal(ProbeOutcome.Ok, h.C.Status.Strategies.Single(x => x.Id == "s1").LastResult!.Outcome);
    }

    [Fact]
    public async Task AutoProbe_NoInternet_NoSelected_RetriesBaseline_ThenProbes()
    {
        h.Net.Internet = false;
        await h.StartAsync();
        await h.DiscordAsync(1);
        Assert.Equal(0, h.Runner.Starts);
        Assert.Equal((BypassState.Error, StatusReason.NoInternet), (h.C.Status.State, h.C.Status.Reason));

        await h.AdvanceAsync(TimeSpan.FromSeconds(61));
        Assert.Equal(0, h.Runner.Starts);   // still offline

        h.Net.Internet = true;
        h.Net.Working.Add("s1");
        await h.AdvanceAsync(TimeSpan.FromSeconds(61));
        Assert.Equal("s1", h.Runner.Running);
        Assert.Equal(StatusReason.Ok, h.C.Status.Reason);
    }

    [Fact]
    public async Task SelectStrategy_SavesAndRestarts()
    {
        Selected("s1");
        await h.StartAsync();
        await h.DiscordAsync(1);

        var s = await h.C.SelectStrategyAsync("s3");
        Assert.Equal("s3", h.Runner.Running);
        Assert.Equal("s3", s.Strategy);
        Assert.Equal("s3", h.SavedConfig.SelectedStrategy);

        var e = await Assert.ThrowsAsync<CommandException>(() => h.C.SelectStrategyAsync("bad"));
        Assert.Equal(ErrorCodes.UnknownStrategy, e.Code);
    }

    [Fact]
    public async Task StatusChanged_IsDebounced()
    {
        Selected("s1");
        await h.StartAsync();
        var seen = new List<StatusDto>();
        h.C.StatusChanged += seen.Add;
        await h.DiscordAsync(1);
        Assert.Empty(seen);
        await h.AdvanceAsync(TimeSpan.FromMilliseconds(150));
        Assert.Single(seen);
        Assert.Equal(BypassState.On, seen[0].State);
    }

    internal static HelloArgs Hello() => new(DiscordVariant.Stable, "1.0.9270", "en-US", "1.0.0");
}
