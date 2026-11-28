using System.Collections.Frozen;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Control;

/// <summary>
/// Global (all clients together) rate limit of the commands that make the SYSTEM service do real work (spec 7.2:
/// "commands that restart winws are rate-limited"; a same-user program must not keep the service busy).
/// <list type="bullet">
/// <item><see cref="Limited"/> (restart winws): one shared budget, at least 2 s since the last accepted one and at most 10 in any 60 s.</item>
/// <item><see cref="Expensive"/> (diagnostics zip, GitHub check): a budget per command, at least 10 s apart and at most 6 in any 10 min.</item>
/// <item>Everything else is never limited.</item>
/// </list>
/// A refused call does not use up budget.
/// </summary>
public sealed class RestartRateLimiter(TimeProvider time)
{
    public static readonly IReadOnlySet<string> Limited =
        new[] { Commands.SetEnabled, Commands.SelectStrategy, Commands.StartProbe, Commands.InstallUpdate }.ToFrozenSet(StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> Expensive =
        new[] { Commands.BuildDiagnostics, Commands.CheckUpdate }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly Policy RestartPolicy = new(TimeSpan.FromSeconds(2), 10, TimeSpan.FromSeconds(60));
    private static readonly Policy ExpensivePolicy = new(TimeSpan.FromSeconds(10), 6, TimeSpan.FromMinutes(10));

    private readonly object gate = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> history = new(StringComparer.Ordinal);

    public bool TryAcquire(string cmd)
    {
        string bucket;
        Policy policy;
        if (Limited.Contains(cmd))
            (bucket, policy) = ("restart", RestartPolicy);
        else if (Expensive.Contains(cmd))
            (bucket, policy) = (cmd, ExpensivePolicy);
        else
            return true;

        lock (gate)
        {
            var now = time.GetUtcNow();
            if (!history.TryGetValue(bucket, out var accepted))
                history[bucket] = accepted = new Queue<DateTimeOffset>();
            while (accepted.Count > 0 && now - accepted.Peek() >= policy.Window)
                accepted.Dequeue();
            if (accepted.Count > 0 && now - accepted.Last() < policy.MinInterval)
                return false;
            if (accepted.Count >= policy.MaxPerWindow)
                return false;
            accepted.Enqueue(now);
            return true;
        }
    }

    private sealed record Policy(TimeSpan MinInterval, int MaxPerWindow, TimeSpan Window);
}
