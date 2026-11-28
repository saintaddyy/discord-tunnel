using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Storage;

namespace Tunnel.Core.Tests.Storage;

public sealed class JsonFileStoreTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("tunnel-store-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private string Tmp(string name) => Path.Combine(dir, name);

    [Fact]
    public void Load_Missing_ReturnsDefaults()
    {
        var s = new JsonFileStore<TunnelConfig>(Tmp("config.json"), TunnelConfig.Default);
        Assert.Same(TunnelConfig.Default, s.Load());
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = new JsonFileStore<TunnelConfig>(Tmp("config.json"), TunnelConfig.Default);
        var user = new UserRegistration("S-1-5-21-1-2-3-1001", "Андрей", @"C:\Users\Андрей\AppData\Local", @"C:\Users\Андрей\Desktop",
            [DiscordVariant.Stable, DiscordVariant.Canary]);
        store.Save(TunnelConfig.Default with { UpdateMode = UpdateMode.Auto, SelectedStrategy = "general (ALT3)", Users = [user] });

        var loaded = store.Load();

        Assert.Equal(UpdateMode.Auto, loaded.UpdateMode);
        Assert.Equal("general (ALT3)", loaded.SelectedStrategy);
        Assert.Equal("Андрей", Assert.Single(loaded.Users).UserName);
        Assert.Equal([DiscordVariant.Stable, DiscordVariant.Canary], loaded.Users[0].Variants);
    }

    [Fact]
    public void State_SaveThenLoad_RoundTrips()
    {
        var store = new JsonFileStore<TunnelState>(Tmp("state.json"), TunnelState.Default);
        var at = new DateTimeOffset(2026, 11, 27, 15, 30, 0, TimeSpan.FromHours(3));
        var report = new ProbeReport(at, "1.10.4", "mod", new BaselineResult(true, true, false),
            [new StrategyProbeResult("general (ALT3)", ProbeOutcome.Ok, 5, 5, 180)]);
        store.Save(TunnelState.Default with { LastProbe = report, TcpTimestampsPrevious = TcpTimestampsMode.Disabled, RejectedVersions = ["1.10.5"] });

        var loaded = store.Load();

        Assert.Equal(at, loaded.LastProbe!.At);
        Assert.Equal(ProbeOutcome.Ok, Assert.Single(loaded.LastProbe.Results).Outcome);
        Assert.Equal(TcpTimestampsMode.Disabled, loaded.TcpTimestampsPrevious);
        Assert.Equal(["1.10.5"], loaded.RejectedVersions);
    }

    [Fact]
    public void Load_Corrupt_ReturnsDefaultsAndKeepsCopy()
    {
        var p = Tmp("config.json");
        var store = new JsonFileStore<TunnelConfig>(p, TunnelConfig.Default);
        File.WriteAllText(p, "{not json");

        Assert.Same(TunnelConfig.Default, store.Load());
        Assert.Single(Directory.GetFiles(dir, "config.json.corrupt-*"));
        Assert.False(File.Exists(p));
    }

    [Fact]
    public void Load_JsonNull_TreatedAsCorrupt()
    {
        var p = Tmp("config.json");
        File.WriteAllText(p, "null");
        Assert.Same(TunnelConfig.Default, new JsonFileStore<TunnelConfig>(p, TunnelConfig.Default).Load());
        Assert.Single(Directory.GetFiles(dir, "config.json.corrupt-*"));
    }

    [Fact]
    public void Load_IncompleteObject_TreatedAsCorrupt()   // strict TunnelJson: no half-filled config with null lists reaches the service
    {
        var p = Tmp("config.json");
        File.WriteAllText(p, "{\"schema\":1,\"autoOn\":true}");
        Assert.Same(TunnelConfig.Default, new JsonFileStore<TunnelConfig>(p, TunnelConfig.Default).Load());
        Assert.Single(Directory.GetFiles(dir, "config.json.corrupt-*"));
    }

    [Fact]
    public void Load_CorruptAndLocked_StillReturnsDefaults()
    {
        var p = Tmp("config.json");
        File.WriteAllText(p, "{not json");
        using (new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read))   // no delete sharing: the rename cannot happen
            Assert.Same(TunnelConfig.Default, new JsonFileStore<TunnelConfig>(p, TunnelConfig.Default).Load());
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void Save_RetriesWhileAReaderBlocksTheMove()   // e.g. an antivirus scan holding the file for a moment
    {
        var p = Tmp("config.json");
        var store = new JsonFileStore<TunnelConfig>(p, TunnelConfig.Default);
        store.Save(TunnelConfig.Default);
        var blocker = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read);
        // A dedicated thread, not the thread pool: Save blocks this thread with Thread.Sleep between its tries (about 0.9 s in
        // all), and on a busy runner a pool work item can start later than that, so the blocker would outlive every retry.
        var release = new Thread(() => { Thread.Sleep(150); blocker.Dispose(); }) { IsBackground = true };
        release.Start();

        try
        {
            store.Save(TunnelConfig.Default with { Failover = false });
        }
        finally
        {
            release.Join();   // also when Save throws: the blocker must be gone before Dispose deletes the folder
        }

        Assert.False(store.Load().Failover);
        Assert.False(File.Exists(p + ".tmp"));
    }

    [Fact]
    public void Save_LeavesNoTmpFile()
    {
        var p = Tmp("config.json");
        var store = new JsonFileStore<TunnelConfig>(p, TunnelConfig.Default);
        store.Save(TunnelConfig.Default);
        Assert.False(File.Exists(p + ".tmp"));
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void Save_Overwrites()
    {
        var store = new JsonFileStore<TunnelConfig>(Tmp("config.json"), TunnelConfig.Default);
        store.Save(TunnelConfig.Default with { AutoOn = false });
        store.Save(TunnelConfig.Default with { AutoOn = true, Failover = false });
        var loaded = store.Load();
        Assert.True(loaded.AutoOn);
        Assert.False(loaded.Failover);
    }
}
