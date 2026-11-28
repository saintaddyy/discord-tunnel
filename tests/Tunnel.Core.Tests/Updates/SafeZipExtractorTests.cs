using System.IO.Compression;
using Tunnel.Core.Updates;

namespace Tunnel.Core.Tests.Updates;

public sealed class SafeZipExtractorTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("tunnel-zip-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private string Target => Path.Combine(dir, "out", "1.0");

    internal static void BuildZip(string zipPath, params (string Name, byte[] Data)[] entries)
    {
        using var fs = File.Create(zipPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            var e = zip.CreateEntry(name);
            if (name.EndsWith('/'))
                continue;
            using var s = e.Open();
            s.Write(data);
        }
    }

    private string Zip(params (string Name, byte[] Data)[] entries)
    {
        var p = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".zip");
        BuildZip(p, entries);
        return p;
    }

    private static byte[] B(string s) => System.Text.Encoding.UTF8.GetBytes(s);

    private void AssertNothingLeft()
    {
        Assert.False(Directory.Exists(Target));
        Assert.False(Directory.Exists(Target + ".partial"));
    }

    [Fact]
    public void Extracts_NormalLayout()
    {
        var z = Zip(("bin/winws.exe", B("exe")), ("lists/list-general.txt", B("discord.com")), ("general.bat", B("bat")));
        SafeZipExtractor.Extract(z, Target);
        Assert.Equal("exe", File.ReadAllText(Path.Combine(Target, "bin", "winws.exe")));
        Assert.Equal("discord.com", File.ReadAllText(Path.Combine(Target, "lists", "list-general.txt")));
        Assert.True(File.Exists(Path.Combine(Target, "general.bat")));
        Assert.False(Directory.Exists(Target + ".partial"));
    }

    [Fact]
    public void StripsSingleTopFolder()
    {
        var z = Zip(("zapret-1.0/", []), ("zapret-1.0/bin/winws.exe", B("exe")), ("zapret-1.0/general.bat", B("bat")));
        SafeZipExtractor.Extract(z, Target);
        Assert.True(File.Exists(Path.Combine(Target, "bin", "winws.exe")));
        Assert.True(File.Exists(Path.Combine(Target, "general.bat")));
        Assert.False(Directory.Exists(Path.Combine(Target, "zapret-1.0")));
    }

    [Fact]
    public void KeepsTopFolder_WhenNotShared()
    {
        SafeZipExtractor.Extract(Zip(("a/x.txt", B("x")), ("b.txt", B("b"))), Target);
        Assert.True(File.Exists(Path.Combine(Target, "a", "x.txt")));
        Assert.True(File.Exists(Path.Combine(Target, "b.txt")));
    }

    [Theory]
    [InlineData("bin/CON")]
    [InlineData("bin./x.txt")]
    [InlineData("x.txt ")]
    [InlineData("a|b.txt")]
    public void Rejects_WindowsAliasingNames(string name)
    {
        var z = Zip(("good.txt", B("g")), (name, B("evil")));
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(z, Target));
        AssertNothingLeft();
    }

    [Fact]
    public void Rejects_CaseOnlyDuplicate()
    {
        var z = Zip(("bin/a.txt", B("1")), ("BIN/A.txt", B("2")), ("c.txt", B("c")));
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(z, Target));
        AssertNothingLeft();
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("ok/../../evil.txt")]
    [InlineData("..\\evil.txt")]
    public void Rejects_DotDot(string name)
    {
        var z = Zip(("good.txt", B("g")), (name, B("evil")));
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(z, Target));
        AssertNothingLeft();
        Assert.False(File.Exists(Path.Combine(dir, "out", "evil.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "evil.txt")));
    }

    [Theory]
    [InlineData("C:/evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("\\evil.txt")]
    [InlineData("//server/share/evil.txt")]
    public void Rejects_Absolute(string name)
    {
        var z = Zip(("good.txt", B("g")), (name, B("evil")));
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(z, Target));
        AssertNothingLeft();
    }

    [Fact]
    public void Rejects_Ads()
    {
        var z = Zip(("bin/winws.exe", B("exe")), ("bin/winws.exe:evil", B("ads")));
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(z, Target));
        AssertNothingLeft();
    }

    [Fact]
    public void Rejects_TooManyEntries()
    {
        var z = Zip(("a.txt", B("a")), ("b.txt", B("b")), ("c.txt", B("c")), ("d.txt", B("d")));
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(z, Target, maxEntries: 3));
        AssertNothingLeft();
    }

    [Fact]
    public void Rejects_ZipBomb()
    {
        var z = Zip(("big.bin", new byte[2000]));
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(z, Target, maxTotalBytes: 1000));
        AssertNothingLeft();
    }

    [Fact]
    public void Failure_LeavesNoPartialFolder()
    {
        // the bad entry comes after good ones, so some files were already written to .partial
        var z = Zip(("a.txt", B("a")), ("dir/b.txt", B("b")), ("dir/../../x.txt", B("x")));
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(z, Target));
        AssertNothingLeft();
    }

    [Fact]
    public void Failure_CorruptZip_LeavesNothing()
    {
        var p = Path.Combine(dir, "bad.zip");
        File.WriteAllText(p, "not a zip");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(p, Target));
        AssertNothingLeft();
    }

    [Fact]
    public void Rejects_ExistingTarget()
    {
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "keep.txt"), "k");
        var z = Zip(("a.txt", B("a")));
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.Extract(z, Target));
        Assert.True(File.Exists(Path.Combine(Target, "keep.txt")));
        Assert.False(Directory.Exists(Target + ".partial"));
    }

    [Fact]
    public void StalePartial_IsReplaced()
    {
        Directory.CreateDirectory(Target + ".partial");
        File.WriteAllText(Path.Combine(Target + ".partial", "stale.txt"), "s");
        SafeZipExtractor.Extract(Zip(("a.txt", B("a")), ("b.txt", B("b"))), Target);
        Assert.False(File.Exists(Path.Combine(Target, "stale.txt")));
        Assert.True(File.Exists(Path.Combine(Target, "a.txt")));
    }
}
