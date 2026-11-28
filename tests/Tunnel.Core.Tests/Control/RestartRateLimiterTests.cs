using Microsoft.Extensions.Time.Testing;
using Tunnel.Core.Control;

namespace Tunnel.Core.Tests.Control;

public class RestartRateLimiterTests
{
    private readonly FakeTimeProvider time = new(DateTimeOffset.Parse("2026-11-27T12:00:00Z"));
    private readonly RestartRateLimiter l;

    public RestartRateLimiterTests() => l = new RestartRateLimiter(time);

    [Fact]
    public void GetStatus_NeverLimited()
    {
        for (var i = 0; i < 100; i++)
            Assert.True(l.TryAcquire("getStatus"));
    }

    [Fact]
    public void Limited_IsTheFourRestartCommands() =>
        Assert.Equal(["installUpdate", "selectStrategy", "setEnabled", "startProbe"], RestartRateLimiter.Limited.Order(StringComparer.Ordinal));

    [Fact]
    public void SecondRestartWithin2s_Refused()
    {
        Assert.True(l.TryAcquire("setEnabled"));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(l.TryAcquire("selectStrategy"));
    }

    [Fact]
    public void RestartAfter2s_Accepted()
    {
        Assert.True(l.TryAcquire("setEnabled"));
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.True(l.TryAcquire("setEnabled"));
    }

    [Fact]
    public void RefusedCall_DoesNotExtendTheCooldown()
    {
        Assert.True(l.TryAcquire("setEnabled"));
        time.Advance(TimeSpan.FromSeconds(1.5));
        Assert.False(l.TryAcquire("setEnabled"));
        time.Advance(TimeSpan.FromSeconds(0.5));
        Assert.True(l.TryAcquire("setEnabled"));
    }

    [Fact]
    public void ElevenInAMinute_Refused()
    {
        for (var i = 0; i < 10; i++)
        {
            Assert.True(l.TryAcquire("setEnabled"), $"call {i}");
            time.Advance(TimeSpan.FromSeconds(2));
        }
        // now t = 20 s: ten accepted at 0, 2, ..., 18
        Assert.False(l.TryAcquire("startProbe"));
        time.Advance(TimeSpan.FromSeconds(41));   // t = 61 s: the call at t = 0 left the window
        Assert.True(l.TryAcquire("startProbe"));
    }

    [Theory, InlineData("buildDiagnostics"), InlineData("checkUpdate")]
    public void ExpensiveCommand_CooldownPerCommand(string cmd)
    {
        Assert.True(l.TryAcquire(cmd));
        time.Advance(TimeSpan.FromSeconds(9));
        Assert.False(l.TryAcquire(cmd));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(l.TryAcquire(cmd));
    }

    [Fact]
    public void ExpensiveCommands_IndependentOfEachOtherAndOfRestarts()
    {
        Assert.True(l.TryAcquire("buildDiagnostics"));
        Assert.True(l.TryAcquire("checkUpdate"));
        Assert.True(l.TryAcquire("setEnabled"));
    }

    [Fact]
    public void ExpensiveCommand_SevenInTenMinutes_Refused()
    {
        for (var i = 0; i < 6; i++)
        {
            Assert.True(l.TryAcquire("buildDiagnostics"), $"call {i}");
            time.Advance(TimeSpan.FromSeconds(10));
        }
        // t = 60 s: six accepted at 0, 10, ..., 50
        Assert.False(l.TryAcquire("buildDiagnostics"));
        time.Advance(TimeSpan.FromSeconds(541));   // t = 601 s: t = 0 left the 10-minute window
        Assert.True(l.TryAcquire("buildDiagnostics"));
    }

    [Fact]
    public void Expensive_IsDiagnosticsAndUpdateCheck() =>
        Assert.Equal(["buildDiagnostics", "checkUpdate"], RestartRateLimiter.Expensive.Order(StringComparer.Ordinal));

    [Fact]
    public void ConcurrentCalls_AcceptOnlyOne()
    {
        var accepted = 0;
        Parallel.For(0, 64, _ => { if (l.TryAcquire("setEnabled")) Interlocked.Increment(ref accepted); });
        Assert.Equal(1, accepted);
    }
}
