using Tunnel.Contracts.Config;
using Tunnel.Core.Updates;

namespace Tunnel.Core.Tests.Updates;

public sealed class RollbackPolicyTests
{
    [Fact]
    public void Rollback_OnlyWhenPreviousPasses()
    {
        Assert.Equal(RollbackDecision.RollBack, RollbackPolicy.Decide(false, true));
        Assert.Equal(RollbackDecision.KeepNew, RollbackPolicy.Decide(true, true));
        Assert.Equal(RollbackDecision.KeepNew, RollbackPolicy.Decide(true, false));
    }

    [Fact]
    public void NoRollback_WhenBothFail() => Assert.Equal(RollbackDecision.KeepNew, RollbackPolicy.Decide(false, false));

    [Fact]
    public void Apply_SwapsAndRejects()
    {
        var cfg = TunnelConfig.Default with { ActiveVersion = "1.11.0", PreviousVersion = "1.10.4", SelectedStrategy = "general" };
        var st = TunnelState.Default with { RejectedVersions = ["1.9"] };

        var (c, s) = RollbackPolicy.Apply(cfg, st);

        Assert.Equal("1.10.4", c.ActiveVersion);
        Assert.Equal("1.11.0", c.PreviousVersion);
        Assert.Equal("general", c.SelectedStrategy);
        Assert.Equal(["1.9", "1.11.0"], s.RejectedVersions);
    }

    [Fact]
    public void Apply_AlreadyRejected_NotDuplicated()
    {
        var cfg = TunnelConfig.Default with { ActiveVersion = "1.11.0", PreviousVersion = "1.10.4" };
        var (_, s) = RollbackPolicy.Apply(cfg, TunnelState.Default with { RejectedVersions = ["1.11.0"] });
        Assert.Equal(["1.11.0"], s.RejectedVersions);
    }

    [Fact]
    public void Apply_NoPrevious_Throws()
    {
        var cfg = TunnelConfig.Default with { ActiveVersion = "1.11.0", PreviousVersion = null };
        Assert.Throws<InvalidOperationException>(() => RollbackPolicy.Apply(cfg, TunnelState.Default));
    }
}
