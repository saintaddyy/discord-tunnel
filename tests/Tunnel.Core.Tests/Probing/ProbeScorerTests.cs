using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Probing;

namespace Tunnel.Core.Tests.Probing;

public class ProbeScorerTests
{
    static CheckResult C(string id, bool ok, int ms = 100) => new(id, ok, ok ? ms : null, ok ? 40000 : 0, ok ? null : "timeout");

    [Fact] public void Score_AllPass_Ok() => Assert.Equal(ProbeOutcome.Ok, ProbeScorer.Score("a", [C("api", true, 100), C("download", true, 300)]).Outcome);

    [Fact] public void Score_MeanLatency() => Assert.Equal(200, ProbeScorer.Score("a", [C("api", true, 100), C("download", true, 300)]).LatencyMs);

    [Fact]
    public void Score_MeanLatency_Rounded() => Assert.Equal(102, ProbeScorer.Score("a", [C("api", true, 101), C("cdn", true, 102), C("x", true, 102)]).LatencyMs);

    [Fact]
    public void Score_Some_Partial()
    {
        var r = ProbeScorer.Score("a", [C("api", true, 100), C("download", false)]);
        Assert.Equal(ProbeOutcome.Partial, r.Outcome);
        Assert.Equal(1, r.Passed);
        Assert.Equal(2, r.Total);
        Assert.Equal(100, r.LatencyMs);
        Assert.Equal("a", r.StrategyId);
    }

    [Fact]
    public void Score_None_FailNullLatency()
    {
        var r = ProbeScorer.Score("a", [C("api", false), C("download", false)]);
        Assert.Equal(ProbeOutcome.Fail, r.Outcome);
        Assert.Null(r.LatencyMs);
    }

    [Fact] public void Score_Empty_Fail() => Assert.Equal(ProbeOutcome.Fail, ProbeScorer.Score("a", []).Outcome);

    [Fact]
    public void Rank_OkBeforePartial_FasterFirst()
    {
        var r = ProbeScorer.Rank([new("slow", ProbeOutcome.Ok, 5, 5, 400), new("part", ProbeOutcome.Partial, 4, 5, 50), new("fast", ProbeOutcome.Ok, 5, 5, 90)]);
        Assert.Equal(["fast", "slow", "part"], r.Select(x => x.StrategyId));
    }

    [Fact]
    public void Rank_FullOrder_Stable()
    {
        var r = ProbeScorer.Rank([
            new StrategyProbeResult("u", ProbeOutcome.Unsupported, 0, 0, null),
            new("f1", ProbeOutcome.Fail, 0, 5, null),
            new("p3", ProbeOutcome.Partial, 3, 5, 10),
            new("p4slow", ProbeOutcome.Partial, 4, 5, 300),
            new("p4fast", ProbeOutcome.Partial, 4, 5, 100),
            new("f2", ProbeOutcome.Fail, 0, 5, null),
            new("ok1", ProbeOutcome.Ok, 5, 5, 100),
            new("ok2", ProbeOutcome.Ok, 5, 5, 100),
        ]);
        Assert.Equal(["ok1", "ok2", "p4fast", "p4slow", "p3", "f1", "f2", "u"], r.Select(x => x.StrategyId));
    }

    [Fact] public void Best_NoneOk_Null() => Assert.Null(ProbeScorer.Best([new("p", ProbeOutcome.Partial, 3, 5, 10)]));

    [Fact]
    public void Best_FastestOk() =>
        Assert.Equal("b", ProbeScorer.Best([new("a", ProbeOutcome.Ok, 5, 5, 200), new("b", ProbeOutcome.Ok, 5, 5, 50)]));
}
