using Microsoft.Extensions.Time.Testing;
using Tunnel.Platform.Processes;
using Tunnel.Platform.Zapret;

namespace Tunnel.Platform.Tests.Processes;

public sealed class DiscordProcessMonitorTests
{
    private const string Root = @"C:\Users\me\AppData\Local\Discord";

    private readonly FakeProcessQuery procs = new();
    private readonly FakeTimeProvider time = new();

    private DiscordProcessMonitor Create() => new(procs, () => [Root], time, useWmi: false);

    [Fact]
    public void CountsInsideRegisteredRoots()
    {
        procs.Add("Discord.exe", Root + @"\app-1.0.9270\Discord.exe");
        procs.Add("Discord.exe", Root + @"\app-1.0.9270\Discord.exe");
        using var m = Create();
        m.Start();
        Assert.Equal(2, m.Count);
    }

    [Fact]
    public void UnregisteredUser_StandardInstallShape_Counted()
    {
        procs.Add("Discord.exe", @"C:\Users\other\AppData\Local\Discord\app-1.0.9270\Discord.exe");
        using var m = Create();
        m.Start();
        Assert.Equal(1, m.Count);
    }

    [Fact]
    public void DiscordNamedExeElsewhere_NotCounted()
    {
        procs.Add("Discord.exe", @"C:\Temp\Discord.exe");
        procs.Add("Discord.exe", @"C:\Temp\Discord\Discord.exe");
        procs.Add("Discord.exe", @"C:\Temp\NotDiscord\app-1.0\Discord.exe");
        procs.Add("Discord.exe", null);
        using var m = Create();
        m.Start();
        Assert.Equal(0, m.Count);
    }

    [Fact]
    public void PtbAndCanaryCounted()
    {
        procs.Add("DiscordPTB.exe", @"C:\Users\a\AppData\Local\DiscordPTB\app-1.0.1\DiscordPTB.exe");
        procs.Add("DiscordCanary.exe", @"C:\Users\a\AppData\Local\DiscordCanary\app-1.0.2\DiscordCanary.exe");
        using var m = Create();
        m.Start();
        Assert.Equal(2, m.Count);
    }

    [Fact]
    public void CountChanged_FiresOnChangeOnly()
    {
        using var m = Create();
        var seen = new List<int>();
        m.CountChanged += seen.Add;
        m.Start();
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(seen);

        procs.Add("Discord.exe", Root + @"\app-1.0.9270\Discord.exe");
        time.Advance(TimeSpan.FromSeconds(1));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([1], seen);

        procs.Clear();
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([1, 0], seen);
    }

    [Fact]
    public void QueryThrows_KeepsPolling()
    {
        using var m = Create();
        m.Start();
        procs.Throw = true;
        time.Advance(TimeSpan.FromSeconds(1));
        procs.Throw = false;
        procs.Add("Discord.exe", Root + @"\app-1.0.9270\Discord.exe");
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, m.Count);
    }

    [Fact]
    [Trait("Category", "Manual")]
    public void Wmi_Subscribes()
    {
        // Elevated run on a VM only: WMI process traces need admin rights.
        using var m = new DiscordProcessMonitor(new ProcessQuery(), () => [], TimeProvider.System, useWmi: true);
        m.Start();
        Assert.True(m.WmiActive);
    }
}

internal sealed class FakeProcessQuery : IProcessQuery
{
    private readonly List<ProcessEntry> entries = [];
    private int nextPid = 100;

    public bool Throw { get; set; }

    public void Add(string name, string? image)
    {
        lock (entries)
            entries.Add(new ProcessEntry(nextPid++, name, image));
    }

    public void Clear()
    {
        lock (entries)
            entries.Clear();
    }

    public IReadOnlyList<ProcessEntry> ByName(string imageName)
    {
        if (Throw)
            throw new InvalidOperationException("scripted");
        lock (entries)
            return [.. entries.Where(e => string.Equals(e.Name, imageName, StringComparison.OrdinalIgnoreCase))];
    }

    public void Kill(int pid) => throw new InvalidOperationException("never kill in tests");
}
