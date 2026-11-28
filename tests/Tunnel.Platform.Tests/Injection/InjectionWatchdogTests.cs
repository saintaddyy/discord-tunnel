using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Injection;
using Tunnel.Platform.Injection;

namespace Tunnel.Platform.Tests.Injection;

/// <summary>Runs the action directly (no impersonation): the fake tree belongs to the test user.</summary>
public sealed class DirectUserContext : IUserContext
{
    public int Calls;

    public T RunAs<T>(string sid, Func<T> action)
    {
        Interlocked.Increment(ref Calls);
        return action();
    }
}

public sealed class NotLoggedOnUserContext : IUserContext
{
    public T RunAs<T>(string sid, Func<T> action) => throw new UserNotLoggedOnException(sid);
}

public sealed class InjectionWatchdogTests : IDisposable
{
    private static readonly byte[] Stock = new UTF8Encoding(false).GetBytes(TunnelConstants.StockIndexLine);
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);

    private readonly string lad = Directory.CreateTempSubdirectory("tunnel-wd-lad-").FullName;
    private InjectionWatchdog? watchdog;

    public void Dispose()
    {
        watchdog?.Dispose();
        Directory.Delete(lad, recursive: true);
    }

    private string Loader => TunnelPaths.User.LoaderPath(lad);

    private UserRegistration Reg(params DiscordVariant[] variants) =>
        new("S-1-5-21-1-2-3-1001", @"PC\Андрей", lad, Path.Combine(lad, "Desktop"), variants);

    private string AddCore(string variantFolder, string appVersion, int core)
    {
        var dir = Path.Combine(lad, variantFolder, "app-" + appVersion, "modules", $"discord_desktop_core-{core}", "discord_desktop_core");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "index.js");
        File.WriteAllBytes(file, Stock);
        return file;
    }

    private InjectionWatchdog Start(IUserContext users, UserRegistration reg, TimeSpan? safety = null)
    {
        watchdog = new InjectionWatchdog(users, () => [reg], NullLogger<InjectionWatchdog>.Instance, Debounce, safety ?? TimeSpan.FromMinutes(10));
        watchdog.Start();
        return watchdog;
    }

    private PatchState State(string file)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                return IndexJsPatcher.Classify(File.ReadAllBytes(file), Loader);
            }
            catch (IOException) when (i < 20)
            {
                Thread.Sleep(25);   // our own rename may be in flight
            }
        }
    }

    private async Task<bool> PollPatched(string file, int timeoutMs = 5000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            if (State(file) == PatchState.PatchedCurrent)
                return true;
            await Task.Delay(50);
        }
        return false;
    }

    [Fact]
    public async Task NewCoreModule_GetsPatched()
    {
        AddCore("Discord", "1.0.9270", 1);
        Start(new DirectUserContext(), Reg(DiscordVariant.Stable));

        var fresh = AddCore("Discord", "1.0.9270", 3);

        Assert.True(await PollPatched(fresh));
    }

    /// <summary>
    /// Discord reinstalled: its folder is deleted and comes back. The old watcher is dead after that and must not block a new
    /// one. The safety tick is 10 min here, so only the watcher's own error handling can do this.
    /// </summary>
    [Fact]
    public async Task DiscordFolderDeletedAndRecreated_IsWatchedAgain()
    {
        AddCore("Discord", "1.0.9270", 1);
        var w = Start(new DirectUserContext(), Reg(DiscordVariant.Stable));
        Assert.Equal(1, w.WatcherCount);

        Directory.Delete(Path.Combine(lad, "Discord"), recursive: true);
        for (var i = 0; i < 100 && w.WatcherCount != 0; i++)
            await Task.Delay(50);
        Assert.Equal(0, w.WatcherCount);   // the dead watcher is forgotten

        var first = AddCore("Discord", "1.0.9300", 1);
        w.CheckAll();                      // what the service does when a Discord process starts
        Assert.Equal(PatchState.PatchedCurrent, State(first));
    }

    [Fact]
    public async Task NewAppFolder_GetsPatched()
    {
        AddCore("Discord", "1.0.9270", 1);
        Start(new DirectUserContext(), Reg(DiscordVariant.Stable));

        var fresh = AddCore("Discord", "1.0.9271", 1);

        Assert.True(await PollPatched(fresh));
    }

    [Fact]
    public async Task IndexJsOverwrittenWithStock_RePatched()
    {
        var file = AddCore("Discord", "1.0.9270", 1);
        var wd = Start(new DirectUserContext(), Reg(DiscordVariant.Stable));
        wd.CheckAll();
        Assert.Equal(PatchState.PatchedCurrent, State(file));

        File.WriteAllBytes(file, Stock);

        Assert.True(await PollPatched(file));
    }

    [Fact]
    public void CheckUser_ReturnsReport()
    {
        var file = AddCore("Discord", "1.0.9270", 1);
        var wd = Start(new DirectUserContext(), Reg(DiscordVariant.Stable));

        var report = wd.CheckUser(Reg(DiscordVariant.Stable));

        Assert.NotNull(report);
        Assert.Equal(FileOutcome.Patched, Assert.Single(report.Files).Outcome);
        Assert.Equal(PatchState.PatchedCurrent, State(file));
    }

    [Fact]
    public void UserNotLoggedOn_Skipped()
    {
        var file = AddCore("Discord", "1.0.9270", 1);
        var wd = Start(new NotLoggedOnUserContext(), Reg(DiscordVariant.Stable));

        Assert.Null(wd.CheckUser(Reg(DiscordVariant.Stable)));
        wd.CheckAll();
        Assert.Equal(Stock, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task UnregisteredVariant_NotTouched()
    {
        var stable = AddCore("Discord", "1.0.9270", 1);
        Directory.CreateDirectory(Path.Combine(lad, "DiscordPTB"));
        Start(new DirectUserContext(), Reg(DiscordVariant.Stable));

        var ptb = AddCore("DiscordPTB", "1.0.1100", 1);
        File.WriteAllBytes(stable, Stock);   // a relevant Stable event, so a check really runs

        Assert.True(await PollPatched(stable));
        await Task.Delay(Debounce * 3);
        Assert.Equal(Stock, File.ReadAllBytes(ptb));
    }

    [Fact]
    public async Task SafetyTimer_PicksUpRootCreatedAfterStart()
    {
        Start(new DirectUserContext(), Reg(DiscordVariant.Canary), safety: TimeSpan.FromMilliseconds(300));

        var file = AddCore("DiscordCanary", "1.0.500", 1);

        Assert.True(await PollPatched(file));
    }

    [Theory]
    [InlineData(@"C:\L\Discord\app-1.0.9271", true)]
    [InlineData(@"C:\L\Discord\app-1.0.9271\modules\discord_desktop_core-3", true)]
    [InlineData(@"C:\L\Discord\x\discord_desktop_core\index.js", true)]
    [InlineData(@"C:\L\Discord\packages\RELEASES", false)]
    [InlineData(@"C:\L\Discord\settings.json", false)]
    [InlineData(null, false)]
    public void IsRelevant_Rules(string? path, bool expected) =>
        Assert.Equal(expected, InjectionWatchdog.IsRelevant(@"C:\L\Discord", path));

    [Fact]
    public async Task UnrelatedFile_DoesNotTriggerCheck()
    {
        Directory.CreateDirectory(Path.Combine(lad, "Discord", "packages"));
        var users = new DirectUserContext();
        Start(users, Reg(DiscordVariant.Stable));

        File.WriteAllText(Path.Combine(lad, "Discord", "packages", "RELEASES"), "x");
        File.WriteAllText(Path.Combine(lad, "Discord", "settings.json"), "{}");

        await Task.Delay(Debounce * 4);
        Assert.Equal(0, users.Calls);
    }
}
