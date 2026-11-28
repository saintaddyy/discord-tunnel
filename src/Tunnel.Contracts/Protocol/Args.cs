using System.Text.Json;

namespace Tunnel.Contracts.Protocol;

public sealed record HelloArgs(DiscordVariant Variant, string DiscordVersion, string Locale, string ModVersion);

public sealed record SetEnabledArgs(bool Enabled);

public sealed record SelectStrategyArgs(string StrategyId);

public sealed record StartProbeArgs(bool ConfirmDuringCall);

/// <summary>Keys: "autoOn" bool, "failover" bool, "updateMode" <see cref="UpdateMode"/>.</summary>
public sealed record SetSettingArgs(string Key, JsonElement Value);

/// <summary>Ids from <see cref="ConflictInfo.Id"/> only.</summary>
public sealed record StopConflictArgs(string ConflictId);

/// <summary>Source: "store" | "dom" | "none".</summary>
public sealed record VoiceReportArgs(VoiceState State, bool InCall, int? PingMs, string Source);

public sealed record CheckResult(string TargetId, bool Ok, int? LatencyMs, long Bytes, string? Error);

public sealed record ProbeResultArgs(string ProbeId, IReadOnlyList<CheckResult> Checks);

/// <summary>
/// ReuseSession: false for strategy probes (a fresh in-memory Electron session per request, spec 7.1);
/// true for the 60 s health check (one long-lived probe session; Electron never frees sessions, see M6 Task 3).
/// </summary>
public sealed record ProbeRequestDto(string ProbeId, IReadOnlyList<string> TargetIds, int TimeoutMs, bool ReuseSession);

public sealed record DiagnosticsResult(string ZipPath);
