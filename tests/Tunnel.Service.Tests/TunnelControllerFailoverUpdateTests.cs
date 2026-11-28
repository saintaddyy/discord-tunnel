using System.Diagnostics;
using System.Runtime.CompilerServices;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;
using Tunnel.Core.Updates;
using Tunnel.Service.Tests.Fakes;

namespace Tunnel.Service.Tests;

public sealed class TunnelControllerFailoverUpdateTests : IAsyncLifetime
{
    private const string NewVersion = "1.11.0";

    private static readonly ReleaseInfo Release = new(NewVersion, "zapret-discord-youtube-1.11.0.zip",
        new Uri("https://github.com/Flowseal/zapret-discord-youtube/releases/download/1.11.0/zapret-discord-youtube-1.11.0.zip"));

    private readonly Harness h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await h.DisposeAsync();

    /// <summary>s1 selected and working; the last probe ranked s1, s2, s3 all Ok.</summary>
    private async Task RunningS1Async()
    {
        h.Config = h.Config with { SelectedStrategy = "s1" };
        h.State = h.State with
        {
            LastWorkingStrategy = "s1",
            LastProbe = new ProbeReport(DateTimeOffset.UnixEpoch, Harness.Version, "mod", new BaselineResult(true, true, false),
            [
                new StrategyProbeResult("s1", ProbeOutcome.Ok, 4, 4, 100),
                new StrategyProbeResult("s2", ProbeOutcome.Ok, 4, 4, 150),
                new StrategyProbeResult("s3", ProbeOutcome.Ok, 4, 4, 200),
            ]),
        };
        await h.StartAsync();
        await h.DiscordAsync(1);
        h.C.OnModConnected("c1", TunnelControllerLifecycleTests.Hello());
        await h.C.SettleAsync();
        Assert.Equal("s1", h.Runner.Running);
    }

    private static VoiceReportArgs Voice(VoiceState s, bool inCall = true) => new(s, inCall, s == VoiceState.Connected ? 40 : null, "store");

