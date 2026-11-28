using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Probing;

namespace Tunnel.Core.Tests.Fakes;

/// <summary>
/// Maps (currently running strategy or null for "no winws", target id) → ok via <see cref="Ok"/>, latency via <see cref="Latency"/>.
/// <see cref="UnavailableFromCall"/>: the n-th call (1-based) and every later one throw <see cref="ProbeCheckerUnavailableException"/>.
/// </summary>
public sealed class ScriptedChecker(FakeWinwsRunner runner, string kind = "mod") : IProbeChecker
{
    public string ClientKind => kind;

    public Func<string?, string, bool> Ok { get; set; } = (_, _) => true;

    public Func<string?, string, int> Latency { get; set; } = (_, _) => 100;

    public int? UnavailableFromCall { get; set; }

    /// <summary>When true, every call waits until its token is cancelled.</summary>
    public bool Hang { get; set; }

    public List<(string? Running, IReadOnlyList<string> Targets)> Calls { get; } = [];

    public async Task<IReadOnlyList<CheckResult>> RunAsync(IReadOnlyList<string> targetIds, CancellationToken ct)
    {
        Calls.Add((runner.Running, targetIds));
        if (UnavailableFromCall is { } n && Calls.Count >= n)
            throw new ProbeCheckerUnavailableException("scripted");
        if (Hang)
            await Task.Delay(Timeout.Infinite, ct);
        var running = runner.Running;
        return [.. targetIds.Select(t => Ok(running, t)
            ? new CheckResult(t, true, Latency(running, t), 70000, null)
            : new CheckResult(t, false, null, 0, "timeout"))];
    }
}
