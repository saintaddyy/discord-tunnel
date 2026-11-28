using Tunnel.Platform.Services;
using Tunnel.Platform.Zapret;

namespace Tunnel.Platform.Tests.Zapret;

internal sealed class FakeServiceControl : IServiceControl
{
    private readonly Dictionary<string, SvcStatus> _status = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Calls { get; } = [];
    public bool FailStop { get; set; }

    public SvcStatus this[string name]
    {
        get => _status[name];
        set => _status[name] = value;
    }

    public ServiceStatusInfo? Query(string name) =>
        _status.TryGetValue(name, out var s) ? new ServiceStatusInfo(name, s, "Automatic") : null;

    public void Stop(string name, TimeSpan timeout)
    {
        Calls.Add("Stop " + name);
        if (FailStop) throw new InvalidOperationException("cannot stop");
        _status[name] = SvcStatus.Stopped;
    }

    public void SetStartTypeManual(string name) => Calls.Add("Manual " + name);

    public void Start(string name, TimeSpan timeout) => Calls.Add("Start " + name);
}

internal sealed class FakeProcessQuery(params ProcessEntry[] entries) : IProcessQuery
{
    public List<ProcessEntry> Entries { get; } = [.. entries];
    public List<int> Killed { get; } = [];

    public IReadOnlyList<ProcessEntry> ByName(string imageName) =>
        Entries.Where(e => string.Equals(e.Name, imageName, StringComparison.OrdinalIgnoreCase)).ToList();

    public void Kill(int pid)
    {
        Killed.Add(pid);
        Entries.RemoveAll(e => e.Pid == pid);
    }
}

public sealed class ConflictScannerTests
{
    private const string Ours = @"C:\ProgramData\Tunnel\zapret";

    [Fact]
    public void Scan_FindsServicesAndForeignProcesses()
    {
        var svc = new FakeServiceControl { ["GoodbyeDPI"] = SvcStatus.Running, ["zapret"] = SvcStatus.Stopped };
        var procs = new FakeProcessQuery(new ProcessEntry(10, "winws.exe", @"C:\zapret\bin\winws.exe"), new ProcessEntry(11, "winws.exe", @"C:\ProgramData\Tunnel\zapret\1.10.4\bin\winws.exe"));
        var ids = new ConflictScanner(svc, procs, Ours).Scan().Select(c => c.Id);
        Assert.Equal(["service:GoodbyeDPI", "process:winws.exe:10"], ids);
    }

    [Fact]
    public void Scan_StartPendingCounts_UnknownPathCounts_PrefixTwinIsForeign()
    {
        var svc = new FakeServiceControl { ["winws2"] = SvcStatus.StartPending, ["discordfix_zapret"] = SvcStatus.StopPending };
        var procs = new FakeProcessQuery(
            new ProcessEntry(20, "winws2.exe", null),
            new ProcessEntry(21, "winws.exe", @"C:\ProgramData\Tunnel\zapret-old\bin\winws.exe"));
        var found = new ConflictScanner(svc, procs, Ours).Scan();
        Assert.Equal(["service:winws2", "process:winws.exe:21", "process:winws2.exe:20"], found.Select(c => c.Id));
        Assert.Equal(new Tunnel.Contracts.Protocol.ConflictInfo("service:winws2", "service", "winws2"), found[0]);
        Assert.Equal(new Tunnel.Contracts.Protocol.ConflictInfo("process:winws2.exe:20", "process", "winws2.exe"), found[2]);
    }

    [Fact]
    public async Task Stop_Service_StopsAndSetsManual_NeverDeletes()
    {
        var svc = new FakeServiceControl { ["GoodbyeDPI"] = SvcStatus.Running };
        var scanner = new ConflictScanner(svc, new FakeProcessQuery(), Ours);
        scanner.Scan();
        Assert.True(await scanner.StopAsync("service:GoodbyeDPI"));
        Assert.Equal(["Stop GoodbyeDPI", "Manual GoodbyeDPI"], svc.Calls);
    }

    [Fact]
    public async Task Stop_ServiceFails_ReturnsFalse()
    {
        var svc = new FakeServiceControl { ["zapret"] = SvcStatus.Running, FailStop = true };
        var scanner = new ConflictScanner(svc, new FakeProcessQuery(), Ours);
        scanner.Scan();
        Assert.False(await scanner.StopAsync("service:zapret"));
    }

