using System.IO;
using System.Text.Json;
using Tunnel.App.Install;
using Tunnel.App.Tests.Fakes;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;

namespace Tunnel.App.Tests.Install;

public class UninstallerTests
{
    private sealed class Rig : IDisposable
    {
        public InstallHarness H { get; } = new();
        public FakeServiceControl SvcControl { get; }
        public FakeConflictScanner Scanner { get; } = new();
        public FakeTcp Tcp { get; }
        public List<string> Scheduled { get; } = [];

        public Rig()
        {
            SvcControl = new FakeServiceControl(H.Journal);
            Tcp = new FakeTcp(H.Journal);
        }

        /// <summary>Stands in for &lt;Windows&gt;\Temp: where a file in use is moved to.</summary>
        public string Parking => Directory.CreateDirectory(Path.Combine(H.Temp, "parking")).FullName;

        public Uninstaller Create() =>
            new(H.Paths, H.Service, SvcControl, Scanner, H.Defender, Tcp, H.Shortcuts, H.Users,
                dir => { H.Journal.Add("kill"); return 0; }, Scheduled.Add, Parking);

        /// <summary>A finished install for user A (and optionally B), state as given; journal cleared afterwards.</summary>
        public async Task InstalledAsync(TunnelState? state = null, bool userB = false)
        {
            H.AddDiscord(H.UserA);
            Assert.True((await H.InstallAsync(InstallHarness.Options(H.UserA))).Ok);
            if (userB)
            {
                H.AddDiscord(H.UserB);
                Assert.True((await H.InstallAsync(InstallHarness.Options(H.UserB))).Ok);
            }
            if (state is not null)
                File.WriteAllText(H.Paths.StateFile, JsonSerializer.Serialize(state, TunnelJson.Options));
        }

        public void Dispose() => H.Dispose();
    }

    [Fact]
    public async Task Order_IsExactlyAsSpecified()
    {
        using var rig = new Rig();
        await rig.InstalledAsync(TunnelState.Default with { DefenderExclusionAdded = true, TcpTimestampsPrevious = TcpTimestampsMode.Allowed });
        var r = await rig.Create().UninstallAsync(CancellationToken.None);

        Assert.True(r.Ok, string.Join("; ", r.Steps.Where(s => !s.Ok).Select(s => s.Name + ": " + s.Detail)));
        var a = rig.H.UserA.Sid;
        Assert.Equal(["svc:stop", "svc:delete", "kill", "windivert", "unpatch:" + a, "defender:remove", "tcp:restore", "rm:mod:" + a,
            "shortcut:remove", "rm:root"], r.Steps.Select(s => s.Name));
        Assert.False(Directory.Exists(rig.H.Paths.Root));
        Assert.False(Directory.Exists(Path.Combine(rig.H.UserA.LocalAppData, "Tunnel")));
        Assert.False(rig.H.Service.Installed);
        Assert.False(rig.SvcControl.WinDivertRunning);
        Assert.False(r.RebootNeeded);
    }

    [Fact]
    public async Task IndexJs_ByteIdenticalAfterInstallUninstall()
    {
        using var rig = new Rig();
        var index = rig.H.AddDiscord(rig.H.UserA, "DiscordCanary", "1.0.500", 3);
        rig.H.Closer.Running.Clear();
        Assert.True((await rig.H.InstallAsync(InstallHarness.Options(rig.H.UserA, variants: DiscordVariant.Canary))).Ok);
        Assert.NotEqual(InstallHarness.StockBytes, File.ReadAllBytes(index));

        var r = await rig.Create().UninstallAsync(CancellationToken.None);
        Assert.True(r.Ok);
        Assert.Equal(InstallHarness.StockBytes, File.ReadAllBytes(index));
    }

    [Fact]
    public async Task EveryRegisteredUser_Unpatched()
    {
        using var rig = new Rig();
        await rig.InstalledAsync(userB: true);
        var r = await rig.Create().UninstallAsync(CancellationToken.None);
        Assert.Contains("unpatch:" + rig.H.UserA.Sid, r.Steps.Select(s => s.Name));
        Assert.Contains("unpatch:" + rig.H.UserB.Sid, r.Steps.Select(s => s.Name));
        Assert.Contains("rm:mod:" + rig.H.UserB.Sid, r.Steps.Select(s => s.Name));
    }

    [Fact]
    public async Task DefenderNotTouched_WhenNotAdded()
    {
        using var rig = new Rig();
        await rig.InstalledAsync(TunnelState.Default);
        var r = await rig.Create().UninstallAsync(CancellationToken.None);
        Assert.True(r.Ok);
        Assert.DoesNotContain("defender:remove", rig.H.Journal.Entries);
        Assert.DoesNotContain("defender:remove", r.Steps.Select(s => s.Name));
    }

