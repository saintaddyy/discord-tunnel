using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;

namespace Tunnel.Service;

/// <summary>Everything <see cref="StatusBuilder.Build"/> needs, taken on the controller's actor loop.</summary>
/// <param name="Wanted">Lifecycle <c>ShouldRun</c>.</param>
/// <param name="Running">winws runs (outside a probe).</param>
/// <param name="ProbeAbort">NoInternet / DnsProblem of the last probe, until the next successful start or probe.</param>
/// <param name="NoWorkingStrategy">Failover gave up, or an automatic probe found no working strategy.</param>
/// <param name="WinwsExited">winws exited unexpectedly and the restart failed (or it exited twice within 60 s).</param>
/// <param name="Strategy">Effective strategy id (the running one, else the selected one if it is supported).</param>
public sealed record ControllerSnapshot(
    bool Probing, ProbeProgress? Probe, IReadOnlyList<ConflictInfo> Conflicts, bool Wanted, bool? ManualOverride,
    bool DiscordRunning, bool AutoOn, bool Running, bool FilesMissing, StatusReason? ProbeAbort, bool NoWorkingStrategy,
    bool WinwsExited, string? Strategy, IReadOnlyList<StrategyInfo> Catalog, ProbeReport? LastProbe, string? ActiveVersion,
    int? PingMs, VoiceState Voice, UpdateInfo Update, SettingsDto Settings, string ServiceVersion);

/// <summary>Maps the controller's state to the pipe <see cref="StatusDto"/> (spec 2 goal 7, 7.3; table in plan M10 Task 2).</summary>
public static class StatusBuilder
{
    public static StatusDto Build(ControllerSnapshot s)
    {
        var (state, health, reason) = Classify(s);
        return new StatusDto(StatusDto.ZapretMode, state, health, reason, s.Wanted, s.ManualOverride, s.Strategy,
            Strategies(s), s.Probe, s.PingMs, s.Voice, s.Conflicts, s.Update, s.Settings, s.ActiveVersion, s.ServiceVersion,
            s.DiscordRunning);
    }

    private static (BypassState, Health, StatusReason) Classify(ControllerSnapshot s)
    {
        if (s.Probing)
            return (BypassState.Probing, Health.Yellow, StatusReason.Ok);
        if (s.Conflicts.Count > 0 && s.Wanted)
            return (BypassState.Error, Health.Red, StatusReason.Conflict);
        if (s.FilesMissing)
            return (BypassState.Error, Health.Red, StatusReason.FilesMissing);
        if (s.ProbeAbort == StatusReason.NoInternet && !s.Running)
            return (BypassState.Error, Health.Yellow, StatusReason.NoInternet);
        if (s.ProbeAbort == StatusReason.DnsProblem && !s.Running)
            return (BypassState.Error, Health.Red, StatusReason.DnsProblem);
        if (s.NoWorkingStrategy)
            return (s.Running ? BypassState.On : BypassState.Error, Health.Red, StatusReason.NoWorkingStrategy);
        if (s.WinwsExited && !s.Running)
            return (BypassState.Error, Health.Red, StatusReason.WinwsExited);
        if (s.Wanted && s.Strategy is null && !s.Running)
            return (BypassState.Error, Health.Red, StatusReason.NoStrategySelected);
        if (s.Running && s.Update.State == UpdateState.NeedsNewerTunnel)
            return (BypassState.On, Health.Yellow, StatusReason.UpdateNeedsNewerTunnel);
        if (s.Running)
            return (BypassState.On, Health.Green, StatusReason.Ok);
        if (s.Wanted)
            return (BypassState.Starting, Health.Yellow, StatusReason.Ok);
        if (!s.DiscordRunning)
            return (BypassState.Off, Health.Green, StatusReason.DiscordNotRunning);
        return (BypassState.Off, Health.Yellow, StatusReason.ManualOff);
    }

    private static List<StrategyEntry> Strategies(ControllerSnapshot s)
    {
        var results = s.LastProbe is { } p && string.Equals(p.Version, s.ActiveVersion, StringComparison.OrdinalIgnoreCase)
            ? p.Results.Where(r => r is not null).GroupBy(r => r.StrategyId).ToDictionary(g => g.Key, g => g.First())
            : [];
        return [.. s.Catalog.Select(c => new StrategyEntry(c.Id, c.Supported, results.GetValueOrDefault(c.Id)))];
    }
}