    [Fact]
    public async Task Stop_Process_Kills()
    {
        var procs = new FakeProcessQuery(new ProcessEntry(10, "winws.exe", @"C:\zapret\bin\winws.exe"));
        var scanner = new ConflictScanner(new FakeServiceControl(), procs, Ours);
        scanner.Scan();
        Assert.True(await scanner.StopAsync("process:winws.exe:10"));
        Assert.Equal([10], procs.Killed);
    }

    [Fact]
    public async Task Stop_ProcessGoneOrPidReused_NotKilled()
    {
        var procs = new FakeProcessQuery(new ProcessEntry(10, "winws.exe", @"C:\zapret\bin\winws.exe"));
        var scanner = new ConflictScanner(new FakeServiceControl(), procs, Ours);
        scanner.Scan();
        procs.Entries.Clear();
        procs.Entries.Add(new ProcessEntry(10, "winws.exe", @"C:\ProgramData\Tunnel\zapret\1.10.4\bin\winws.exe"));   // our own now
        Assert.False(await scanner.StopAsync("process:winws.exe:10"));
        Assert.Empty(procs.Killed);
    }

    [Fact]
    public async Task Stop_UnknownId_Refused()
    {
        var svc = new FakeServiceControl { ["Winmgmt"] = SvcStatus.Running };
        var scanner = new ConflictScanner(svc, new FakeProcessQuery(), Ours);
        Assert.False(await scanner.StopAsync("service:Winmgmt"));
        scanner.Scan();
        Assert.False(await scanner.StopAsync("service:Winmgmt"));
        Assert.Empty(svc.Calls);
    }

    [Fact]
    public async Task Stop_IdFromOlderScan_Refused()
    {
        var svc = new FakeServiceControl { ["GoodbyeDPI"] = SvcStatus.Running };
        var scanner = new ConflictScanner(svc, new FakeProcessQuery(), Ours);
        scanner.Scan();
        svc["GoodbyeDPI"] = SvcStatus.Stopped;
        scanner.Scan();
        Assert.False(await scanner.StopAsync("service:GoodbyeDPI"));
        Assert.Empty(svc.Calls);
    }

    [Fact]
    public void WinDivert_StoppedOnlyWhenNoConflicts()
    {
        var svc = new FakeServiceControl { ["WinDivert"] = SvcStatus.Running };
        var scanner = new ConflictScanner(svc, new FakeProcessQuery(), Ours);
        Assert.True(WinDivertCleanup.StopIfIdle(svc, scanner));
        Assert.Equal(["Stop WinDivert"], svc.Calls);

        var svc2 = new FakeServiceControl { ["WinDivert"] = SvcStatus.Running, ["GoodbyeDPI"] = SvcStatus.Running };
        Assert.False(WinDivertCleanup.StopIfIdle(svc2, new ConflictScanner(svc2, new FakeProcessQuery(), Ours)));
        Assert.Empty(svc2.Calls);
    }

    [Fact]
    public void WinDivert_NotRunningOrNotInstalled_NoStop()
    {
        var svc = new FakeServiceControl { ["WinDivert"] = SvcStatus.Stopped };
        Assert.False(WinDivertCleanup.StopIfIdle(svc, new ConflictScanner(svc, new FakeProcessQuery(), Ours)));
        var none = new FakeServiceControl();
        Assert.False(WinDivertCleanup.StopIfIdle(none, new ConflictScanner(none, new FakeProcessQuery(), Ours)));
        Assert.Empty(svc.Calls);
        Assert.Empty(none.Calls);
    }

    [Fact]
    public void WinDivert_ForeignProcessKeepsDriver()
    {
        var svc = new FakeServiceControl { ["WinDivert"] = SvcStatus.Running };
        var procs = new FakeProcessQuery(new ProcessEntry(10, "winws.exe", @"C:\zapret\bin\winws.exe"));
        Assert.False(WinDivertCleanup.StopIfIdle(svc, new ConflictScanner(svc, procs, Ours)));
        Assert.Empty(svc.Calls);
    }
}
