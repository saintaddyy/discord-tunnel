using Tunnel.Platform.Services;

namespace Tunnel.Platform.Tests.Services;

/// <summary>Read-only against real services: never calls Stop / Start / SetStartTypeManual.</summary>
public sealed class ServiceControlReadTests
{
    [Fact]
    public void Query_Winmgmt_IsRunning()
    {
        var info = new ServiceControl().Query("Winmgmt");
        Assert.NotNull(info);
        Assert.Equal(SvcStatus.Running, info.Status);
        Assert.Equal("Winmgmt", info.Name, ignoreCase: true);
        Assert.False(string.IsNullOrEmpty(info.StartType));
    }

    [Fact]
    public void Query_NotInstalled_IsNull() => Assert.Null(new ServiceControl().Query("TunnelNoSuchService_7f3a"));
}
