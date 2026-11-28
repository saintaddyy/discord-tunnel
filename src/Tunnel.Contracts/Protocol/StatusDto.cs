using Tunnel.Contracts.Config;

namespace Tunnel.Contracts.Protocol;

/// <summary>Id "service:GoodbyeDPI" | "process:winws.exe:1234"; Kind "service" | "process".</summary>
public sealed record ConflictInfo(string Id, string Kind, string Name);

public sealed record StrategyEntry(string Id, bool Supported, StrategyProbeResult? LastResult);

public sealed record ProbeProgress(bool Running, int Done, int Total, string? Current);

public sealed record UpdateInfo(UpdateState State, string? AvailableVersion);

public sealed record SettingsDto(bool AutoOn, bool Failover, UpdateMode UpdateMode);

/// <summary>
/// Mode is always "zapret" in v1 (v2 slot). Enabled = bypass is wanted right now (lifecycle ShouldRun);
/// ManualOverride = null while following auto-on, else the manual choice for this Discord session;
/// Strategy = id of the selected strategy; Strategies = all strategies of the active version in catalog order;
/// Conflicts = latest conflict scan (filled even when bypass is off); DiscordRunning = at least one Discord process exists.
/// </summary>
public sealed record StatusDto(string Mode, BypassState State, Health Health, StatusReason Reason, bool Enabled,
    bool? ManualOverride, string? Strategy, IReadOnlyList<StrategyEntry> Strategies, ProbeProgress? Probe,
    int? PingMs, VoiceState Voice, IReadOnlyList<ConflictInfo> Conflicts, UpdateInfo Update, SettingsDto Settings,
    string? ZapretVersion, string ServiceVersion, bool DiscordRunning)
{
    public const string ZapretMode = "zapret";
}