    [Theory]
    [InlineData(TcpTimestampsMode.Disabled, true)]
    [InlineData(TcpTimestampsMode.Allowed, true)]
    [InlineData(TcpTimestampsMode.Enabled, false)]
    [InlineData(null, false)]
    public async Task TcpRestored_OnlyIfPreviouslyDisabled(TcpTimestampsMode? previous, bool restored)
    {
        using var rig = new Rig();
        await rig.InstalledAsync(TunnelState.Default with { TcpTimestampsPrevious = previous });
        await rig.Create().UninstallAsync(CancellationToken.None);
        if (restored)
            Assert.Equal([previous!.Value], rig.Tcp.Sets);
        else
            Assert.Empty(rig.Tcp.Sets);
    }

    /// <summary>config.json unreadable: nobody is registered any more, yet the user who runs the uninstaller gets Discord back.</summary>
    [Fact]
    public async Task DamagedConfig_StillUnpatchesTheUserWhoRunsIt()
    {
        using var rig = new Rig();
        await rig.InstalledAsync();
        var a = rig.H.UserA;
        var index = Directory.GetFiles(Path.Combine(a.LocalAppData, "Discord"), "index.js", SearchOption.AllDirectories).Single();
        Assert.NotEqual(InstallHarness.StockBytes, File.ReadAllBytes(index));
        File.WriteAllText(rig.H.Paths.ConfigFile, "{ \"users\": [");

        var u = new Uninstaller(rig.H.Paths, rig.H.Service, rig.SvcControl, rig.Scanner, rig.H.Defender, rig.Tcp, rig.H.Shortcuts, rig.H.Users,
            _ => 0, rig.Scheduled.Add, rig.Parking, sessionUser: () => (a.Sid, a.LocalAppData));
        var r = await u.UninstallAsync(CancellationToken.None);

        Assert.Contains("unpatch:" + a.Sid, r.Steps.Select(s => s.Name));
        Assert.Equal(InstallHarness.StockBytes, File.ReadAllBytes(index));
        Assert.False(Directory.Exists(Path.Combine(a.LocalAppData, "Tunnel")));
        Assert.False(Directory.Exists(rig.H.Paths.Root));
    }

    /// <summary>A user Tunnel was never installed for: a profile folder named Tunnel without our loader is not ours to delete.</summary>
    [Fact]
    public async Task SessionUser_NotRegistered_UnpatchOnly_ForeignTunnelFolderKept()
    {
        using var rig = new Rig();
        await rig.InstalledAsync();
        var a = rig.H.UserA;
        var b = rig.H.UserB;
        var foreign = Directory.CreateDirectory(Path.Combine(b.LocalAppData, "Tunnel", "other-app")).FullName;

        var u = new Uninstaller(rig.H.Paths, rig.H.Service, rig.SvcControl, rig.Scanner, rig.H.Defender, rig.Tcp, rig.H.Shortcuts, rig.H.Users,
            _ => 0, rig.Scheduled.Add, rig.Parking, sessionUser: () => (b.Sid, b.LocalAppData));
        var r = await u.UninstallAsync(CancellationToken.None);

        Assert.True(r.Ok, string.Join("; ", r.Steps.Where(s => !s.Ok).Select(s => s.Name + ": " + s.Detail)));
        Assert.Single(r.Steps, s => s.Name == "unpatch:" + a.Sid);
        Assert.Single(r.Steps, s => s.Name == "unpatch:" + b.Sid);
        Assert.DoesNotContain("rm:mod:" + b.Sid, r.Steps.Select(s => s.Name));
        Assert.True(Directory.Exists(foreign));
    }

