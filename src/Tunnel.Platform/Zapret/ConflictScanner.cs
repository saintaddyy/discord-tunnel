using System.ComponentModel;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Platform.Services;

namespace Tunnel.Platform.Zapret;

/// <summary>
/// Finds other DPI-bypass users of WinDivert from the hardcoded list (spec 7.1): running services
/// <see cref="TunnelConstants.ConflictServiceNames"/> and <see cref="TunnelConstants.ConflictProcessNames"/> processes
/// outside Tunnel's own zapret folder. "Stop it" stops + sets Manual start, or kills; nothing is ever deleted.
/// </summary>
public sealed class ConflictScanner(IServiceControl svc, IProcessQuery procs, string tunnelZapretDir) : IConflictScanner
{
    /// <summary>Below the 30 s reply timeout of both pipe clients (mod and Tunnel window), so "Stop it" answers before they give up.</summary>
    private static readonly TimeSpan ServiceStopTimeout = TimeSpan.FromSeconds(20);

    private readonly object _gate = new();
    private IReadOnlyList<ConflictInfo> _last = [];

    public IReadOnlyList<ConflictInfo> Scan()
    {
        var found = new List<ConflictInfo>();
        foreach (var name in TunnelConstants.ConflictServiceNames)
        {
            if (svc.Query(name) is { Status: SvcStatus.Running or SvcStatus.StartPending })
                found.Add(new ConflictInfo("service:" + name, "service", name));
        }
        foreach (var name in TunnelConstants.ConflictProcessNames)
        {
            foreach (var p in procs.ByName(name).OrderBy(p => p.Pid))
            {
                if (IsForeign(p)) found.Add(new ConflictInfo($"process:{name}:{p.Pid}", "process", name));
            }
        }
        lock (_gate) _last = found;
        return found;
    }

    public Task<bool> StopAsync(string conflictId)
    {
        ConflictInfo? conflict;
        lock (_gate) conflict = _last.FirstOrDefault(c => c.Id == conflictId);
        if (conflict is null) return Task.FromResult(false);
        return Task.Run(() => conflict.Kind == "service" ? StopService(conflict.Name) : KillProcess(conflict));
    }

    private bool IsForeign(ProcessEntry p) => p.ImagePath is null || !WinwsRunner.IsUnder(p.ImagePath, tunnelZapretDir);

    private bool StopService(string name)
    {
        var ok = true;
        try { svc.Stop(name, ServiceStopTimeout); }
        catch (Exception ex) when (IsControlFailure(ex)) { ok = false; }
        // Set Manual even if Stop failed, so it does not come back after a reboot (spec 7.1).
        try { svc.SetStartTypeManual(name); }
        catch (Exception ex) when (IsControlFailure(ex)) { ok = false; }
        return ok;
    }

    private bool KillProcess(ConflictInfo conflict)
    {
        var pid = int.Parse(conflict.Id[(conflict.Id.LastIndexOf(':') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        // Re-check: the pid must still belong to a foreign process of that name (pid reuse, or it became ours).
        var still = procs.ByName(conflict.Name).FirstOrDefault(p => p.Pid == pid);
        if (still is null || !IsForeign(still)) return false;
        try
        {
            procs.Kill(pid);
            return true;
        }
        catch (Exception ex) when (IsControlFailure(ex) || ex is ArgumentException)
        {
            return false;
        }
    }

    private static bool IsControlFailure(Exception ex) =>
        ex is InvalidOperationException or Win32Exception or System.ServiceProcess.TimeoutException or UnauthorizedAccessException;
}
