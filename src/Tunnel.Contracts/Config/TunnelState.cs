using Tunnel.Contracts.Protocol;

namespace Tunnel.Contracts.Config;

public sealed record CheckSummary(string TargetId, bool Ok, int? LatencyMs);

public sealed record BaselineResult(bool ControlOk, bool DnsOk, bool DiscordOkWithoutBypass);

/// <summary>Reused by <see cref="StrategyEntry.LastResult"/> in the pipe status.</summary>
public sealed record StrategyProbeResult(string StrategyId, ProbeOutcome Outcome, int Passed, int Total, int? LatencyMs);

public sealed record ProbeReport(DateTimeOffset At, string Version, string Client, BaselineResult Baseline, IReadOnlyList<StrategyProbeResult> Results);

/// <summary>netsh "timestamps": disabled | enabled | allowed. The Windows default is allowed.</summary>
public enum TcpTimestampsMode { Disabled, Enabled, Allowed }

/// <summary><c>%ProgramData%\Tunnel\state.json</c>.</summary>
public sealed record TunnelState(int Schema, ProbeReport? LastProbe, string? LastWorkingStrategy, IReadOnlyList<string> RejectedVersions,
    TcpTimestampsMode? TcpTimestampsPrevious, bool DefenderExclusionAdded, DateTimeOffset? LastUpdateCheck)
{
    public static TunnelState Default { get; } = new(1, null, null, [], null, false, null);
}
