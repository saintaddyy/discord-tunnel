using Tunnel.Platform.Signing;

namespace Tunnel.Platform.Tests.Signing;

public sealed class AuthenticodeVerifierTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("tunnel-sign-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private string Tmp(string name) => Path.Combine(dir, name);

    /// <summary>
    /// A Microsoft binary with an embedded Authenticode signature: <c>dotnet.exe</c> of the .NET install the tests run on. That
    /// is <c>C:\Program Files\dotnet</c> on most machines, but a user-local or CI install (<c>DOTNET_INSTALL_DIR</c>) lives
    /// elsewhere. Not a System32 binary: most of those are catalog-signed and carry no embedded signature.
    /// </summary>
    private static readonly string SignedExe = FindDotnetExe();

    private static string FindDotnetExe()
    {
        // The shared runtime is <dotnet root>\shared\Microsoft.NETCore.App\<version>\System.Private.CoreLib.dll.
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
        string?[] roots =
        [
            string.IsNullOrEmpty(runtimeDir) ? null : Path.GetFullPath(Path.Combine(runtimeDir, "..", "..", "..")),
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"),
        ];
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root))
                continue;
            var exe = Path.Combine(root, "dotnet.exe");
            if (File.Exists(exe))
                return exe;
        }
        throw new FileNotFoundException("dotnet.exe was not found next to the running .NET runtime, in DOTNET_ROOT or in Program Files.");
    }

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
