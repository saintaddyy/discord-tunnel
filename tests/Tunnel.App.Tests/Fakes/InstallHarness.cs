using System.IO;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using Tunnel.App.Install;
using Tunnel.Contracts;
using Tunnel.Contracts.Protocol;
using Tunnel.Platform.Users;

namespace Tunnel.App.Tests.Fakes;

/// <summary>
/// A temp <see cref="TunnelPaths"/> root (not created yet), a fake user profile with a stock Discord tree, and every system
/// action faked into one <see cref="Journal"/>. Nothing real is installed, started or changed.
/// </summary>
public sealed class InstallHarness : IDisposable
{
    public static byte[] StockBytes { get; } = new UTF8Encoding(false).GetBytes(TunnelConstants.StockIndexLine);

    private readonly string temp = Directory.CreateTempSubdirectory("tunnel-m11-").FullName;

    /// <summary>The temp folder everything of this harness lives in.</summary>
    public string Temp => temp;

    /// <summary>Called by the fake "apply ACL" before it reports the folder as locked (a test plants files here to act as a racing user).</summary>
    public Action<string>? BeforeLock { get; set; }

    public Journal Journal { get; } = new();
    public TunnelPaths Paths { get; }
    public FakeDefender Defender { get; }
    public FakeServiceInstaller Service { get; }
    public FakeCloser Closer { get; }
    public FakeLauncher Launcher { get; }
    public FakeShortcuts Shortcuts { get; }
    public DirectUserContext Users { get; } = new();
    public FakePayload Payload { get; } = new();
    public FakeZapretDownloader Downloader { get; } = new();
    public FakeVerifier Verifier { get; } = new();
    public FakeControlClient Client { get; }
    public FakeTimeProvider Time { get; } = new();
    public string OwnExe { get; }
    public bool RootLocked { get; set; }
    public Exception? AclFailure { get; set; }
    public List<string> AclCalls { get; } = [];

    public InstallHarness()
    {
        Paths = new TunnelPaths(Path.Combine(temp, "ProgramData", "Tunnel"));
        Directory.CreateDirectory(Path.Combine(temp, "ProgramData"));
        Defender = new FakeDefender(Journal);
        Service = new FakeServiceInstaller(Journal);
        Closer = new FakeCloser(Journal);
        Launcher = new FakeLauncher(Journal);
        Shortcuts = new FakeShortcuts(Journal);
        Client = new FakeControlClient(Journal);
        OwnExe = Path.Combine(temp, "Downloads", "Tunnel.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(OwnExe)!);
        File.WriteAllBytes(OwnExe, "installer exe"u8.ToArray());
        UserA = MakeUser("S-1-5-21-100", "anna");
        UserB = MakeUser("S-1-5-21-200", "boris");
    }

    public InteractiveUserInfo UserA { get; }
    public InteractiveUserInfo UserB { get; }

    public InteractiveUserInfo MakeUser(string sid, string name)
    {
        var profile = Path.Combine(temp, "Users", name);
        var u = new InteractiveUserInfo(sid, @"PC\" + name, Path.Combine(profile, "AppData", "Local"), Path.Combine(profile, "Desktop"),
            Path.Combine(profile, "AppData", "Roaming"));
        Directory.CreateDirectory(u.LocalAppData);
        Directory.CreateDirectory(u.Desktop);
        return u;
    }

    /// <summary>Stock <c>index.js</c> for one variant of a user.</summary>
    public string AddDiscord(InteractiveUserInfo u, string folder = "Discord", string app = "1.0.9200", int core = 1, byte[]? content = null)
    {
        var dir = Path.Combine(u.LocalAppData, folder, "app-" + app, "modules", $"discord_desktop_core-{core}", "discord_desktop_core");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "index.js");
        File.WriteAllBytes(file, content ?? StockBytes);
        return file;
    }

    /// <summary>The zapret step over the fake downloader, verifier and catalog (no network).</summary>
    public ZapretSetup Zapret() => new(Paths, Downloader, Verifier, new FakeCatalog());

    public Installer CreateInstaller() =>
        new(Paths, Payload, Zapret(), Defender, Service, Closer, Launcher, Shortcuts, Users, () => Client,
            dir =>
            {
                AclCalls.Add(dir);
                if (AclFailure is not null) throw AclFailure;
                BeforeLock?.Invoke(dir);
                Journal.Add("acl");
                RootLocked = true;
            },
            _ => RootLocked, Time, OwnExe, Journal.Add);

    public static InstallOptions Options(InteractiveUserInfo u, bool defender = true, bool confirm = true, params DiscordVariant[] variants) =>
        new(u, variants.Length == 0 ? [DiscordVariant.Stable] : variants, defender, confirm);

    public async Task<InstallResult> InstallAsync(InstallOptions o, Installer? installer = null)
    {
        var r = await (installer ?? CreateInstaller()).InstallAsync(o, new SyncProgress<InstallProgress>(), CancellationToken.None);
        return r;
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(temp, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
