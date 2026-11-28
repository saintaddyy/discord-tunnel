using Microsoft.Extensions.Time.Testing;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Probing;

namespace Tunnel.Core.Tests.Probing;

public class ProbePolicyTests
{
    private readonly FakeTimeProvider time = new();

    private static readonly TunnelConfig Cfg = TunnelConfig.Default with { ActiveVersion = "1.9.0", SelectedStrategy = "general" };

    private static TunnelState State(string? version = "1.9.0", string client = "mod") =>
        TunnelState.Default with
        {
            LastProbe = version is null ? null
                : new ProbeReport(DateTimeOffset.UnixEpoch, version, client, new BaselineResult(true, true, false), []),
        };

    // CallTracker

    [Fact]
    public void CallActive_FreshInCallReport_True()
    {
        var t = new CallTracker(time, TimeSpan.FromSeconds(30));
        t.Report(new VoiceReportArgs(VoiceState.Connected, true, 42, "store"));
        time.Advance(TimeSpan.FromSeconds(29));
        Assert.True(t.CallActive);
        Assert.Equal(42, t.PingMs);
        Assert.Equal(VoiceState.Connected, t.Last!.State);
    }

    [Fact]
    public void CallActive_StaleReport_False()
    {
        var t = new CallTracker(time, TimeSpan.FromSeconds(30));
        t.Report(new VoiceReportArgs(VoiceState.Connected, true, 42, "store"));
        time.Advance(TimeSpan.FromSeconds(31));
        Assert.False(t.CallActive);
    }

    [Fact]
    public void CallActive_NotInCall_False()
    {
        var t = new CallTracker(time, TimeSpan.FromSeconds(30));
        t.Report(new VoiceReportArgs(VoiceState.None, false, null, "store"));
        Assert.False(t.CallActive);
        Assert.Null(t.PingMs);
    }

    [Fact]
    public void CallActive_NoReport_False()
    {
        var t = new CallTracker(time, TimeSpan.FromSeconds(30));
        Assert.False(t.CallActive);
        Assert.Null(t.Last);
        Assert.Null(t.PingMs);
    }

    [Fact]
    public void CallActive_NewReport_Refreshes()
    {
        var t = new CallTracker(time, TimeSpan.FromSeconds(30));
        t.Report(new VoiceReportArgs(VoiceState.Connected, true, 42, "store"));
        time.Advance(TimeSpan.FromSeconds(25));
        t.Report(new VoiceReportArgs(VoiceState.Connected, true, 50, "store"));
        time.Advance(TimeSpan.FromSeconds(25));
        Assert.True(t.CallActive);
        Assert.Equal(50, t.PingMs);
    }

    [Fact]
    public void CallActive_UnknownButInCall_True()
    {
        var t = new CallTracker(time, TimeSpan.FromSeconds(30));
        t.Report(new VoiceReportArgs(VoiceState.Unknown, true, null, "dom"));
        Assert.True(t.CallActive);
    }

    // ShouldAutoProbe

    [Fact] public void AutoProbe_NoLastProbe_True() => Assert.True(ProbePolicy.ShouldAutoProbe(Cfg, State(version: null), false));

    [Fact] public void AutoProbe_VersionChanged_True() => Assert.True(ProbePolicy.ShouldAutoProbe(Cfg, State("1.8.0"), false));

    [Fact] public void AutoProbe_NoSelectedStrategy_True() => Assert.True(ProbePolicy.ShouldAutoProbe(Cfg with { SelectedStrategy = null }, State(), false));

    [Fact] public void AutoProbe_UpToDate_False() => Assert.False(ProbePolicy.ShouldAutoProbe(Cfg, State(), false));

    [Fact] public void AutoProbe_DuringCall_False() => Assert.False(ProbePolicy.ShouldAutoProbe(Cfg, State(version: null), true));

    // NeedsModRecheck

    [Fact] public void ModRecheck_ServiceProbe_ModConnected_True() => Assert.True(ProbePolicy.NeedsModRecheck(State(client: "service"), true, false));

    [Fact] public void ModRecheck_ModProbe_False() => Assert.False(ProbePolicy.NeedsModRecheck(State(client: "mod"), true, false));

    [Fact] public void ModRecheck_ModNotConnected_False() => Assert.False(ProbePolicy.NeedsModRecheck(State(client: "service"), false, false));

    [Fact] public void ModRecheck_DuringCall_False() => Assert.False(ProbePolicy.NeedsModRecheck(State(client: "service"), true, true));

    [Fact] public void ModRecheck_NoProbe_False() => Assert.False(ProbePolicy.NeedsModRecheck(State(version: null), true, false));

    // ManualProbeError

    [Fact] public void ManualProbeDuringCall_NeedsConfirm() => Assert.Equal(ErrorCodes.CallActive, ProbePolicy.ManualProbeError(true, false));

    [Fact] public void ManualProbeDuringCall_Confirmed_Ok() => Assert.Null(ProbePolicy.ManualProbeError(true, true));

    [Fact] public void ManualProbe_NoCall_Ok() => Assert.Null(ProbePolicy.ManualProbeError(false, false));
}
