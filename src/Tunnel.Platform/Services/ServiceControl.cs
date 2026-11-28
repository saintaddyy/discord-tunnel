using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace Tunnel.Platform.Services;

/// <summary>Real service control (ServiceController + ChangeServiceConfigW). Works for driver services such as WinDivert too.</summary>
public sealed class ServiceControl : IServiceControl
{
    public ServiceStatusInfo? Query(string name)
    {
        using var sc = new ServiceController(name);
        try
        {
            var status = sc.Status switch
            {
                ServiceControllerStatus.Stopped => SvcStatus.Stopped,
                ServiceControllerStatus.StartPending => SvcStatus.StartPending,
                ServiceControllerStatus.StopPending => SvcStatus.StopPending,
                ServiceControllerStatus.Running => SvcStatus.Running,
                _ => SvcStatus.Other,
            };
            return new ServiceStatusInfo(sc.ServiceName, status, sc.StartType.ToString());
        }
        catch (InvalidOperationException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: 1060 })
        {
            return null;   // ERROR_SERVICE_DOES_NOT_EXIST
        }
    }

    public void Stop(string name, TimeSpan timeout)
    {
        using var sc = new ServiceController(name);
        if (sc.Status is ServiceControllerStatus.Stopped) return;
        if (sc.Status is not ServiceControllerStatus.StopPending) sc.Stop();
        sc.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
    }

    public void SetStartTypeManual(string name)
    {
        using var scm = NativeMethods.OpenSCManager(null, null, NativeMethods.SC_MANAGER_CONNECT);
        if (scm.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError(), "OpenSCManager failed");
        using var svc = NativeMethods.OpenService(scm, name, NativeMethods.SERVICE_CHANGE_CONFIG);
        if (svc.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError(), $"OpenService({name}) failed");
        if (!NativeMethods.ChangeServiceConfig(svc, NativeMethods.SERVICE_NO_CHANGE, NativeMethods.SERVICE_DEMAND_START,
                NativeMethods.SERVICE_NO_CHANGE, null, null, IntPtr.Zero, null, null, null, null))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"ChangeServiceConfig({name}) failed");
    }

    public void Start(string name, TimeSpan timeout)
    {
        using var sc = new ServiceController(name);
        if (sc.Status is ServiceControllerStatus.Running) return;
        if (sc.Status is not ServiceControllerStatus.StartPending) sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, timeout);
    }
}
