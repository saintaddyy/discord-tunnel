using System.Runtime.InteropServices;
using System.ServiceProcess;
using Tunnel.Contracts;
using static Tunnel.App.SystemActions.ScmNative;

namespace Tunnel.App.SystemActions;

/// <summary>
/// Registers <c>TunnelService</c> through the Service Control Manager API (advapi32) directly; <see cref="ServiceController"/>
/// starts and stops it. No <c>sc.exe</c>: a real install failed at "sc create" with no service created and its output lost.
/// The likely reason, not seen in a real run: the display name was "Tunnel", the key name of Windows' own tunnel.sys driver,
/// which CreateService refuses with ERROR_DUPLICATE_SERVICE_NAME (see <see cref="TunnelConstants.ServiceDisplayName"/>).
/// Every failure is a <see cref="System.ComponentModel.Win32Exception"/> whose message names the step.
/// </summary>
public sealed class ServiceInstaller : IServiceInstaller
{
    private static readonly TimeSpan StateTimeout = TimeSpan.FromSeconds(30);

    public const string Description = "Tunnel: keeps Discord reachable (zapret DPI bypass, only while Discord runs).";

    /// <summary>Failure counter reset after one day without a failure.</summary>
    public const uint ResetPeriodSeconds = 86400;

    /// <summary>Restart after 5 s, 5 s, then 60 s for every later failure.</summary>
    internal static ScAction[] RestartActions() =>
    [
        new() { Type = ScActionRestart, Delay = 5000 },
        new() { Type = ScActionRestart, Delay = 5000 },
        new() { Type = ScActionRestart, Delay = 60000 },
    ];

    /// <summary>Quoted, so the path is never an unquoted-service-path problem even if the root ever contains a space.</summary>
    public static string QuotedBinaryPath(string exePath) => "\"" + exePath.Trim('"') + "\"";

    /// <summary>Works unelevated: querying a service's status needs no admin.</summary>
    public bool Exists() => Exists(TunnelConstants.ServiceName);

    internal static bool Exists(string serviceName)
    {
        using var manager = OpenManager(ScManagerConnect);
        using var service = OpenService(manager, serviceName, ServiceQueryStatus);
        if (!service.IsInvalid)
            return true;
        var error = Marshal.GetLastPInvokeError();
        return error switch
        {
            ErrorServiceDoesNotExist => false,
            ErrorAccessDenied => true,   // it is there, we just may not look at it
            _ => throw Error("OpenService(" + serviceName + ")", error),
        };
    }

    public void CreateOrUpdate(string exePath)
    {
        var binary = QuotedBinaryPath(exePath);
        using var manager = OpenManager(ScManagerConnect | ScManagerCreateService);
        using var service = CreateOrOpen(manager, binary);
        SetDescription(service);
        SetFailureActions(service);
        SetFailureActionsFlag(service);
    }

    public void Start()
    {
        using var sc = new ServiceController(TunnelConstants.ServiceName);
        if (sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
            return;
        sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, StateTimeout);
    }

    public void Stop()
    {
        using var sc = new ServiceController(TunnelConstants.ServiceName);
        if (sc.Status == ServiceControllerStatus.Stopped)
            return;
        if (sc.Status != ServiceControllerStatus.StopPending)
            sc.Stop();
        sc.WaitForStatus(ServiceControllerStatus.Stopped, StateTimeout);
    }

