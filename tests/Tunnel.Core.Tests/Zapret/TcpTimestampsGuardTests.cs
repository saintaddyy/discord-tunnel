using Tunnel.Contracts.Config;
using Tunnel.Core.Zapret;

namespace Tunnel.Core.Tests.Zapret;

internal sealed class FakeTcpTimestamps(TcpTimestampsMode? value) : ITcpTimestamps
{
    public TcpTimestampsMode? Value { get; set; } = value;
    public List<TcpTimestampsMode> Sets { get; } = [];

    public TcpTimestampsMode? Get() => Value;

    public void Set(TcpTimestampsMode mode)
    {
        Sets.Add(mode);
        Value = mode;
    }
}

public sealed class TcpTimestampsGuardTests
{
    [Fact]
    public void Ensure_RecordsPreviousOnce_AndEnables()
    {
        var t = new FakeTcpTimestamps(TcpTimestampsMode.Allowed);            // the Windows default
        var s = TcpTimestampsGuard.EnsureEnabled(t, TunnelState.Default);
        Assert.Equal(TcpTimestampsMode.Allowed, s.TcpTimestampsPrevious);
        Assert.Equal([TcpTimestampsMode.Enabled], t.Sets);
        t.Value = TcpTimestampsMode.Enabled;
        s = TcpTimestampsGuard.EnsureEnabled(t, s);
        Assert.Equal(TcpTimestampsMode.Allowed, s.TcpTimestampsPrevious);
        Assert.Single(t.Sets);
    }

    /// <summary>The original value reaches the host before the setting changes, also when the change then throws.</summary>
    [Fact]
    public void Ensure_RecordsBeforeChanging_EvenWhenTheChangeThrows()
    {
        var t = new ThrowingTcp();
        var recorded = new List<(TcpTimestampsMode? Previous, int SetsSoFar)>();
        Assert.Throws<InvalidOperationException>(() =>
            TcpTimestampsGuard.EnsureEnabled(t, TunnelState.Default, s => recorded.Add((s.TcpTimestampsPrevious, t.Sets))));
        Assert.Equal([(TcpTimestampsMode.Disabled, 0)], recorded);

        // already recorded: nothing to save again
        recorded.Clear();
        var known = TunnelState.Default with { TcpTimestampsPrevious = TcpTimestampsMode.Disabled };
        Assert.Throws<InvalidOperationException>(() => TcpTimestampsGuard.EnsureEnabled(t, known, s => recorded.Add((s.TcpTimestampsPrevious, t.Sets))));
        Assert.Empty(recorded);
    }

    private sealed class ThrowingTcp : ITcpTimestamps
    {
        public int Sets;

        public TcpTimestampsMode? Get() => TcpTimestampsMode.Disabled;

        public void Set(TcpTimestampsMode mode)
        {
            Sets++;
            throw new InvalidOperationException("netsh timed out");
        }
    }

    [Fact]
    public void Ensure_AlreadyEnabled_RecordsEnabled_NoSet()
    {
        var t = new FakeTcpTimestamps(TcpTimestampsMode.Enabled);
        var s = TcpTimestampsGuard.EnsureEnabled(t, TunnelState.Default);
        Assert.Equal(TcpTimestampsMode.Enabled, s.TcpTimestampsPrevious);
        Assert.Empty(t.Sets);
    }

    [Fact]
    public void Ensure_PreviousAlreadyRecorded_IsNotOverwritten()
    {
        var t = new FakeTcpTimestamps(TcpTimestampsMode.Disabled);   // e.g. someone switched it back meanwhile
        var s = TcpTimestampsGuard.EnsureEnabled(t, TunnelState.Default with { TcpTimestampsPrevious = TcpTimestampsMode.Allowed });
        Assert.Equal(TcpTimestampsMode.Allowed, s.TcpTimestampsPrevious);
        Assert.Equal([TcpTimestampsMode.Enabled], t.Sets);
    }

    [Theory]
    [InlineData(TcpTimestampsMode.Allowed, true)]
    [InlineData(TcpTimestampsMode.Disabled, true)]
    [InlineData(TcpTimestampsMode.Enabled, false)]
    public void Restore_PutsBackExactlyThePreviousValue(TcpTimestampsMode previous, bool expectSet)
    {
        var t = new FakeTcpTimestamps(TcpTimestampsMode.Enabled);
        TcpTimestampsGuard.Restore(t, TunnelState.Default with { TcpTimestampsPrevious = previous });
        if (expectSet) Assert.Equal([previous], t.Sets);
        else Assert.Empty(t.Sets);
    }

    [Fact]
    public void Restore_NothingRecorded_NoSet()
    {
        var t = new FakeTcpTimestamps(TcpTimestampsMode.Enabled);
        TcpTimestampsGuard.Restore(t, TunnelState.Default);
        Assert.Empty(t.Sets);
    }

    [Fact]
    public void Ensure_UnreadableValue_ChangesNothing()
    {
        var t = new FakeTcpTimestamps(null);
        var s = TcpTimestampsGuard.EnsureEnabled(t, TunnelState.Default);
        Assert.Same(TunnelState.Default, s);
        Assert.Empty(t.Sets);
    }
}
