using System.Collections.Concurrent;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;

namespace Tunnel.Core.Probing;

/// <summary>
/// Checks executed by the mod's main process (Electron net, Chromium's ClientHello): sends a <see cref="ProbeRequestDto"/> and
/// waits for the matching <c>reportProbeResult</c>, which the host passes to <see cref="Complete"/>.
/// </summary>
public sealed class ModProbeChecker(Func<ProbeRequestDto, Task> sendToMod, TimeProvider time, TimeSpan checkTimeout,
    TimeSpan replyTimeout, bool reuseSession = false) : IProbeChecker
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ProbeResultArgs>> _pending = new();

    public string ClientKind => "mod";

    public async Task<IReadOnlyList<CheckResult>> RunAsync(IReadOnlyList<string> targetIds, CancellationToken ct)
    {
        var probeId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<ProbeResultArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[probeId] = tcs;
        try
        {
            try
            {
                await sendToMod(new ProbeRequestDto(probeId, targetIds, (int)checkTimeout.TotalMilliseconds, reuseSession)).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new ProbeCheckerUnavailableException("Could not send the probe request to the mod", e);
            }

            ProbeResultArgs args;
            try
            {
                args = await tcs.Task.WaitAsync(replyTimeout, time, ct).ConfigureAwait(false);
            }
            catch (TimeoutException e)
            {
                throw new ProbeCheckerUnavailableException("The mod did not reply in time", e);
            }
            return Map(targetIds, args);
        }
        finally
        {
            _pending.TryRemove(probeId, out _);
        }
    }

    /// <summary>A <c>reportProbeResult</c> arrived. Unknown or late probe ids are ignored.</summary>
    public void Complete(ProbeResultArgs args)
    {
        if (_pending.TryGetValue(args.ProbeId, out var tcs))
            tcs.TrySetResult(args);
    }

    /// <summary>The mod's pipe connection is gone: every pending run throws <see cref="ProbeCheckerUnavailableException"/>.</summary>
    public void Disconnected()
    {
        foreach (var tcs in _pending.Values)
            tcs.TrySetException(new ProbeCheckerUnavailableException("The mod disconnected"));
    }

    private static List<CheckResult> Map(IReadOnlyList<string> requested, ProbeResultArgs args)
    {
        var byId = new Dictionary<string, CheckResult>();
        foreach (var c in args.Checks)
        {
            if (c?.TargetId is null)
                continue;
            byId.TryAdd(c.TargetId, c);
        }
        return [.. requested.Select(id => byId.TryGetValue(id, out var c) ? c : new CheckResult(id, false, null, 0, "no result"))];
    }
}
