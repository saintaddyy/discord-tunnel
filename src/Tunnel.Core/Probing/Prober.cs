using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;

namespace Tunnel.Core.Probing;

/// <summary>
/// Sequential strategy prober (spec 7.1): baseline without winws, then one strategy at a time (start → settle → Discord checks →
/// stop → score). The bypass is system-wide, so strategies are never probed in parallel. Ends with winws stopped.
/// </summary>
public sealed class Prober(IWinwsRunner runner, IDnsCheck dns, TimeProvider time, ProbingOptions options)
{
    /// <summary>Host names whose answers the DNS sanity check inspects.</summary>
    public static IReadOnlyList<string> DnsHosts { get; } = ["discord.com", "gateway.discord.gg"];

    private static readonly IReadOnlyList<string> DiscordIds = [.. ProbeTargets.Discord.Select(t => t.Id)];
    private static readonly IReadOnlyList<string> ControlIds = [.. ProbeTargets.Control.Select(t => t.Id)];
    private static readonly IReadOnlyList<string> AllIds = [.. ProbeTargets.All.Select(t => t.Id)];

    public async Task<ProbeRun> RunAsync(IReadOnlyList<StrategyInfo> strategies, string version, IProbeChecker primary,
        IProbeChecker fallback, IProgress<ProbeProgress>? progress, CancellationToken ct)
    {
        var checker = primary;
        var producedBy = new List<string>();
        var results = new List<StrategyProbeResult>();
        StatusReason? abort = null;

        await runner.StopAsync().ConfigureAwait(false);

        // 1. Baseline: Discord + control targets with no winws, plus DNS.
        IReadOnlyList<CheckResult> baselineChecks;
        try
        {
            baselineChecks = await ChecksAsync(checker, AllIds, ct).ConfigureAwait(false);
        }
        catch (ProbeCheckerUnavailableException)
        {
            checker = fallback;
            baselineChecks = await ChecksAsync(checker, AllIds, ct).ConfigureAwait(false);
        }
        var baselineBy = checker.ClientKind;
        var controlOk = baselineChecks.Any(c => c.Ok && ControlIds.Contains(c.TargetId));
        var discordOk = DiscordIds.All(id => baselineChecks.Any(c => c.TargetId == id && c.Ok));
        var dnsOk = true;
        foreach (var host in DnsHosts)
        {
            var addrs = await dns.ResolveAsync(host, ct).ConfigureAwait(false);
            if (DnsSanity.LooksPoisoned(addrs))
                dnsOk = false;
        }
        var baseline = new BaselineResult(controlOk, dnsOk, discordOk);

        // 2. Baseline verdicts that no strategy can fix.
        if (!controlOk)
            abort = StatusReason.NoInternet;
        else if (!dnsOk)
            abort = StatusReason.DnsProblem;

        // 3. Strategies in catalog order.
        if (abort is null)
        {
            for (var i = 0; i < strategies.Count; i++)
            {
                var s = strategies[i];
                progress?.Report(new ProbeProgress(true, i, strategies.Count, s.Id));
                if (!s.Supported || s.Launch is null)
                {
                    results.Add(Unsupported(s.Id));
                    continue;
                }

                var started = await StartAsync(s, ct).ConfigureAwait(false);
                if (started is StartFailure.FilesMissing or StartFailure.Conflict)
                {
                    abort = started == StartFailure.FilesMissing ? StatusReason.FilesMissing : StatusReason.Conflict;
                    break;
                }
                if (started != StartFailure.None)
                {
                    results.Add(Failed(s.Id));
                    continue;
                }

                IReadOnlyList<CheckResult> checks;
                try
                {
                    try
                    {
                        checks = await ChecksAsync(checker, DiscordIds, ct).ConfigureAwait(false);
                    }
                    catch (ProbeCheckerUnavailableException) when (checker != fallback)
                    {
                        checker = fallback;
                        checks = await ChecksAsync(checker, DiscordIds, ct).ConfigureAwait(false);
                    }
                }
                catch
                {
                    await runner.StopAsync().ConfigureAwait(false);
                    throw;
                }
                await runner.StopAsync().ConfigureAwait(false);
                producedBy.Add(checker.ClientKind);
                results.Add(ProbeScorer.Score(s.Id, checks));
            }
        }

        progress?.Report(new ProbeProgress(false, strategies.Count, strategies.Count, null));

        // 4. The client that produced most strategy results; a tie goes to the later (fallback) one, which triggers the mod re-check.
        var client = producedBy.Count == 0
            ? baselineBy
            : producedBy.GroupBy(k => k).OrderByDescending(g => g.Count()).ThenByDescending(g => producedBy.LastIndexOf(g.Key)).First().Key;

        var report = new ProbeReport(time.GetUtcNow(), version, client, baseline, results);
        return new ProbeRun(report, abort, abort is null ? ProbeScorer.Best(results) : null);
    }