    [Fact]
    public async Task SessionUser_AlreadyRegistered_IsNotHandledTwice()
    {
        using var rig = new Rig();
        await rig.InstalledAsync();
        var a = rig.H.UserA;

        var u = new Uninstaller(rig.H.Paths, rig.H.Service, rig.SvcControl, rig.Scanner, rig.H.Defender, rig.Tcp, rig.H.Shortcuts, rig.H.Users,
            _ => 0, rig.Scheduled.Add, rig.Parking, sessionUser: () => (a.Sid.ToLowerInvariant(), a.LocalAppData));
        var r = await u.UninstallAsync(CancellationToken.None);

        Assert.True(r.Ok);
        Assert.Single(r.Steps, s => s.Name.StartsWith("unpatch:", StringComparison.Ordinal));
        Assert.Single(r.Steps, s => s.Name.StartsWith("rm:mod:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UserNotLoggedOn_UnpatchesDirectly_WhenNoReparsePoints()
    {
        using var rig = new Rig();
        await rig.InstalledAsync();
        var index = Directory.GetFiles(Path.Combine(rig.H.UserA.LocalAppData, "Discord"), "index.js", SearchOption.AllDirectories).Single();
        rig.H.Users.NotLoggedOn.Add(rig.H.UserA.Sid);

        var r = await rig.Create().UninstallAsync(CancellationToken.None);
        Assert.True(r.Ok);
        Assert.Equal(InstallHarness.StockBytes, File.ReadAllBytes(index));
        Assert.False(Directory.Exists(TunnelPaths.User.ModDir(rig.H.UserA.LocalAppData)));
    }

    [Fact]
    public void ReparseGuard_PlainPathIsClean()
    {
        var dir = Directory.CreateTempSubdirectory("tunnel-rg-").FullName;
        try
        {
            var file = Path.Combine(dir, "a", "b.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "x");
            Assert.True(ReparseGuard.PathIsClean(file));
            Assert.True(ReparseGuard.PathIsClean(Path.Combine(dir, "missing", "c.txt")));
            Assert.False(ReparseGuard.PathIsClean("relative\\path"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ReparseGuard_AttributeCheck() =>
        Assert.True(ReparseGuard.IsReparse(FileAttributes.Directory | FileAttributes.ReparsePoint)) ;

    [Fact]
    public async Task OneStepFails_OthersStillRun()
    {
        using var rig = new Rig();
        await rig.InstalledAsync(TunnelState.Default with { DefenderExclusionAdded = true });
        rig.H.Defender.Fail = true;
        var r = await rig.Create().UninstallAsync(CancellationToken.None);
        Assert.False(r.Ok);
        Assert.False(r.Steps.Single(s => s.Name == "defender:remove").Ok);
        Assert.True(r.Steps.Single(s => s.Name == "rm:root").Ok);
        Assert.False(Directory.Exists(rig.H.Paths.Root));
    }

    [Fact]
    public async Task FileInUse_ScheduledForReboot()
    {
        using var rig = new Rig();
        await rig.InstalledAsync();
        using (new FileStream(rig.H.Paths.AppExe, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r = await rig.Create().UninstallAsync(CancellationToken.None);
            Assert.True(r.RebootNeeded);
            Assert.Contains(rig.H.Paths.AppExe, rig.Scheduled);
            Assert.Contains(rig.H.Paths.Root, rig.Scheduled);
            Assert.True(r.Steps.Single(s => s.Name == "rm:root").Ok);
        }
    }

    [Fact]
    public async Task RunningExe_IsMovedOut_FolderGoneAtOnce()
    {
        // Uninstall runs from the installed Tunnel.exe. Windows refuses to delete a file that is mapped as an image (a running
        // exe) but lets it be renamed. The test maps a copy of its own assembly as an image; nothing of it is executed.
        using var rig = new Rig();
        await rig.InstalledAsync();
        var exe = rig.H.Paths.AppExe;
        File.Copy(typeof(UninstallerTests).Assembly.Location, exe, overwrite: true);
        var size = new FileInfo(exe).Length;
        var image = LoadLibraryEx(exe, 0, LoadLibraryAsImageResource);
        Assert.NotEqual(0, image);
        try
        {
            Assert.ThrowsAny<Exception>(() => File.Delete(exe));   // the premise: it cannot simply be deleted

            var r = await rig.Create().UninstallAsync(CancellationToken.None);

            Assert.True(r.Steps.Single(s => s.Name == "rm:root").Ok);
            Assert.False(r.RebootNeeded);
            Assert.False(Directory.Exists(rig.H.Paths.Root));
            var parked = Assert.Single(Directory.GetFiles(rig.Parking));
            Assert.StartsWith(Uninstaller.ParkedPrefix, Path.GetFileName(parked));
            Assert.Equal([parked], rig.Scheduled);   // only the moved copy waits for the restart, never a path a reinstall would use
            Assert.Equal(size, new FileInfo(parked).Length);
        }
        finally
        {
            FreeLibrary(image);
        }
    }

    private const uint LoadLibraryAsImageResource = 0x20;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern nint LoadLibraryEx(string path, nint file, uint flags);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(nint module);

    [Fact]
    public async Task NoService_StopAndDeleteSkipped()
    {
        using var rig = new Rig();
        Directory.CreateDirectory(rig.H.Paths.Root);
        var r = await rig.Create().UninstallAsync(CancellationToken.None);
        Assert.True(r.Ok);
        Assert.DoesNotContain("svc:delete", r.Steps.Select(s => s.Name));
    }
}
