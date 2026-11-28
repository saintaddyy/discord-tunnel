using Microsoft.Extensions.Time.Testing;
using Tunnel.Core.Lifecycle;

namespace Tunnel.Core.Tests.Lifecycle;

public class BypassLifecycleTests
{
    private readonly FakeTimeProvider time = new();
    private BypassLifecycle l;
    private int changes;
    private readonly List<bool> fired = [];

    public BypassLifecycleTests() => l = Make(true);

    private BypassLifecycle Make(bool autoOn)
    {
        var x = new BypassLifecycle(time, new LifecycleOptions(), autoOn);
        x.ShouldRunChanged += v => { changes++; fired.Add(v); };
        return x;
    }

    [Fact]
    public void Initially_Idle()
    {
        Assert.False(l.ShouldRun);
        Assert.False(l.DiscordPresent);
        Assert.Null(l.ManualOverride);
    }

    [Fact] public void DiscordStarts_AutoOn_Runs() { l.OnDiscordCount(1); Assert.True(l.ShouldRun); Assert.True(l.DiscordPresent); Assert.Equal([true], fired); }

    [Fact]
    public void DiscordStarts_AutoOff_DoesNotRun()
    {
        l = Make(false);
        l.OnDiscordCount(1);
        Assert.False(l.ShouldRun);
        Assert.True(l.DiscordPresent);
        Assert.Empty(fired);
    }

    [Fact]
    public void LastExit_StopsAfterGrace()
    {
        l.OnDiscordCount(1); l.OnDiscordCount(0);
        Assert.True(l.DiscordPresent);
        time.Advance(TimeSpan.FromSeconds(9)); Assert.True(l.ShouldRun);
        time.Advance(TimeSpan.FromSeconds(2)); Assert.False(l.ShouldRun);
        Assert.False(l.DiscordPresent);
        Assert.Equal([true, false], fired);
    }

    [Fact]
    public void DiscordRestartWithinGrace_DoesNotStop()
    {
        l.OnDiscordCount(1); l.OnDiscordCount(0);
        time.Advance(TimeSpan.FromSeconds(5));
        l.OnDiscordCount(2);
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(l.ShouldRun); Assert.Equal(1, changes);
    }

    [Fact]
    public void SecondExit_RestartsGraceFromZero()
    {
        l.OnDiscordCount(1); l.OnDiscordCount(0);
        time.Advance(TimeSpan.FromSeconds(8));
        l.OnDiscordCount(1); l.OnDiscordCount(0);
        time.Advance(TimeSpan.FromSeconds(8));
        Assert.True(l.ShouldRun);
        time.Advance(TimeSpan.FromSeconds(3));
        Assert.False(l.ShouldRun);
    }

    [Fact]
    public void ManualOff_LastsUntilDiscordExits()
    {
        l.OnDiscordCount(1);
        Assert.True(l.OnManual(false));
        Assert.False(l.ShouldRun);
        Assert.Equal(false, l.ManualOverride);
        l.OnDiscordCount(2); l.OnDiscordCount(1);
        Assert.False(l.ShouldRun);
        l.OnDiscordCount(0); time.Advance(TimeSpan.FromSeconds(11));
        Assert.Null(l.ManualOverride);
        l.OnDiscordCount(1);
        Assert.True(l.ShouldRun);
    }

    [Fact]
    public void ManualOff_SurvivesRestartWithinGrace()
    {
        l.OnDiscordCount(1); l.OnManual(false);
        l.OnDiscordCount(0); time.Advance(TimeSpan.FromSeconds(3)); l.OnDiscordCount(1);
        Assert.False(l.ShouldRun);
        Assert.Equal(false, l.ManualOverride);
    }

    [Fact]
    public void ManualOn_WithoutDiscord_Refused()
    {
        Assert.False(l.OnManual(true)); Assert.False(l.ShouldRun); Assert.Null(l.ManualOverride);
        l.OnDiscordCount(1); Assert.True(l.ShouldRun); /* follows autoOn, no stale override */
        Assert.Null(l.ManualOverride);
    }

    [Fact]
    public void ManualOff_WithoutDiscord_Refused()
    {
        Assert.False(l.OnManual(false));
        l.OnDiscordCount(1);
        Assert.True(l.ShouldRun);
    }

    [Fact]
    public void ManualOn_DuringGrace_AcceptedButEndsWithGrace()
    {
        l = Make(false);
        l.OnDiscordCount(1); l.OnDiscordCount(0);
        Assert.True(l.OnManual(true));
        Assert.True(l.ShouldRun);
        time.Advance(TimeSpan.FromSeconds(11));
        Assert.False(l.ShouldRun); Assert.Null(l.ManualOverride);
    }

    [Fact]
    public void ManualOn_AutoOff_RunsUntilDiscordExits()
    {
        l = Make(false);
        l.OnDiscordCount(1); Assert.False(l.ShouldRun);
        Assert.True(l.OnManual(true)); Assert.True(l.ShouldRun);
        l.OnDiscordCount(0); time.Advance(TimeSpan.FromSeconds(11)); Assert.False(l.ShouldRun);
        l.OnDiscordCount(1); Assert.False(l.ShouldRun);
    }

    [Fact]
    public void AutoOnChanged_AffectsNextStartOnly()
    {
        l.OnDiscordCount(1);
        l.OnAutoOnChanged(false);
        Assert.True(l.ShouldRun);
        l.OnDiscordCount(0); time.Advance(TimeSpan.FromSeconds(11));
        l.OnDiscordCount(1);
        Assert.False(l.ShouldRun);
    }

    [Fact]
    public void Changed_FiresOnlyOnActualChange()
    {
        l.OnDiscordCount(1); l.OnDiscordCount(3);
        l.OnManual(true);
        Assert.Equal([true], fired);
        l.OnManual(false); l.OnManual(false);
        Assert.Equal([true, false], fired);
    }
}