    /// <summary>Reports <paramref name="state"/> every 5 s for <paramref name="duration"/>.</summary>
    private async Task CallAsync(VoiceState state, TimeSpan duration)
    {
        for (var t = TimeSpan.Zero; t < duration; t += TimeSpan.FromSeconds(5))
        {
            h.C.OnVoice(Voice(state));
            await h.C.SettleAsync();
            await h.AdvanceAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task Failover_VoiceLostOver10s_Switches()
    {
        h.Net.Working.UnionWith(["s1", "s2"]);
        await RunningS1Async();
        await CallAsync(VoiceState.NoRoute, TimeSpan.FromSeconds(10));
        Assert.Equal("s1", h.Runner.Running);   // exactly 10 s: not yet

        await CallAsync(VoiceState.NoRoute, TimeSpan.FromSeconds(5));
        Assert.Equal("s2", h.Runner.Running);
        Assert.Equal("s1", h.SavedConfig.SelectedStrategy);   // not the user's choice until it proves working

        await CallAsync(VoiceState.Connected, TimeSpan.FromSeconds(5));
        Assert.Equal("s2", h.SavedConfig.SelectedStrategy);
    }

    [Fact]
    public async Task Failover_HealthyCall_NothingSwitchesFor30Min()
    {
        await RunningS1Async();   // HTTPS checks fail for every strategy (nothing in Working), control passes
        await CallAsync(VoiceState.Connected, TimeSpan.FromMinutes(30));
        Assert.Equal(1, h.Runner.Starts);
        Assert.Equal("s1", h.Runner.Running);
    }

    [Fact]
    public async Task Failover_HealthChecksFail_SwitchesAfterThree()
    {
        h.Net.Working.Add("s2");
        await RunningS1Async();
        await h.AdvanceAsync(TimeSpan.FromSeconds(181));
        Assert.Equal("s2", h.Runner.Running);
        Assert.Contains(h.Mod.Requests, r => r.Dto.ReuseSession);   // health checks go through the mod's long-lived session
    }

    [Fact]
    public async Task Failover_GiveUp_ReturnsToLastWorkingRed()
    {
        await RunningS1Async();
        await CallAsync(VoiceState.NoRoute, TimeSpan.FromMinutes(5));

        Assert.Equal(["start s1", "start s2", "start s3", "start s1"], h.Runner.Log.Where(l => l.StartsWith("start", StringComparison.Ordinal)));
        Assert.Equal("s1", h.Runner.Running);
        var s = h.C.Status;
        Assert.Equal((BypassState.On, Health.Red, StatusReason.NoWorkingStrategy), (s.State, s.Health, s.Reason));
    }

    [Fact]
    public async Task Failover_Disabled_NoSwitch()
    {
        h.Config = h.Config with { Failover = false };
        await RunningS1Async();
        await CallAsync(VoiceState.NoRoute, TimeSpan.FromMinutes(3));
        Assert.Equal(1, h.Runner.Starts);
    }

    [Fact]
    public async Task UpdateAuto_WaitsForCallToEnd()
    {
        h.Config = h.Config with { UpdateMode = UpdateMode.Auto };
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);
        h.Net.Working.Add("s1");
        await RunningS1Async();

        await CallAsync(VoiceState.Connected, TimeSpan.FromMinutes(3));   // the first check is due 2 min after start
        Assert.Equal(1, h.Updater.Checks);
        Assert.Empty(h.Updater.Installs);
        Assert.Equal(UpdateState.Available, h.C.Status.Update.State);

        h.C.OnVoice(Voice(VoiceState.None, inCall: false));
        await h.C.SettleAsync();

        Assert.Equal([NewVersion], h.Updater.Installs);
        var cfg = h.SavedConfig;
        Assert.Equal((NewVersion, Harness.Version), (cfg.ActiveVersion, cfg.PreviousVersion));
        Assert.Equal(NewVersion, h.SavedState.LastProbe!.Version);
        Assert.Equal("s1", h.Runner.Running);
        Assert.Contains(h.Updater.Prunes, p => p == (NewVersion, Harness.Version));
        Assert.Equal(UpdateState.Idle, h.C.Status.Update.State);
    }

    [Fact]
    public async Task UpdateOffer_OnlyStatus()
    {
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);
        await RunningS1Async();
        var s = await h.C.CheckUpdateAsync();
        await h.AdvanceAsync(TimeSpan.FromMinutes(5));

        Assert.Equal(new UpdateInfo(UpdateState.Available, NewVersion), s.Update);
        Assert.Empty(h.Updater.Installs);
        Assert.Equal(Harness.Version, h.SavedConfig.ActiveVersion);
    }

    [Fact]
    public async Task InstallDuringCall_CallActiveError()
    {
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);
        await RunningS1Async();
        await h.C.CheckUpdateAsync();
        h.C.OnVoice(Voice(VoiceState.Connected));
        await h.C.SettleAsync();

