using System.IO;
using System.IO.Compression;
using System.Text;
using Tunnel.App.SystemActions;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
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

/// <summary>A tiny zapret release (one top-level folder, like flowseal's zip) and a mod zip.</summary>
public sealed class FakePayload : IPayload
{
    public static readonly byte[] WinwsBytes = Encoding.ASCII.GetBytes("bundled winws");
    public static readonly byte[] ServiceBytes = Encoding.ASCII.GetBytes("service exe");

    public string ZapretVersion => "1.10.4";

    public int ZapretOpened { get; private set; }

    public Stream ServiceExe() => new MemoryStream(ServiceBytes);

    public Stream ZapretZip()
    {
        ZapretOpened++;
        return Zip(("zapret-discord-youtube-1.10.4/bin/winws.exe", WinwsBytes), ("zapret-discord-youtube-1.10.4/general.bat", "@echo off"u8.ToArray()));
    }

    public Stream ModZip() => Zip(("loader.js", "// loader"u8.ToArray()), ("main.js", "// main"u8.ToArray()));

    private static MemoryStream Zip(params (string Name, byte[] Data)[] files)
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

public sealed class SyncProgress<T> : IProgress<T>
{
    public List<T> Reports { get; } = [];

    public void Report(T value)
    {
        lock (Reports) Reports.Add(value);
    }
}
