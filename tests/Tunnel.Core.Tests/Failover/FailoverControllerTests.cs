using Microsoft.Extensions.Time.Testing;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Failover;

namespace Tunnel.Core.Tests.Failover;

public class FailoverControllerTests
{
    private readonly FakeTimeProvider time = new();
    private readonly FailoverController f;

    private static readonly FailoverDecision None = new FailoverDecision.None();

    public FailoverControllerTests()
    {
        f = new FailoverController(time, new FailoverOptions());
        f.Reset(Ranking("A", "B", "C"), "A", "A");
    }

    private static List<StrategyProbeResult> Ranking(params string[] ids) =>
        [.. ids.Select((id, i) => new StrategyProbeResult(id, ProbeOutcome.Ok, 5, 5, 100 + i))];

    private static VoiceReportArgs V(VoiceState s, bool inCall = true) => new(s, inCall, s == VoiceState.Connected ? 40 : null, "store");

    private FailoverDecision Fail() => f.OnHealthCheck(false, true);

    private FailoverDecision ThreeFailures()
    {
        Fail(); Fail();
        return Fail();
    }

    [Fact]
    public void ThreeHealthFailures_Switch()
    {
        Assert.Equal(None, Fail());
        Assert.Equal(None, Fail());
        Assert.Equal(new FailoverDecision.SwitchTo("B"), Fail());
        Assert.Equal("B", f.Current);
        Assert.Equal("A", f.LastWorking);
    }

    [Fact]
    public void PassingCheck_ResetsCounter()
    {
        Fail(); Fail();
        f.OnHealthCheck(true, true);
        Assert.Equal(None, Fail());
        Assert.Equal(None, Fail());
    }

    [Fact]
    public void ControlDown_NotCounted()
    {
        Assert.Equal(None, Fail());
        Assert.Equal(None, f.OnHealthCheck(false, false));
        Assert.Equal(None, f.OnHealthCheck(false, false));
        Assert.Equal(None, Fail());
        Assert.Equal(new FailoverDecision.SwitchTo("B"), Fail());
    }

    [Fact]
    public void ControlDown_NeitherCountsNorResets()
    {
        Fail(); Fail();
        Assert.Equal(None, f.OnHealthCheck(false, false));
        Assert.Equal(new FailoverDecision.SwitchTo("B"), Fail());
    }

    [Fact]
    public void HealthyCall_DefersHealthTrigger()
    {
        f.OnVoice(V(VoiceState.Connected));
        for (var i = 0; i < 5; i++)
        {
            time.Advance(TimeSpan.FromSeconds(5));
            f.OnVoice(V(VoiceState.Connected));
            Assert.Equal(None, Fail());
        }
        Assert.Equal("A", f.Current);
    }

    [Fact]
    public void HealthyCall_CounterFrozen_ResumesAfterCall()
    {
        Fail(); Fail();
        f.OnVoice(V(VoiceState.Connected));
        Assert.Equal(None, Fail());
        f.OnVoice(V(VoiceState.None, inCall: false));
        Assert.Equal(new FailoverDecision.SwitchTo("B"), Fail());
    }

    [Fact]
    public void StaleHealthyCallReport_DoesNotDefer()
    {
        f.OnVoice(V(VoiceState.Connected));
        time.Advance(TimeSpan.FromSeconds(31)); // mod stopped reporting
        Assert.Equal(new FailoverDecision.SwitchTo("B"), ThreeFailures());
    }

    [Fact]
    public void UnknownVoice_NeverTriggers()
    {
        for (var i = 0; i < 300; i++)
        {
            if (i % 5 == 0) f.OnVoice(V(VoiceState.Unknown));
            time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(None, f.Tick());
        }
        Assert.Equal("A", f.Current);
    }

    [Fact]
    public void ConnectingOver10s_Triggers()
    {
        Assert.Equal(None, f.OnVoice(V(VoiceState.Connecting)));
        time.Advance(TimeSpan.FromSeconds(5));
        f.OnVoice(V(VoiceState.Connecting)); // periodic reports do not restart the timer
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(None, f.Tick());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(new FailoverDecision.SwitchTo("B"), f.Tick());
    }

    [Theory, InlineData(VoiceState.Disconnected), InlineData(VoiceState.NoRoute)]
    public void LostStates_Trigger(VoiceState s)
    {
        f.OnVoice(V(s));
        time.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(new FailoverDecision.SwitchTo("B"), f.Tick());
    }

    [Fact]
    public void BadStatesMix_KeepTimer()
    {
        f.OnVoice(V(VoiceState.Connecting));
        time.Advance(TimeSpan.FromSeconds(6));
        f.OnVoice(V(VoiceState.NoRoute));
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(new FailoverDecision.SwitchTo("B"), f.Tick());
    }

    [Fact]
    public void VoiceRecovers_Before10s_NoSwitch()
    {
        f.OnVoice(V(VoiceState.Connecting));
        time.Advance(TimeSpan.FromSeconds(8));
        f.OnVoice(V(VoiceState.Connected));
        time.Advance(TimeSpan.FromSeconds(8));
        Assert.Equal(None, f.Tick());
        f.OnVoice(V(VoiceState.Connecting)); // timer starts afresh
        time.Advance(TimeSpan.FromSeconds(8));
        Assert.Equal(None, f.Tick());
    }

