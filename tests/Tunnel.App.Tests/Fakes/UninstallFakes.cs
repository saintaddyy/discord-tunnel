using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Zapret;
using Tunnel.Platform.Services;

namespace Tunnel.App.Tests.Fakes;

/// <summary>Only the WinDivert driver service is "installed" here; nothing real is queried or stopped.</summary>
public sealed class FakeServiceControl(Journal j) : IServiceControl
{
    public bool WinDivertRunning { get; set; } = true;

    public ServiceStatusInfo? Query(string name) =>
        name == TunnelConstants.WinDivertServiceName && WinDivertRunning ? new ServiceStatusInfo(name, SvcStatus.Running, "Manual") : null;

    public void Stop(string name, TimeSpan timeout)
    {
        j.Add("windivert:stop");
        WinDivertRunning = false;
    }

    public void SetStartTypeManual(string name) => throw new InvalidOperationException("not expected");

    public void Start(string name, TimeSpan timeout) => throw new InvalidOperationException("not expected");
}

public sealed class FakeConflictScanner : IConflictScanner
{
    public List<ConflictInfo> Found { get; } = [];

    public IReadOnlyList<ConflictInfo> Scan() => Found.ToList();

    public Task<bool> StopAsync(string conflictId) => Task.FromResult(false);
}

public sealed class FakeTcp(Journal j) : ITcpTimestamps
{
    public TcpTimestampsMode? Value { get; set; } = TcpTimestampsMode.Enabled;
    public List<TcpTimestampsMode> Sets { get; } = [];

    public TcpTimestampsMode? Get() => Value;

    public void Set(TcpTimestampsMode mode)
    {
        j.Add("tcp:set");
        Sets.Add(mode);
        Value = mode;
    }
}
