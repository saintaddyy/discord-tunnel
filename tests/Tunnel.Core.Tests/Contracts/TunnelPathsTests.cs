using System.Text.Json;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Tests.Contracts;

public class TunnelPathsTests
{
    [Fact]
    public void VersionDir_UnderZapret() =>
        Assert.Equal(@"C:\PD\Tunnel\zapret\1.10.4", new TunnelPaths(@"C:\PD\Tunnel").VersionDir("1.10.4"));

    [Theory, InlineData(".."), InlineData(@"..\x"), InlineData("a/b"), InlineData(""), InlineData("1.0 beta")]
    public void VersionDir_RejectsUnsafe(string v) =>
        Assert.Throws<ArgumentException>(() => new TunnelPaths(@"C:\PD\Tunnel").VersionDir(v));

    [Fact]
    public void LoaderPath_UnderLocalAppData() =>
        Assert.Equal(@"C:\Users\Андрей\AppData\Local\Tunnel\mod\loader.js", TunnelPaths.User.LoaderPath(@"C:\Users\Андрей\AppData\Local"));

    [Fact]
    public void Json_EnumsAreCamelCaseStrings() =>
        Assert.Equal("\"noRoute\"", JsonSerializer.Serialize(VoiceState.NoRoute, TunnelJson.Options));
}
