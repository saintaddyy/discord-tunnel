using System.IO;
using System.IO.Compression;
using System.Text;
using Tunnel.App.SystemActions;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Updates;
using Tunnel.Platform.Users;

namespace Tunnel.App.Tests.Fakes;

/// <summary>One shared, ordered record of every side effect a test run caused.</summary>
public sealed class Journal
{
    private readonly List<string> entries = [];

    public IReadOnlyList<string> Entries
    {
        get { lock (entries) return entries.ToList(); }
    }

    public void Add(string entry)
    {
        lock (entries) entries.Add(entry);
    }

    public int IndexOf(string entry) => Entries.ToList().IndexOf(entry);
}

public sealed class FakeDefender(Journal j) : IDefender
{
    public bool Fail { get; set; }

    public void AddExclusion(string path)
    {
        if (Fail) throw new DefenderUnavailableException("third-party antivirus");
        j.Add("defender:add");
        Paths.Add(path);
    }

    public void RemoveExclusion(string path)
    {
        if (Fail) throw new DefenderUnavailableException("third-party antivirus");
        j.Add("defender:remove");
    }

    public List<string> Paths { get; } = [];
}

public sealed class FakeServiceInstaller(Journal j) : IServiceInstaller
{
    public bool Installed { get; set; }
    public int Creates { get; private set; }
    public int Updates { get; private set; }
    public bool FailStart { get; set; }

    public bool Exists() => Installed;

    public void CreateOrUpdate(string exePath)
    {
        j.Add("svc:create");
        if (Installed) Updates++; else Creates++;
        Installed = true;
    }

    public void Start()
    {
        if (FailStart) throw new InvalidOperationException("start failed");
        j.Add("svc:start");
    }

    public void Stop() => j.Add("svc:stop");

    public void Delete()
    {
        j.Add("svc:delete");
        Installed = false;
    }
}

public sealed class FakeCloser(Journal j) : IDiscordCloser
{
    public List<DiscordVariant> Running { get; } = [];

    public IReadOnlyCollection<DiscordVariant> RunningFor(string sid) => Running.ToList();

    public void CloseAll(string sid)
    {
        j.Add("close");
        Running.Clear();
    }
}

public sealed class FakeLauncher(Journal j) : IDiscordLauncher
{
    public List<DiscordVariant> Launched { get; } = [];

    public bool Launch(InteractiveUserInfo user, DiscordVariant v)
    {
        j.Add("launch");
        Launched.Add(v);
        return true;
    }
}

public sealed class FakeShortcuts(Journal j) : IShortcuts
{
    public void CreateAllUsers(string name, string target) => j.Add("shortcut");

    public void RemoveAllUsers(string name) => j.Add("shortcut:remove");
}

/// <summary>Runs the action directly, recording the SID; <see cref="Inside"/> tells code it runs "as the user".</summary>
public sealed class DirectUserContext : IUserContext
{
    [ThreadStatic] private static string? current;

    public static string? Inside => current;

    public HashSet<string> NotLoggedOn { get; } = [];

    public List<string> Sids { get; } = [];

    public T RunAs<T>(string sid, Func<T> action)
    {
        if (NotLoggedOn.Contains(sid))
            throw new UserNotLoggedOnException(sid);
        Sids.Add(sid);
        var before = current;
        current = sid;
        try { return action(); }
        finally { current = before; }
    }
}

/// <summary>
/// A tiny zapret release zip (one top-level folder, like flowseal's zip, with the files the release validator requires), its
/// SHA-256 as the embedded pin, and a mod zip.
/// </summary>
public sealed class FakePayload : IPayload
{
    public static readonly byte[] WinwsBytes = Encoding.ASCII.GetBytes("bundled winws");
    public static readonly byte[] ServiceBytes = Encoding.ASCII.GetBytes("service exe");

    /// <summary>Relative path → content of every file in the fake release.</summary>
    public static readonly IReadOnlyList<(string Path, byte[] Data)> ReleaseFiles =
    [
        ("bin/winws.exe", WinwsBytes),
        ("bin/WinDivert.dll", "windivert dll"u8.ToArray()),
        ("bin/WinDivert64.sys", "windivert sys"u8.ToArray()),
        ("lists/list-general.txt", "discord.com\n"u8.ToArray()),
        ("general.bat", "@echo off"u8.ToArray()),
    ];

    public static readonly byte[] ReleaseZip =
        Zip([.. ReleaseFiles.Select(f => ("zapret-discord-youtube-1.10.4/" + f.Path, f.Data))]).ToArray();

    public static readonly string ReleaseSha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(ReleaseZip));

    /// <summary>Writes the release files into <paramref name="dir"/> as an earlier install would have.</summary>
    public static void WriteRelease(string dir)
    {
        foreach (var (path, data) in ReleaseFiles)
        {
            var full = Path.Combine(dir, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data);
        }
    }

    public string ZapretVersion => "1.10.4";

    public string ZapretSha256 { get; set; } = ReleaseSha256;

    public Stream ServiceExe() => new MemoryStream(ServiceBytes);

    public Stream ModZip() => Zip(("loader.js", "// loader"u8.ToArray()), ("main.js", "// main"u8.ToArray()));

    public static MemoryStream Zip(params (string Name, byte[] Data)[] files)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in files)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(data);
            }
        }
        ms.Position = 0;
        return ms;
    }
}

/// <summary>Serves <see cref="Bytes"/> (the fake release by default) or throws <see cref="Failure"/>; no network.</summary>
public sealed class FakeZapretDownloader : IZapretDownloader
{
    public byte[] Bytes { get; set; } = FakePayload.ReleaseZip;
    public Exception? Failure { get; set; }
    public List<Uri> Urls { get; } = [];

    public Task<string> DownloadAsync(Uri url, string path, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        Urls.Add(url);
        if (Failure is not null)
            throw Failure;
        File.WriteAllBytes(path, Bytes);
        progress?.Report(new DownloadProgress(Bytes.Length, Bytes.Length));
        return Task.FromResult(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Bytes)));
    }
}

public sealed class FakeVerifier : IAuthenticodeVerifier
{
    public bool Valid { get; set; } = true;
    public List<string> Checked { get; } = [];

    public bool IsValid(string filePath)
    {
        Checked.Add(filePath);
        return Valid && File.Exists(filePath);
    }
}

/// <summary>One supported strategy for any folder.</summary>
public sealed class FakeCatalog : IStrategyCatalog
{
    public IReadOnlyList<StrategyInfo> Load(string versionDir, HostlistOptions options) =>
        [new StrategyInfo("general", "general.bat", true, null, new WinwsLaunch(Path.Combine(versionDir, "bin", "winws.exe"), [], Path.Combine(versionDir, "bin")))];
}

public sealed class SyncProgress<T> : IProgress<T>
{
    public List<T> Reports { get; } = [];

    public void Report(T value)
    {
        lock (Reports) Reports.Add(value);
    }
}
