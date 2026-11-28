using Microsoft.Extensions.Logging;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Failover;
using Tunnel.Core.Lifecycle;
using Tunnel.Core.Probing;
using Tunnel.Core.Storage;
using Tunnel.Core.Updates;
using Tunnel.Core.Zapret;
using Tunnel.Platform.Services;

namespace Tunnel.Service;

/// <summary>The update calls the controller needs (real: <see cref="Adapters.UpdateManagerUpdater"/> over M8's <see cref="UpdateManager"/>).</summary>
public interface IUpdater
{
    /// <summary>False when this build has no approved-versions address: the controller never checks for updates and reports
    /// <see cref="UpdateState.NotConfigured"/>.</summary>
    bool Configured { get; }

    Task<CheckOutcome> CheckAsync(TunnelConfig cfg, TunnelState st, CancellationToken ct);

    /// <param name="onDownloaded">Called once the download is verified, before the files are unpacked and validated.</param>
    Task<(UpdateState State, string? InstalledVersion)> InstallAsync(ReleaseInfo release, CancellationToken ct, string? activeVersion,
        Action? onDownloaded = null);

    void PruneVersions(string active, string? previous);
}

/// <summary>Every collaborator of <see cref="TunnelController"/>; the worker builds the real ones, tests pass fakes.</summary>
/// <param name="KillLeftovers">Kills winws left over under <c>ZapretDir</c> (<c>LeftoverKiller.KillUnder</c>); runs first at start.</param>
/// <param name="StartWatchdog">Starts the injection watchdog (<c>InjectionWatchdog.Start</c>).</param>
/// <param name="WatchdogCheckAll">Synchronous, impersonating check of every user (<c>InjectionWatchdog.CheckAll</c>); called off the actor loop.</param>
/// <param name="SendToMod">Sends a <c>probeRequest</c> event to the given pipe connection.</param>
public sealed record ControllerDeps(
    TimeProvider Time,
    TunnelPaths Paths,
    JsonFileStore<TunnelConfig> ConfigStore,
    JsonFileStore<TunnelState> StateStore,
    IStrategyCatalog Catalog,
    IWinwsRunner Runner,
    IConflictScanner Conflicts,
    IServiceControl Services,
    ITcpTimestamps Tcp,
    IDiscordProcessMonitor Monitor,
    IDnsCheck Dns,
    IProbeChecker ServiceChecker,
    IUpdater Updater,
    Action KillLeftovers,
    Action StartWatchdog,
    Action WatchdogCheckAll,
    Func<ProbeRequestDto, string, Task> SendToMod,
    ILogger Log)
{
    public ProbingOptions Probing { get; init; } = new();

    public FailoverOptions Failover { get; init; } = new();

    public LifecycleOptions Lifecycle { get; init; } = new();

    public string ServiceVersion { get; init; } = typeof(ControllerDeps).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
}
