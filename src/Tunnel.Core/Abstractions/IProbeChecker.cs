using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Abstractions;

/// <summary>Runs reachability checks for <see cref="ProbeTargets"/> ids (service-side HTTP or through the mod).</summary>
public interface IProbeChecker
{
    /// <summary>"mod" | "service".</summary>
    string ClientKind { get; }

    Task<IReadOnlyList<CheckResult>> RunAsync(IReadOnlyList<string> targetIds, CancellationToken ct);
}
