using Tunnel.Contracts.Config;
using Tunnel.Platform.Zapret;

namespace Tunnel.Platform.Tests.Zapret;

public sealed class TcpTimestampsReadTests
{
    [Theory]
    [InlineData(TcpTimestampsMode.Allowed, "timestamps=default")]
    [InlineData(TcpTimestampsMode.Enabled, "timestamps=enabled")]
    [InlineData(TcpTimestampsMode.Disabled, "timestamps=disabled")]
    public void NetshArgs(TcpTimestampsMode mode, string last) =>
        Assert.Equal(["interface", "tcp", "set", "global", last], TcpTimestamps.BuildArgs(mode));

    [Fact]
    public void NetshArgs_AllowedIsWrittenAsDefault() =>
        Assert.Equal(["interface", "tcp", "set", "global", "timestamps=default"], TcpTimestamps.BuildArgs(TcpTimestampsMode.Allowed));

    [Theory]
    [InlineData(0u, TcpTimestampsMode.Disabled)]
    [InlineData(1u, TcpTimestampsMode.Enabled)]
    [InlineData(2u, TcpTimestampsMode.Allowed)]
    [InlineData(7u, null)]
    public void MapWmiValue(uint raw, TcpTimestampsMode? expected) => Assert.Equal(expected, TcpTimestamps.Map(raw));

    [Fact]
    public void MapWmiValue_NullOrWrongType_IsNull()
    {
        Assert.Null(TcpTimestamps.Map(null));
        Assert.Null(TcpTimestamps.Map("1"));
    }

    [Fact]
    public void NetshPath_IsAbsoluteSystem32()
    {
        Assert.True(Path.IsPathFullyQualified(TcpTimestamps.NetshPath));
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "netsh.exe"), TcpTimestamps.NetshPath);
    }

    /// <summary>Read-only; never calls Set.</summary>
    [Fact, Trait("Category", "Manual")]
    public void Get_ReturnsValue() => Assert.NotNull(new TcpTimestamps().Get());
}