    /// <summary>Start → settle → Discord checks → stop → score. A start failure scores Fail; an unsupported strategy Unsupported.</summary>
    public async Task<StrategyProbeResult> CheckOneAsync(StrategyInfo s, IProbeChecker checker, CancellationToken ct)
    {
        if (!s.Supported || s.Launch is null)
            return Unsupported(s.Id);
        if (await StartAsync(s, ct).ConfigureAwait(false) != StartFailure.None)
            return Failed(s.Id);
        try
        {
            var checks = await ChecksAsync(checker, DiscordIds, ct).ConfigureAwait(false);
            return ProbeScorer.Score(s.Id, checks);
        }
        finally
        {
            await runner.StopAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Discord checks against the winws that is already running; never starts or stops it.</summary>
    public async Task<StrategyProbeResult> CheckRunningAsync(string strategyId, IProbeChecker checker, CancellationToken ct)
    {
        var checks = await ChecksAsync(checker, DiscordIds, ct).ConfigureAwait(false);
        return ProbeScorer.Score(strategyId, checks);
    }

    /// <summary>Starts winws and waits <see cref="ProbingOptions.SettleAfterStart"/>; on failure winws is left stopped.</summary>
    private async Task<StartFailure> StartAsync(StrategyInfo s, CancellationToken ct)
    {
        try
        {
            var r = await runner.StartAsync(s.Launch!, ct).ConfigureAwait(false);
            if (!r.Ok)
            {
                await runner.StopAsync().ConfigureAwait(false);
                return r.Failure == StartFailure.None ? StartFailure.LaunchError : r.Failure;
            }
            await Task.Delay(options.SettleAfterStart, time, ct).ConfigureAwait(false);
            return StartFailure.None;
        }
        catch
        {
            await runner.StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Runs the checks bounded by <see cref="ProbingOptions.PerStrategyTimeout"/>; hitting that bound fails every check.
    /// Caller cancellation and <see cref="ProbeCheckerUnavailableException"/> propagate.
    /// </summary>
    private async Task<IReadOnlyList<CheckResult>> ChecksAsync(IProbeChecker checker, IReadOnlyList<string> ids, CancellationToken ct)
    {
        using var bound = new CancellationTokenSource(options.PerStrategyTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, bound.Token);
        try
        {
            var raw = await checker.RunAsync(ids, linked.Token).ConfigureAwait(false);
            // Keep exactly one entry per requested id (a checker that skipped one counts it as failed).
            return [.. ids.Select(id => raw.FirstOrDefault(c => c is not null && c.TargetId == id)
                                       ?? new CheckResult(id, false, null, 0, "no result"))];
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && bound.IsCancellationRequested)
        {
            return [.. ids.Select(id => new CheckResult(id, false, null, 0, "timeout"))];
        }
    }

    private static StrategyProbeResult Unsupported(string id) => new(id, ProbeOutcome.Unsupported, 0, 0, null);

    private static StrategyProbeResult Failed(string id) => new(id, ProbeOutcome.Fail, 0, DiscordIds.Count, null);
}
