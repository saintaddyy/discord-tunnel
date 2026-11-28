using Tunnel.App.SystemActions;

namespace Tunnel.App.Tests.Packaging;

/// <summary>
/// The payload embedded by build/package.ps1 (M12 Task 3). Needs <c>-p:TunnelPayloadDir=&lt;abs artifacts\payload&gt;</c>, so it is
/// excluded by the default filter; package.ps1 runs it as its last step.
/// </summary>
[Trait("Category", "Package")]
public class PayloadTests
{
    private static readonly System.Reflection.Assembly AppAssembly = typeof(Tunnel.App.App).Assembly;

    [Fact]
    public void AllFourPayloadResources_ArePresent()
    {
        var names = AppAssembly.GetManifestResourceNames();
        Assert.Contains(EmbeddedPayload.ServiceExeName, names);
        Assert.Contains(EmbeddedPayload.ZapretZipName, names);
        Assert.Contains(EmbeddedPayload.ZapretVersionName, names);
        Assert.Contains(EmbeddedPayload.ModZipName, names);
        Assert.True(new EmbeddedPayload(AppAssembly).IsComplete);
    }

    [Fact]
    public void ZapretVersion_Is1_10_4() => Assert.Equal("1.10.4", new EmbeddedPayload(AppAssembly).ZapretVersion);

    [Fact]
    public void ServiceExe_StartsWithMZ_AndIsOver10MB()
    {
        using var s = new EmbeddedPayload(AppAssembly).ServiceExe();
        Assert.True(s.Length > 10_000_000, $"TunnelService.exe payload is only {s.Length} bytes");
        var head = new byte[2];
        Assert.Equal(2, s.Read(head, 0, 2));
        Assert.Equal((byte)'M', head[0]);
        Assert.Equal((byte)'Z', head[1]);
    }

    [Fact]
    public void Zips_AreReadable_AndModHasLoaderAtRoot()
    {
        var p = new EmbeddedPayload(AppAssembly);
        using (var mod = new System.IO.Compression.ZipArchive(p.ModZip()))
            Assert.NotNull(mod.GetEntry("loader.js"));
        using (var zapret = new System.IO.Compression.ZipArchive(p.ZapretZip()))
            Assert.Contains(zapret.Entries, e => e.FullName.EndsWith("bin/winws.exe", StringComparison.Ordinal));
    }
}
