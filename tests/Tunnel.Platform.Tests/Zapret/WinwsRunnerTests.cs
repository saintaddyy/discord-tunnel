using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Tunnel.Core.Abstractions;
using Tunnel.Platform.Zapret;

namespace Tunnel.Platform.Tests.Zapret;

public sealed class WinwsRunnerTests : IDisposable
{
    private static readonly string Ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
    private static readonly string Findstr = Path.Combine(Environment.SystemDirectory, "findstr.exe");

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "tunnel-m2-" + Guid.NewGuid().ToString("N"));

    /// <summary>Builds <c>&lt;tmp&gt;\zapret\1.0\bin\winws.exe</c> (copy of <paramref name="exeSource"/>) plus empty WinDivert files.</summary>
    private (WinwsLaunch Launch, string Bin) FakeZapret(string exeSource, params string[] args)
    {
        var bin = Path.Combine(_tmp, "zapret", "1.0", "bin");
        Directory.CreateDirectory(bin);
        File.Copy(exeSource, Path.Combine(bin, "winws.exe"));
        File.WriteAllBytes(Path.Combine(bin, "WinDivert.dll"), []);
        File.WriteAllBytes(Path.Combine(bin, "WinDivert64.sys"), []);
        return (new WinwsLaunch(Path.Combine(bin, "winws.exe"), args, bin), bin);
    }

    public void Dispose()
    {
        for (var i = 0; i < 10; i++)
        {
            try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, true); return; }
            catch (IOException) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) { Thread.Sleep(200); }
        }
    }

    [Fact]
    public async Task Start_LongRunning_IsRunning_ThenStop()
    {
        var (launch, _) = FakeZapret(Ping, "-n", "30", "127.0.0.1");
        using var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance, TimeSpan.FromMilliseconds(500));
        Assert.True((await r.StartAsync(launch, default)).Ok);
        Assert.True(r.IsRunning);
        await r.StopAsync();
        Assert.False(r.IsRunning);
    }

    [Fact]
    public async Task Start_MissingDriver_ReportsFilesMissing()
    {
        var (launch, bin) = FakeZapret(Ping);
        File.Delete(Path.Combine(bin, "WinDivert64.sys"));
        using var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance);
        var res = await r.StartAsync(launch, default);
        Assert.False(res.Ok);
        Assert.Equal(StartFailure.FilesMissing, res.Failure);
        Assert.Contains("WinDivert64.sys", res.Detail);
        Assert.False(r.IsRunning);
    }

    [Fact]
    public async Task Start_MissingExe_ReportsFilesMissing()
    {
        var (launch, bin) = FakeZapret(Ping);
        File.Delete(Path.Combine(bin, "winws.exe"));
        using var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance);
        var res = await r.StartAsync(launch, default);
        Assert.Equal(StartFailure.FilesMissing, res.Failure);
        Assert.Contains("winws.exe", res.Detail);
    }

    [Fact]
    public async Task Start_MissingReferencedFiles_ReportsThemAll()
    {
        var (launch, bin) = FakeZapret(Ping);
        var version = Path.GetDirectoryName(bin)!;
        var outside = Path.Combine(_tmp, "elsewhere", "not-checked.txt");
        launch = launch with
        {
            Arguments =
            [
                "--hostlist=" + Path.Combine(version, "lists", "list-general.txt"),
                "--dpi-desync-fake-quic=" + Path.Combine(bin, "quic_initial_www_google_com.bin"),
                "--lua-init=@" + Path.Combine(version, "lua", "init.lua"),
                "--hostlist-exclude=" + outside,
                "--wf-tcp=80,443",
            ],
        };
        using var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance);
        var res = await r.StartAsync(launch, default);
        Assert.Equal(StartFailure.FilesMissing, res.Failure);
        Assert.Equal("list-general.txt, quic_initial_www_google_com.bin, init.lua", res.Detail);
    }

    [Fact]
    public async Task Start_ExitsImmediately_ReportsExitedEarly()
    {
        var (launch, _) = FakeZapret(Findstr);   // no args → exits with code 2
        using var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance, TimeSpan.FromSeconds(2));
        var res = await r.StartAsync(launch, default);
        Assert.Equal(StartFailure.ExitedEarly, res.Failure);
        Assert.StartsWith("exit code 2", res.Detail);
        Assert.False(r.IsRunning);
    }

    [Fact]
    public async Task UnexpectedExit_RaisesExited()
    {
        var (launch, _) = FakeZapret(Ping, "-n", "3", "127.0.0.1");
        using var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance, TimeSpan.FromMilliseconds(300));
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        r.Exited += code => exited.TrySetResult(code);
        Assert.True((await r.StartAsync(launch, default)).Ok);
        var done = await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(8)));
        Assert.Same(exited.Task, done);
        Assert.Equal(0, await exited.Task);
        Assert.False(r.IsRunning);
    }

    [Fact]
    public async Task Output_IsKept_AndLastStderrLineInDetail()
    {
        // A renamed PING/findstr prints nothing (their MUI resources are not found next to the copy); cmd's echo does.
        var (launch, _) = FakeZapret(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c", "echo out-line& echo err-line 1>&2& exit 3");
        using var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance, TimeSpan.FromSeconds(2));
        var res = await r.StartAsync(launch, default);
        Assert.Equal(StartFailure.ExitedEarly, res.Failure);
        Assert.Equal("exit code 3: err-line", res.Detail);
        Assert.Contains("out-line", r.RecentOutput);
    }

    [Fact]
    public async Task Stop_DoesNotRaiseExited()
    {
        var (launch, _) = FakeZapret(Ping, "-n", "30", "127.0.0.1");
        using var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance, TimeSpan.FromMilliseconds(300));
        var raised = false;
        r.Exited += _ => raised = true;
        Assert.True((await r.StartAsync(launch, default)).Ok);
        await r.StopAsync();
        await Task.Delay(500);
        Assert.False(raised);
    }

    [Fact]
    public async Task Start_WhileRunning_StopsPreviousFirst()
    {
        var (launch, _) = FakeZapret(Ping, "-n", "30", "127.0.0.1");
        using var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance, TimeSpan.FromMilliseconds(300));
        Assert.True((await r.StartAsync(launch, default)).Ok);
        var first = FindChildPids(launch.ExePath).Single();
        Assert.True((await r.StartAsync(launch, default)).Ok);
        Assert.True(HasExitedWithin(first, TimeSpan.FromSeconds(3)));
        Assert.True(r.IsRunning);
        await r.StopAsync();
    }

    [Fact]
    public async Task Dispose_KillsChild()
    {
        var (launch, _) = FakeZapret(Ping, "-n", "30", "127.0.0.1");
        var r = new WinwsRunner(NullLogger<WinwsRunner>.Instance, TimeSpan.FromMilliseconds(300));
        Assert.True((await r.StartAsync(launch, default)).Ok);
        var pid = FindChildPids(launch.ExePath).Single();
        r.Dispose();
        Assert.True(HasExitedWithin(pid, TimeSpan.FromSeconds(3)));
    }

    private static List<int> FindChildPids(string exePath) =>
        Process.GetProcessesByName("winws")
            .Where(p => { try { return string.Equals(p.MainModule?.FileName, exePath, StringComparison.OrdinalIgnoreCase); } catch { return false; } })
            .Select(p => p.Id).ToList();

    private static bool HasExitedWithin(int pid, TimeSpan timeout)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.WaitForExit(timeout);
        }
        catch (ArgumentException)
        {
            return true;   // already gone
        }
    }
}
