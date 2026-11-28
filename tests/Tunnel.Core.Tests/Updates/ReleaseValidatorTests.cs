using Tunnel.Core.Updates;

namespace Tunnel.Core.Tests.Updates;

public sealed class ReleaseValidatorTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("tunnel-validate-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public void AllGood_Ok()
    {
        ReleaseTree.Write(dir);
        var verifier = new FakeVerifier(true);
        var catalog = new FakeCatalog(true);

        var r = ReleaseValidator.Validate(dir, catalog, verifier);

        Assert.True(r.Ok);
        Assert.False(r.NeedsNewerTunnel);
        Assert.Null(r.Error);
        Assert.Equal(Path.Combine(dir, "bin", "WinDivert64.sys"), Assert.Single(verifier.Checked));
        Assert.Equal(dir, Assert.Single(catalog.LoadedDirs));
    }

    [Theory]
    [InlineData("bin/WinDivert64.sys")]
    [InlineData("bin/WinDivert.dll")]
    [InlineData("lists/list-general.txt")]
    public void MissingDriver_Error(string missing)
    {
        ReleaseTree.Write(dir, missing);
        var r = ReleaseValidator.Validate(dir, new FakeCatalog(true), new FakeVerifier(true));
        Assert.False(r.Ok);
        Assert.False(r.NeedsNewerTunnel);
        Assert.NotNull(r.Error);
    }

    [Fact]
    public void BadSignature_Error()
    {
        ReleaseTree.Write(dir);
        var r = ReleaseValidator.Validate(dir, new FakeCatalog(true), new FakeVerifier(false));
        Assert.False(r.Ok);
        Assert.False(r.NeedsNewerTunnel);
        Assert.Contains("signature", r.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoSupportedStrategy_NeedsNewerTunnel()
    {
        ReleaseTree.Write(dir);
        var r = ReleaseValidator.Validate(dir, new FakeCatalog(false), new FakeVerifier(true));
        Assert.False(r.Ok);
        Assert.True(r.NeedsNewerTunnel);
    }

    [Fact]
    public void NoWinwsExe_Error()
    {
        ReleaseTree.Write(dir, "bin/winws.exe");
        var r = ReleaseValidator.Validate(dir, new FakeCatalog(true), new FakeVerifier(true));
        Assert.False(r.Ok);
        Assert.False(r.NeedsNewerTunnel);
    }

    [Fact]
    public void Winws2Exe_Accepted()
    {
        ReleaseTree.Write(dir, "bin/winws.exe");
        File.WriteAllText(Path.Combine(dir, "bin", "winws2.exe"), "x");
        Assert.True(ReleaseValidator.Validate(dir, new FakeCatalog(true), new FakeVerifier(true)).Ok);
    }

    [Fact]
    public void CatalogThrows_Error()
    {
        ReleaseTree.Write(dir);
        var r = ReleaseValidator.Validate(dir, new ThrowingCatalog(), new FakeVerifier(true));
        Assert.False(r.Ok);
        Assert.NotNull(r.Error);
    }

    private sealed class ThrowingCatalog : Tunnel.Core.Abstractions.IStrategyCatalog
    {
        public IReadOnlyList<Tunnel.Core.Abstractions.StrategyInfo> Load(string versionDir, Tunnel.Core.Abstractions.HostlistOptions options) =>
            throw new IOException("boom");
    }
}
