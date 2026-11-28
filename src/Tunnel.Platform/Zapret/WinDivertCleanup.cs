using System.ComponentModel;
using Tunnel.Contracts;
using Tunnel.Core.Abstractions;
using Tunnel.Platform.Services;

namespace Tunnel.Platform.Zapret;

/// <summary>After winws stops, the WinDivert driver service stays loaded; stop it unless another WinDivert user runs (spec 5, 7.1).</summary>
public static class WinDivertCleanup
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

    /// <summary>True if the driver was running, no conflict was found, and it was stopped.</summary>
    public static bool StopIfIdle(IServiceControl svc, IConflictScanner scanner)
    {
        if (svc.Query(TunnelConstants.WinDivertServiceName) is not { Status: SvcStatus.Running }) return false;
        if (scanner.Scan().Count > 0) return false;
        try
        {
            svc.Stop(TunnelConstants.WinDivertServiceName, StopTimeout);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or System.ServiceProcess.TimeoutException)
        {
            return false;
        }
    }
}