        var e = await Assert.ThrowsAsync<CommandException>(() => h.C.InstallUpdateAsync());
        Assert.Equal(ErrorCodes.CallActive, e.Code);
        Assert.Empty(h.Updater.Installs);
    }

    [Fact]
    public async Task InstallOffer_ReturnsAtOnce_ThenInstalls()
    {
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);
        h.Net.Working.Add("s1");
        await RunningS1Async();
        await h.C.CheckUpdateAsync();

        var s = await h.C.InstallUpdateAsync();
        Assert.Equal(UpdateState.Downloading, s.Update.State);
        await h.C.SettleAsync();
        Assert.Equal(NewVersion, h.SavedConfig.ActiveVersion);
        Assert.Equal(NewVersion, h.C.Status.ZapretVersion);
    }

    [Fact]
    public async Task Install_ShowsInstalling_OnceTheDownloadIsVerified()
    {
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);
        h.Net.Working.Add("s1");
        await RunningS1Async();
        await h.C.CheckUpdateAsync();
        h.Updater.UnpackGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.Equal(UpdateState.Downloading, (await h.C.InstallUpdateAsync()).Update.State);
        await UntilAsync(() => h.C.Status.Update.State == UpdateState.Installing);
        Assert.Equal(new UpdateInfo(UpdateState.Installing, NewVersion), h.C.Status.Update);

        h.Updater.UnpackGate.SetResult();
        await h.C.SettleAsync();
        Assert.Equal(UpdateState.Idle, h.C.Status.Update.State);
        Assert.Equal(NewVersion, h.SavedConfig.ActiveVersion);
    }

    [Fact]
    public async Task NewVersionFails_PreviousPasses_RollsBack()
    {
        h.Catalog.PerVersion[NewVersion] = ["n1", "n2"];
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);
        h.Net.Working.Add("s1");
        await RunningS1Async();
        await h.C.CheckUpdateAsync();
        await h.C.InstallUpdateAsync();
        await h.C.SettleAsync();

        var cfg = h.SavedConfig;
        Assert.Equal((Harness.Version, NewVersion), (cfg.ActiveVersion, cfg.PreviousVersion));
        Assert.Contains(NewVersion, h.SavedState.RejectedVersions);
        Assert.Equal(Harness.Version, h.SavedState.LastProbe!.Version);
        Assert.Equal("s1", h.Runner.Running);
        Assert.Equal((BypassState.On, StatusReason.Ok), (h.C.Status.State, h.C.Status.Reason));
    }

    [Fact]
    public async Task NewVersionFails_PreviousFails_KeepsNew()
    {
        h.Catalog.PerVersion[NewVersion] = ["n1", "n2"];
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);
        await RunningS1Async();   // nothing works (network outage)
        await h.C.CheckUpdateAsync();
        await h.C.InstallUpdateAsync();
        await h.C.SettleAsync();

        Assert.Equal(NewVersion, h.SavedConfig.ActiveVersion);
        Assert.Empty(h.SavedState.RejectedVersions);
    }

    [Fact]
    public async Task NotApproved_NeverDownloads()
    {
        h.Updater.Outcome = new CheckOutcome(UpdateState.NotApproved, Release);
        h.Config = h.Config with { UpdateMode = UpdateMode.Auto };
        await RunningS1Async();
        var s = await h.C.CheckUpdateAsync();
        Assert.Equal(UpdateState.NotApproved, s.Update.State);

        var e = await Assert.ThrowsAsync<CommandException>(() => h.C.InstallUpdateAsync());
        Assert.Equal(ErrorCodes.NotAvailable, e.Code);
        await h.AdvanceAsync(TimeSpan.FromMinutes(3));
        Assert.Empty(h.Updater.Installs);
    }

    /// <summary>A build without an approved-versions address: the status says so from the start and the updater is never asked.</summary>
    [Fact]
    public async Task NotConfigured_NeverChecks_StatusSaysSo()
    {
        h.Updater.Configured = false;
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);   // must never be read
        h.Config = h.Config with { UpdateMode = UpdateMode.Auto };
        h.Net.Working.Add("s1");
        await RunningS1Async();
        Assert.Equal(new UpdateInfo(UpdateState.NotConfigured, null), h.C.Status.Update);

        await h.AdvanceAsync(TimeSpan.FromHours(49));   // past the first check and two daily ones
        var s = await h.C.CheckUpdateAsync();           // the panel's "Check" button
        Assert.Equal(new UpdateInfo(UpdateState.NotConfigured, null), s.Update);
        Assert.Equal((BypassState.On, StatusReason.Ok), (s.State, s.Reason));

        var e = await Assert.ThrowsAsync<CommandException>(() => h.C.InstallUpdateAsync());
        Assert.Equal(ErrorCodes.NotAvailable, e.Code);
        Assert.Equal(0, h.Updater.Checks);
        Assert.Empty(h.Updater.Installs);
        Assert.Null(h.SavedState.LastUpdateCheck);
    }

    /// <summary>A check whose connection freezes is given up after <see cref="TunnelController.UpdateCheckLimit"/>; later checks run.</summary>
    [Fact]
    public async Task StalledUpdateCheck_IsGivenUp_NextCheckRuns()
    {
        h.Updater.Stall = true;
        h.Net.Working.Add("s1");
        await RunningS1Async();
        await h.AdvanceAsync(TimeSpan.FromSeconds(110));
        Assert.Equal(0, h.Updater.Checks);
        // From here the check hangs, so the harness cannot "settle" (that waits for background work): move the clock and poll.
        h.Time.Advance(TimeSpan.FromSeconds(15));          // the first check is due 2 min after start
        await UntilAsync(() => h.Updater.Checks == 1);
        Assert.Null(h.SavedState.LastUpdateCheck);

        h.Time.Advance(TunnelController.UpdateCheckLimit + TimeSpan.FromSeconds(1));
        await UntilAsync(() => h.SavedState.LastUpdateCheck is not null);
        await h.C.SettleAsync();
        Assert.Equal(UpdateState.Idle, h.C.Status.Update.State);

        h.Updater.Stall = false;
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);
        var s = await h.C.CheckUpdateAsync();
        Assert.Equal(2, h.Updater.Checks);
        Assert.Equal(UpdateState.Available, s.Update.State);
    }

    /// <summary>A download that freezes does not keep "an update is running" for good: it fails after the limit and stays offered.</summary>
    [Fact]
    public async Task StalledInstall_IsGivenUp_UpdateStaysOffered_ProbeNotBusy()
    {
        h.Updater.Outcome = new CheckOutcome(UpdateState.Available, Release);
        h.Net.Working.Add("s1");
        await RunningS1Async();
        await h.C.CheckUpdateAsync();
        h.Updater.Stall = true;
        Assert.Equal(UpdateState.Downloading, (await h.C.InstallUpdateAsync()).Update.State);
        var busy = await Assert.ThrowsAsync<CommandException>(() => h.C.InstallUpdateAsync());
        Assert.Equal(ErrorCodes.NotAvailable, busy.Code);

        await UntilAsync(() => h.Updater.Installs.Count == 1);
        h.Time.Advance(TunnelController.UpdateInstallLimit + TimeSpan.FromSeconds(1));
        await UntilAsync(() => h.C.Status.Update.State != UpdateState.Downloading);
        await h.C.SettleAsync();
        Assert.Equal(new UpdateInfo(UpdateState.Available, NewVersion), h.C.Status.Update);
        Assert.Equal(Harness.Version, h.SavedConfig.ActiveVersion);

        h.Updater.Stall = false;
        await h.C.InstallUpdateAsync();
        await h.C.SettleAsync();
        Assert.Equal(NewVersion, h.SavedConfig.ActiveVersion);
    }

    /// <summary>Real-time polling for the tests in which background work hangs on purpose (SettleAsync would wait for it).
    /// Bounded by a real-time deadline, not a number of tries: a busy CI runner may run the loop late. A failure names the
    /// condition that was waited for.</summary>
    private static async Task UntilAsync(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string what = "")
    {
        var deadline = Stopwatch.StartNew();
        while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(10);
        Assert.True(condition(), $"not reached within 10 s: {what}");
    }

    [Fact]
    public async Task UpdateCheckFailure_IsSilent()
    {
        await RunningS1Async();
        h.Updater.Outcome = null!;   // CheckAsync returns null → the controller treats it like a thrown failure
        var s = await h.C.CheckUpdateAsync();
        Assert.Equal(UpdateState.Idle, s.Update.State);
        Assert.Equal((BypassState.On, StatusReason.Ok), (s.State, s.Reason));
    }
}
