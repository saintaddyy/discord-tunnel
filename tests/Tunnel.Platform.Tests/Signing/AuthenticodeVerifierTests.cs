using Tunnel.Platform.Signing;

namespace Tunnel.Platform.Tests.Signing;

public sealed class AuthenticodeVerifierTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("tunnel-sign-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private string Tmp(string name) => Path.Combine(dir, name);

    private static string SignedExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");

    [Fact]
    public void SignedMicrosoftBinary_Valid() => Assert.True(new AuthenticodeVerifier().IsValid(SignedExe));

    [Fact]
    public void TamperedCopy_Invalid()
    {
        var p = Tmp("t.exe");
        var b = File.ReadAllBytes(SignedExe);
        b[b.Length / 2] ^= 0xFF;
        File.WriteAllBytes(p, b);
        Assert.False(new AuthenticodeVerifier().IsValid(p));
    }

    [Fact]
    public void UntamperedCopy_Valid()
    {
        var p = Tmp("copy.exe");
        File.Copy(SignedExe, p);
        Assert.True(new AuthenticodeVerifier().IsValid(p));
    }

    [Fact]
    public void TextFile_Invalid()
    {
        var p = Tmp("x.sys");
        File.WriteAllText(p, "hi");
        Assert.False(new AuthenticodeVerifier().IsValid(p));
    }

    [Fact]
    public void MissingFile_Invalid() => Assert.False(new AuthenticodeVerifier().IsValid(Tmp("missing.sys")));
}
