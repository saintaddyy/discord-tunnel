using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Probing;

/// <summary>When probes may run (spec 7.1: never automatically during a call; manual during a call needs confirmation).</summary>
public static class ProbePolicy
{
    /// <summary>No call, and no probe yet / probe of another zapret version / no strategy selected.</summary>
    public static bool ShouldAutoProbe(TunnelConfig cfg, TunnelState st, bool callActive) =>
        !callActive && (st.LastProbe is null || st.LastProbe.Version != cfg.ActiveVersion || cfg.SelectedStrategy is null);

    /// <summary>The last pick came from the service-side checker and the mod (Chromium's ClientHello) can now re-check it.</summary>
    public static bool NeedsModRecheck(TunnelState st, bool modConnected, bool callActive) =>
        modConnected && !callActive && st.LastProbe?.Client == "service";

    /// <summary><see cref="ErrorCodes.CallActive"/> when a call is active and the user did not confirm, else null.</summary>
    public static string? ManualProbeError(bool callActive, bool confirmDuringCall) =>
        callActive && !confirmDuringCall ? ErrorCodes.CallActive : null;
}
