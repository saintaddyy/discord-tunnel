using Tunnel.Contracts.Config;

namespace Tunnel.Core.Updates;

public enum RollbackDecision { KeepNew, RollBack }

/// <summary>
/// After an update the host (M10) sets <c>ActiveVersion = new</c>, <c>PreviousVersion = old</c>, runs a full probe on the new
/// version (never during a call) and, if no strategy passes, checks the previous version's last best strategy once.
/// A network outage makes both fail, which must not be read as a bad release: roll back only when the previous version
/// still passes.
/// </summary>
public static class RollbackPolicy
{
    public static RollbackDecision Decide(bool newPasses, bool previousPasses) =>
        !newPasses && previousPasses ? RollbackDecision.RollBack : RollbackDecision.KeepNew;

    /// <summary>Swaps <c>ActiveVersion</c>/<c>PreviousVersion</c> back and adds the bad version to <c>RejectedVersions</c>.</summary>
    public static (TunnelConfig Config, TunnelState State) Apply(TunnelConfig cfg, TunnelState st)
    {
        if (cfg.ActiveVersion is not { } bad || cfg.PreviousVersion is not { } previous)
            throw new InvalidOperationException("Rollback needs both an active and a previous zapret version");

        var rejected = st.RejectedVersions.Contains(bad, StringComparer.OrdinalIgnoreCase)
            ? st.RejectedVersions
            : [.. st.RejectedVersions, bad];

        return (cfg with { ActiveVersion = previous, PreviousVersion = bad }, st with { RejectedVersions = rejected });
    }
}
