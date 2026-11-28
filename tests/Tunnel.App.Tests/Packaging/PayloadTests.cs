using System.IO;
using System.Text.Json;
using Tunnel.App.SystemActions;

namespace Tunnel.App.Tests.Packaging;

/// <summary>
/// The payload embedded by build/package.ps1 (M12 Task 3). Needs <c>-p:TunnelPayloadDir=&lt;abs artifacts\payload&gt;</c>, so it is
/// excluded by the default filter; package.ps1 runs it as its last step. Since 1.0.1 the zapret zip is not embedded: only its
/// pinned version and SHA-256 are (the installer downloads it from flowseal's release).
/// </summary>
[Trait("Category", "Package")]
public class PayloadTests
{
    private static readonly System.Reflection.Assembly AppAssembly = typeof(Tunnel.App.App).Assembly;

    [Fact]
    public void ExactlyTheFourPayloadResources_ArePresent_NoZapretZip()
    {
        var names = AppAssembly.GetManifestResourceNames().Where(n => n.StartsWith("payload/", StringComparison.Ordinal)).Order(StringComparer.Ordinal);
        Assert.Equal(EmbeddedPayload.AllNames.Order(StringComparer.Ordinal), names);
        Assert.DoesNotContain("payload/zapret.zip", AppAssembly.GetManifestResourceNames());
        Assert.True(new EmbeddedPayload(AppAssembly).IsComplete);
    }

    [Fact]
    public void ZapretVersion_IsThePinnedOne() =>
        Assert.Equal(File.ReadAllText(Path.Combine(RepoRoot(), "build", "zapret.version")).Trim(), new EmbeddedPayload(AppAssembly).ZapretVersion);

    [Fact]
    public void ZapretSha256_IsTheApprovedHashOfThePinnedVersion()
    {
        var p = new EmbeddedPayload(AppAssembly);
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "approved-versions.json")));
        var approved = doc.RootElement.GetProperty("versions").EnumerateArray()
            .Single(v => v.GetProperty("version").GetString() == p.ZapretVersion).GetProperty("sha256").GetString();
        Assert.Equal(approved!.ToLowerInvariant(), p.ZapretSha256);
    }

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
    public void ModZip_IsReadable_AndHasLoaderAtRoot()
    {
        using var mod = new System.IO.Compression.ZipArchive(new EmbeddedPayload(AppAssembly).ModZip());
        Assert.NotNull(mod.GetEntry("loader.js"));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "approved-versions.json")) && File.Exists(Path.Combine(dir.FullName, "Tunnel.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }
}