    /// <summary>A service that is gone or already marked for deletion counts as deleted.</summary>
    public void Delete()
    {
        using var manager = OpenManager(ScManagerConnect);
        using var service = OpenService(manager, TunnelConstants.ServiceName, ScmNative.Delete);
        if (service.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error is ErrorServiceDoesNotExist or ErrorServiceMarkedForDelete)
                return;
            throw Error("OpenService(DELETE)", error);
        }
        if (!DeleteService(service))
        {
            var error = Marshal.GetLastPInvokeError();
            if (error is ErrorServiceDoesNotExist or ErrorServiceMarkedForDelete)
                return;
            throw Error("DeleteService", error);
        }
    }

    private static ScHandle OpenManager(uint access)
    {
        var manager = OpenSCManager(null, null, access);
        if (manager.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            manager.Dispose();
            throw Error("OpenSCManager", error);
        }
        return manager;
    }

    /// <summary>
    /// CreateService; when the service already exists (Repair), the same values are written with ChangeServiceConfig.
    /// A display name that another service or driver already uses as its name or display name (ERROR_DUPLICATE_SERVICE_NAME)
    /// is given up instead of failing the install: the service is then shown under its own name.
    /// </summary>
    private static ScHandle CreateOrOpen(ScHandle manager, string binary)
    {
        var error = TryCreate(manager, binary, TunnelConstants.ServiceDisplayName, out var service);
        if (error == ErrorDuplicateServiceName)
            error = TryCreate(manager, binary, null, out service);
        if (error == 0)
            return service!;
        if (error != ErrorServiceExists)
            throw Error("CreateService", error);

        service = OpenService(manager, TunnelConstants.ServiceName, ServiceAllAccess);
        if (service.IsInvalid)
        {
            error = Marshal.GetLastPInvokeError();
            service.Dispose();
            throw Error("OpenService", error);
        }
        error = TryChange(service, binary, TunnelConstants.ServiceDisplayName);
        if (error == ErrorDuplicateServiceName)
            error = TryChange(service, binary, null);
        if (error != 0)
        {
            service.Dispose();
            throw Error("ChangeServiceConfig", error);
        }
        return service;
    }

    /// <summary>0 and the new service's handle, or the Win32 error. A null display name means "the service name".</summary>
    private static int TryCreate(ScHandle manager, string binary, string? displayName, out ScHandle? service)
    {
        // lpServiceStartName null = LocalSystem.
        service = CreateService(manager, TunnelConstants.ServiceName, displayName, ServiceAllAccess,
            ServiceWin32OwnProcess, ServiceAutoStart, ServiceErrorNormal, binary, null, 0, null, null, null);
        if (!service.IsInvalid)
            return 0;
        var error = Marshal.GetLastPInvokeError();
        service.Dispose();
        service = null;
        return error;
    }

    /// <summary>0 or the Win32 error. A null display name leaves the current one.</summary>
    private static int TryChange(ScHandle service, string binary, string? displayName) =>
        // ChangeServiceConfig: null = "no change", so the account is named; LocalSystem takes an empty password.
        ChangeServiceConfig(service, ServiceWin32OwnProcess, ServiceAutoStart, ServiceErrorNormal, binary, null, 0, null,
            "LocalSystem", "", displayName)
            ? 0
            : Marshal.GetLastPInvokeError();

    private static void SetDescription(ScHandle service)
    {
        var info = new ServiceDescription { Description = Description };
        if (!ChangeServiceConfig2(service, ServiceConfigDescription, ref info))
            throw Error("ChangeServiceConfig2(description)", Marshal.GetLastPInvokeError());
    }

    private static void SetFailureActions(ScHandle service)
    {
        var actions = RestartActions();
        var pin = GCHandle.Alloc(actions, GCHandleType.Pinned);
        try
        {
            var info = new ServiceFailureActions
            {
                ResetPeriod = ResetPeriodSeconds,
                RebootMessage = null,
                Command = null,
                ActionCount = (uint)actions.Length,
                Actions = pin.AddrOfPinnedObject(),
            };
            if (!ChangeServiceConfig2(service, ServiceConfigFailureActions, ref info))
                throw Error("ChangeServiceConfig2(failure actions)", Marshal.GetLastPInvokeError());
        }
        finally
        {
            pin.Free();
        }
    }

    /// <summary>Recovery also when the host exits with an error code (not only on a crash).</summary>
    private static void SetFailureActionsFlag(ScHandle service)
    {
        var info = new ServiceFailureActionsFlag { FailureActionsOnNonCrashFailures = 1 };
        if (!ChangeServiceConfig2(service, ServiceConfigFailureActionsFlag, ref info))
            throw Error("ChangeServiceConfig2(failure flag)", Marshal.GetLastPInvokeError());
    }
}
