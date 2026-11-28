using Tunnel.Core.Abstractions;
using Tunnel.Core.Strategies;

namespace Tunnel.Core.Tests.Strategies;

public class StrategyCatalogFixtureTests
{
    static string FixtureDir(string folder) => Path.GetFullPath($"fixtures/zapret/{folder}");

    [Theory, InlineData("1.10.4", "winws.exe"), InlineData("zapret2-main", "winws2.exe")]
    public void Fixture_AllStrategiesSupported_ExceptAlt5(string folder, string exe)
    {
        var dir = FixtureDir(folder);
        var all = new StrategyCatalog().Load(dir, new(false));
        Assert.Equal(22, all.Count);                                       // count recorded in SOURCES.md
        var alt5 = Assert.Single(all, s => !s.Supported);                  // spec 7.1: catch-all TCP profile matches no rule
        Assert.Equal("general (ALT5)", alt5.Id);
        Assert.Contains("unknown profile", alt5.UnsupportedReason);
        Assert.Null(alt5.Launch);
        var list = all.Where(s => s.Supported).ToList();
        Assert.All(list, s =>
        {
            Assert.True(s.Supported, $"{s.Id}: {s.UnsupportedReason}");
            Assert.Null(s.UnsupportedReason);
            Assert.Equal(s.Id + ".bat", s.FileName);
            Assert.EndsWith(@"\bin\" + exe, s.Launch!.ExePath);
            Assert.Equal(Path.Combine(dir, "bin"), s.Launch.WorkingDirectory);
            Assert.DoesNotContain(s.Launch.Arguments, a => a.Contains('%') || a.Contains("list-google") || a.Contains("ipset-all") || a.Contains("list-general"));
            Assert.Single(s.Launch.Arguments, a => a.StartsWith("--filter-l7=") && a.Contains("discord"));
            Assert.Contains(s.Launch.Arguments, a => a.EndsWith(@"\lists\tunnel-discord.txt"));
        });
    }

    [Fact] public void Fixture_FakeTlsAuto_PassesBangLiteral()
    {
        var s = Assert.Single(new StrategyCatalog().Load(FixtureDir("1.10.4"), new(false)), s => s.Id == "general (FAKE TLS AUTO)");
        Assert.True(s.Supported, s.UnsupportedReason);
        Assert.Contains("--dpi-desync-fake-tls=!", s.Launch!.Arguments);
        Assert.DoesNotContain(s.Launch.Arguments, a => a.Contains('^'));
    }

    [Fact] public void Fixture_Zapret2_KeepsLuaInitInsideVersionFolder()
    {
        var dir = FixtureDir("zapret2-main");
        var s = Assert.Single(new StrategyCatalog().Load(dir, new(false)), s => s.Id == "general");
        Assert.Contains("--lua-init=@" + Path.Combine(dir, "lua", "zapret-lib.lua"), s.Launch!.Arguments);
    }

    [Theory]
    [InlineData("--dpi-desync-repeats=%FOO%", "FOO")]
    [InlineData("--new --filter-tcp=9999 --dpi-desync=fake", "unknown profile")]
    [InlineData(@"--hostlist=""%LISTS%..\..\x.txt""", "outside")]
    public void AlteredFixture_IsUnsupported(string appendToStartLine, string reasonFragment)
    {
        using var temp = new TempCopy();
        var text = temp.ReadGeneral();
        var lines = text.Split('\n').ToList();
        var last = lines.FindLastIndex(l => l.TrimStart().StartsWith("--", StringComparison.Ordinal));
        lines[last] = lines[last].TrimEnd('\r') + " " + appendToStartLine;
        temp.WriteGeneral(string.Join('\n', lines));
        var s = Assert.Single(new StrategyCatalog().Load(temp.Dir, new(false)));
        Assert.False(s.Supported);
        Assert.Null(s.Launch);
        Assert.Contains(reasonFragment, s.UnsupportedReason);
    }

    [Fact] public void AlteredFixture_SecondStartLine_IsUnsupported()
    {
        using var temp = new TempCopy();
        temp.WriteGeneral(temp.ReadGeneral() + "\r\nstart \"\" /min \"%BIN%winws.exe\" --wf-tcp=1");
        var s = Assert.Single(new StrategyCatalog().Load(temp.Dir, new(false)));
        Assert.False(s.Supported);
        Assert.Contains("second start", s.UnsupportedReason);
    }

    [Fact] public void FileWithoutStartLine_IsOmitted()
    {
        using var temp = new TempCopy();
        File.WriteAllText(Path.Combine(temp.Dir, "helper.bat"), "@echo off\r\necho hi\r\n");
        Assert.Equal(["general"], new StrategyCatalog().Load(temp.Dir, new(false)).Select(s => s.Id));
    }

    [Fact] public void ServiceBat_IsNotAStrategy() =>
        Assert.DoesNotContain(new StrategyCatalog().Load(FixtureDir("1.10.4"), new(false)), s => s.Id == "service");

    [Fact] public void Order_IsNatural()
    {
        var ids = new StrategyCatalog().Load(FixtureDir("1.10.4"), new(false)).Select(s => s.Id).ToList();
        Assert.Equal("general", ids[0]);
        Assert.Equal("general (ALT)", ids[1]);
        Assert.True(ids.IndexOf("general (ALT2)") < ids.IndexOf("general (ALT10)"));
    }

    [Fact] public void NaturalComparer_Basics()
    {
        var c = NaturalStringComparer.OrdinalIgnoreCase;
        Assert.True(c.Compare("a2", "a10") < 0);
        Assert.True(c.Compare("A10", "a9") > 0);
        Assert.Equal(0, c.Compare("ALT", "alt"));
        Assert.True(c.Compare("x", "x (ALT)") < 0);
    }

    [Fact] public void MissingFolder_Throws() =>
        Assert.ThrowsAny<IOException>(() => new StrategyCatalog().Load(Path.Combine(Path.GetTempPath(), "Tunnel-test-" + Guid.NewGuid()), new(false)));

    private sealed class TempCopy : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "Tunnel-test-" + Guid.NewGuid());
        private string General => Path.Combine(Dir, "general.bat");

        public TempCopy()
        {
            Directory.CreateDirectory(Dir);
            File.Copy(Path.Combine(FixtureDir("1.10.4"), "general.bat"), General);
        }

        public string ReadGeneral() => File.ReadAllText(General);
        public void WriteGeneral(string text) => File.WriteAllText(General, text);
        public void Dispose() => Directory.Delete(Dir, true);
    }
}
