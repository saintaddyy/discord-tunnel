using System.Diagnostics;
using System.Text;
using Tunnel.Platform.Zapret;

namespace Tunnel.Platform.Tests.Zapret;

public sealed class LeftoverAndListsTests : IDisposable
{
    private readonly string tmp = Path.Combine(Path.GetTempPath(), "tunnel-m2-" + Guid.NewGuid().ToString("N"));
    private readonly List<Process> _started = [];

    public LeftoverAndListsTests() => Directory.CreateDirectory(tmp);

    public void Dispose()
    {
        foreach (var p in _started)
        {
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); } } catch (InvalidOperationException) { }
            p.Dispose();
        }
        try { Directory.Delete(tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private Process StartPingCopy(string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), target);
        var p = Process.Start(new ProcessStartInfo(target) { ArgumentList = { "-n", "30", "127.0.0.1" }, CreateNoWindow = true, UseShellExecute = false })!;
        _started.Add(p);
        return p;
    }

    [Fact]
    public void KillUnder_KillsOnlyInsideFolder()
    {
        var inside = StartPingCopy(Path.Combine(tmp, "zapret", "1.0", "bin", "winws.exe"));
        var outside = StartPingCopy(Path.Combine(tmp, "other", "winws.exe"));
        var prefixTwin = StartPingCopy(Path.Combine(tmp, "zapret-other", "winws2.exe"));   // shares the text prefix only
        Assert.Equal(1, LeftoverKiller.KillUnder(Path.Combine(tmp, "zapret")));
        Assert.True(inside.WaitForExit(3000));
        Assert.False(outside.HasExited);
        Assert.False(prefixTwin.HasExited);
    }

    [Fact]
    public void KillUnder_KillsWinws2Too()
    {
        var p = StartPingCopy(Path.Combine(tmp, "zapret", "2.0", "bin", "winws2.exe"));
        Assert.Equal(1, LeftoverKiller.KillUnder(Path.Combine(tmp, "zapret") + "\\"));
        Assert.True(p.WaitForExit(3000));
    }

    [Fact]
    public void UserLists_CreatesMissing_KeepsExisting()
    {
        Directory.CreateDirectory(Path.Combine(tmp, "lists"));
        File.WriteAllText(Path.Combine(tmp, "lists", "list-general-user.txt"), "mine.example");
        UserLists.Ensure(tmp);
        Assert.Equal("mine.example", File.ReadAllText(Path.Combine(tmp, "lists", "list-general-user.txt")));
        Assert.True(new FileInfo(Path.Combine(tmp, "lists", "ipset-exclude-user.txt")).Length > 0);
        Assert.True(File.Exists(Path.Combine(tmp, "lists", "list-exclude-user.txt")));
    }

    [Fact]
    public void UserLists_ExactFlowsealContent_AsciiCrlfNoBom()
    {
        UserLists.Ensure(tmp);
        Assert.Equal(Encoding.ASCII.GetBytes("203.0.113.113/32\r\n"), File.ReadAllBytes(Path.Combine(tmp, "lists", "ipset-exclude-user.txt")));
        Assert.Equal(Encoding.ASCII.GetBytes("# Never leave this file empty\r\ndomain.example.abc\r\n"), File.ReadAllBytes(Path.Combine(tmp, "lists", "list-general-user.txt")));
        Assert.Equal(Encoding.ASCII.GetBytes("domain.example.abc\r\n"), File.ReadAllBytes(Path.Combine(tmp, "lists", "list-exclude-user.txt")));
    }
}
