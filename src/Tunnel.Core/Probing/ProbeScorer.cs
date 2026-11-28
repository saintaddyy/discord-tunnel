using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Probing;

/// <summary>Turns one strategy's Discord checks into a <see cref="StrategyProbeResult"/> and ranks strategies.</summary>
public static class ProbeScorer
{
    /// <summary>Ok if all checks passed, Partial if some, Fail if none (or no checks); latency = rounded mean of passed checks.</summary>
    public static StrategyProbeResult Score(string strategyId, IReadOnlyList<CheckResult> discordChecks)
    {
        var passed = discordChecks.Where(c => c.Ok).ToList();
        var total = discordChecks.Count;
        var outcome = passed.Count == 0 ? ProbeOutcome.Fail
            : passed.Count == total ? ProbeOutcome.Ok
            : ProbeOutcome.Partial;
        var withLatency = passed.Where(c => c.LatencyMs is not null).Select(c => (double)c.LatencyMs!.Value).ToList();
        int? latency = withLatency.Count == 0 ? null : (int)Math.Round(withLatency.Average(), MidpointRounding.AwayFromZero);
        return new StrategyProbeResult(strategyId, outcome, passed.Count, total, latency);
    }

    /// <summary>Ok by latency asc, then Partial by Passed desc then latency asc, then Fail, then Unsupported; stable.</summary>
    public static IReadOnlyList<StrategyProbeResult> Rank(IReadOnlyList<StrategyProbeResult> results) =>
        [.. results
            .OrderBy(r => Group(r.Outcome))
            .ThenBy(r => r.Outcome == ProbeOutcome.Partial ? -r.Passed : 0)
            .ThenBy(r => r.Outcome is ProbeOutcome.Ok or ProbeOutcome.Partial ? r.LatencyMs ?? int.MaxValue : 0)];

    /// <summary>First Ok strategy of <see cref="Rank"/>, else null.</summary>
    public static string? Best(IReadOnlyList<StrategyProbeResult> results) =>
        Rank(results).FirstOrDefault(r => r.Outcome == ProbeOutcome.Ok)?.StrategyId;

    private static int Group(ProbeOutcome o) => o switch
    {
        ProbeOutcome.Ok => 0,
        ProbeOutcome.Partial => 1,
        ProbeOutcome.Fail => 2,
        _ => 3,
    };
}