    [Theory, InlineData(VoiceState.Unknown, true), InlineData(VoiceState.None, true), InlineData(VoiceState.Connecting, false)]
    public void ResettingReports_StopTimer(VoiceState s, bool inCall)
    {
        f.OnVoice(V(VoiceState.Connecting));
        time.Advance(TimeSpan.FromSeconds(8));
        f.OnVoice(V(s, inCall));
        time.Advance(TimeSpan.FromSeconds(8));
        Assert.Equal(None, f.Tick());
    }

    [Fact]
    public void Connecting_NotInCall_NeverTriggers()
    {
        f.OnVoice(V(VoiceState.Connecting, inCall: false));
        time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(None, f.Tick());
    }

    [Fact]
    public void Cooldown_And_MaxThreePer10Min()
    {
        f.Reset(Ranking("A", "B", "C", "D", "E", "F"), "A", "A");
        var switches = new List<(double At, string To)>();
        for (var t = 0; t < 660; t++)
        {
            // keep the trigger pending all the time
            var d = f.OnHealthCheck(false, true);
            if (d is FailoverDecision.SwitchTo s1) switches.Add((t, s1.StrategyId));
            var d2 = f.Tick();
            if (d2 is FailoverDecision.SwitchTo s2) switches.Add((t, s2.StrategyId));
            time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal([(2d, "B"), (62d, "C"), (122d, "D"), (602d, "E")], switches);
    }

    [Fact]
    public void Cooldown_TriggerStaysPending_FiresOnTick()
    {
        Assert.Equal(new FailoverDecision.SwitchTo("B"), ThreeFailures());
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(None, ThreeFailures()); // blocked by the cooldown, kept pending
        time.Advance(TimeSpan.FromSeconds(49));
        Assert.Equal(None, f.Tick());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(new FailoverDecision.SwitchTo("C"), f.Tick());
    }

    [Fact]
    public void Exhausted_GiveUpToLastWorking()
    {
        f.Reset(Ranking("A", "B"), "A", "A");
        Assert.Equal(new FailoverDecision.SwitchTo("B"), ThreeFailures());
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(new FailoverDecision.GiveUp("A"), ThreeFailures());
        Assert.Equal("A", f.Current);
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(None, ThreeFailures()); // once per episode
        Assert.Equal(None, f.Tick());
    }

    [Fact]
    public void GiveUp_NoLastWorking_Null()
    {
        f.Reset(Ranking("A"), "A", null);
        Assert.Equal(new FailoverDecision.GiveUp(null), ThreeFailures());
        Assert.Equal("A", f.Current);
    }

    [Fact]
    public void FailAndUnsupported_NeverCandidates_PartialAfterOk()
    {
        f.Reset([
            new StrategyProbeResult("A", ProbeOutcome.Ok, 5, 5, 10),
            new("P", ProbeOutcome.Partial, 4, 5, 10),
            new("F", ProbeOutcome.Fail, 0, 5, null),
            new("U", ProbeOutcome.Unsupported, 0, 0, null)], "A", "A");
        Assert.Equal(new FailoverDecision.SwitchTo("P"), ThreeFailures());
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(new FailoverDecision.GiveUp("A"), ThreeFailures());
    }

    [Fact]
    public void Recovery_EndsEpisode_TriedCleared()
    {
        f.Reset(Ranking("A", "B"), "A", "A");
        Assert.Equal(new FailoverDecision.SwitchTo("B"), ThreeFailures());
        f.OnHealthCheck(true, true); // B works → LastWorking B, episode over
        Assert.Equal("B", f.LastWorking);
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(new FailoverDecision.SwitchTo("A"), ThreeFailures()); // A is a candidate again
    }

    [Fact]
    public void ConnectedVoice_MarksLastWorking()
    {
        Assert.Equal(new FailoverDecision.SwitchTo("B"), ThreeFailures());
        f.OnVoice(V(VoiceState.Connected));
        Assert.Equal("B", f.LastWorking);
    }

    [Fact]
    public void AfterSwitch_VoiceTimerRestarts()
    {
        f.OnVoice(V(VoiceState.Connecting));
        time.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(new FailoverDecision.SwitchTo("B"), f.Tick());
        time.Advance(TimeSpan.FromSeconds(5));
        f.OnVoice(V(VoiceState.Connecting));
        Assert.Equal(None, f.Tick()); // B gets its own 10 s
    }

    [Fact]
    public void VoiceOnlyBlock_HealthPassDoesNotEndEpisode_GivesUp()
    {
        f.Reset(Ranking("A", "B"), "A", "A");
        var decisions = new List<FailoverDecision>();
        for (var t = 0; t < 120; t++)
        {
            if (t % 5 == 0) decisions.Add(f.OnVoice(V(VoiceState.NoRoute)));
            if (t % 60 == 30) decisions.Add(f.OnHealthCheck(true, true)); // HTTPS fine, voice blocked
            decisions.Add(f.Tick());
            time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal([new FailoverDecision.SwitchTo("B"), new FailoverDecision.GiveUp("A")], decisions.Where(d => d is not FailoverDecision.None));
        Assert.Equal("A", f.LastWorking);
    }

    [Fact]
    public void Disabled_NeverSwitches()
    {
        f.Enabled = false;
        Assert.Equal(None, ThreeFailures());
        Assert.Equal(None, ThreeFailures());
        f.OnVoice(V(VoiceState.NoRoute));
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(None, f.Tick());
        Assert.Equal("A", f.Current);
    }

    [Fact]
    public void Reset_ClearsState()
    {
        Fail(); Fail();
        f.Reset(Ranking("A", "B", "C"), "C", "C");
        Assert.Equal(None, Fail());
        Assert.Equal("C", f.Current);
        Assert.Equal("C", f.LastWorking);
    }
}
