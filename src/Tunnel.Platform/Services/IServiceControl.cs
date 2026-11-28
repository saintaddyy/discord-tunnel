namespace Tunnel.Platform.Services;

public enum SvcStatus { Stopped, StartPending, StopPending, Running, Other }

public sealed record ServiceStatusInfo(string Name, SvcStatus Status, string StartType);

/// <summary>Windows service control behind an interface so logic is tested with fakes (never real services in tests).</summary>
public interface IServiceControl
{
    /// <summary>Null if the service is not installed.</summary>
    ServiceStatusInfo? Query(string name);

    void Stop(string name, TimeSpan timeout);

    /// <summary>ChangeServiceConfigW with SERVICE_DEMAND_START.</summary>
    void SetStartTypeManual(string name);

    void Start(string name, TimeSpan timeout);
}
