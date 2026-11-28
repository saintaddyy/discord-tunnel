using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Updates;

namespace Tunnel.Service.Adapters;

/// <summary><see cref="IUpdater"/> over M8's <see cref="UpdateManager"/>.</summary>
public sealed class UpdateManagerUpdater(UpdateManager manager) : IUpdater
{
    public bool Configured => manager.Configured;

    public Task<CheckOutcome> CheckAsync(TunnelConfig cfg, TunnelState st, CancellationToken ct) => manager.CheckAsync(cfg, st, ct);

    public Task<(UpdateState State, string? InstalledVersion)> InstallAsync(ReleaseInfo release, CancellationToken ct, string? activeVersion,
        Action? onDownloaded = null) =>
        manager.InstallAsync(release, ct, activeVersion, onDownloaded);

    public void PruneVersions(string active, string? previous) => manager.PruneVersions(active, previous);
}
