using Microsoft.Extensions.Logging;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Injection;

namespace Tunnel.Platform.Injection;

/// <summary>
/// Re-patches Discord's core-module <c>index.js</c> after Discord updates (spec 7.1 "Injector watchdog").
/// Watches every registered user's Discord roots; all file access runs while impersonating that user.
/// Never restarts Discord (spec 7.1, 11.1 Q6).
/// </summary>
public sealed class InjectionWatchdog : IDisposable
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan DefaultSafetyInterval = TimeSpan.FromMinutes(10);
    private const string IndexSuffix = @"\discord_desktop_core\index.js";

    private readonly IUserContext users;
    private readonly Func<IReadOnlyList<UserRegistration>> registrations;
    private readonly ILogger<InjectionWatchdog> log;
    private readonly TimeSpan debounce;
    private readonly TimeSpan safetyInterval;

    private readonly object gate = new();
    private readonly object checkGate = new();
    private readonly Dictionary<(string Sid, string Root), FileSystemWatcher> watchers = new();
    private readonly Dictionary<string, Timer> debounceTimers = new(StringComparer.OrdinalIgnoreCase);
    private Timer? safetyTimer;
    private bool disposed;

    public InjectionWatchdog(IUserContext users, Func<IReadOnlyList<UserRegistration>> registrations, ILogger<InjectionWatchdog> log)
        : this(users, registrations, log, DefaultDebounce, DefaultSafetyInterval)
    {
    }

    public InjectionWatchdog(IUserContext users, Func<IReadOnlyList<UserRegistration>> registrations, ILogger<InjectionWatchdog> log,
        TimeSpan debounce, TimeSpan safetyInterval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(debounce, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(safetyInterval, TimeSpan.Zero);
        this.users = users;
        this.registrations = registrations;
        this.log = log;
        this.debounce = debounce;
        this.safetyInterval = safetyInterval;
    }

    public void Start()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (safetyTimer is not null)
                return;
            RefreshWatchers();
            safetyTimer = new Timer(_ => OnSafetyTick(), null, safetyInterval, safetyInterval);
        }
    }

    /// <summary>Checks every registered user (also called by the service on each Discord process start).</summary>
    public void CheckAll()
    {
        foreach (var u in SafeRegistrations())
            CheckUser(u);
    }

    /// <summary>Patches the user's registered variants as that user; null when the user is not logged on or the check failed.</summary>
    public InjectionReport? CheckUser(UserRegistration u)
    {
        ArgumentNullException.ThrowIfNull(u);
        lock (checkGate)
        {
            try
            {
                var report = users.RunAs(u.Sid, () =>
                    Injector.PatchAll(u.LocalAppData, TunnelPaths.User.LoaderPath(u.LocalAppData), u.Variants));
                LogReport(u, report);
                return report;
            }
            catch (UserNotLoggedOnException)
            {
                log.LogDebug("Injection check skipped: user {Sid} is not logged on", u.Sid);
                return null;
            }
            catch (Exception e)
            {
                log.LogError(e, "Injection check failed for user {Sid}", u.Sid);
                return null;
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            safetyTimer?.Dispose();
            foreach (var t in debounceTimers.Values)
                t.Dispose();
            debounceTimers.Clear();
            foreach (var w in watchers.Values)
                w.Dispose();
            watchers.Clear();
        }
    }

    /// <summary>Live folder watchers (tests).</summary>
    internal int WatcherCount
    {
        get
        {
            lock (gate)
                return watchers.Count;
        }
    }

    /// <summary>A path segment starting with <c>app-</c>, or a core-module <c>index.js</c>.</summary>
    internal static bool IsRelevant(string root, string? fullPath)
    {
        if (string.IsNullOrEmpty(fullPath))
            return false;
        if (fullPath.EndsWith(IndexSuffix, StringComparison.OrdinalIgnoreCase))
            return true;
        var relative = Path.GetRelativePath(root, fullPath);
        return relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(s => s.StartsWith(DiscordLocator.AppPrefix, StringComparison.OrdinalIgnoreCase));
    }

    private void OnSafetyTick()
    {
        try
        {
            lock (gate)
            {
                if (disposed)
                    return;
                RefreshWatchers();
            }
            CheckAll();
        }
        catch (Exception e)
        {
            log.LogError(e, "Injection safety check failed");
        }
    }

    private IReadOnlyList<UserRegistration> SafeRegistrations()
    {
        try
        {
            return registrations() ?? [];
        }
        catch (Exception e)
        {
            log.LogError(e, "Reading user registrations failed");
            return [];
        }
    }

    /// <summary>Creates watchers for registered roots that exist and drops the rest. Caller holds <see cref="gate"/>.</summary>
    private void RefreshWatchers()
    {
        var wanted = new HashSet<(string Sid, string Root)>();
        foreach (var u in SafeRegistrations())
        {
            foreach (var v in u.Variants.Distinct())
            {
                var root = DiscordLocator.Root(u.LocalAppData, v);
                if (Directory.Exists(root))
                    wanted.Add((u.Sid, root));
            }
        }

        foreach (var key in watchers.Keys.Where(k => !wanted.Contains(k)).ToList())
        {
            watchers[key].Dispose();
            watchers.Remove(key);
        }

        foreach (var key in wanted.Where(k => !watchers.ContainsKey(k)))
        {
            try
            {
                watchers[key] = CreateWatcher(key.Sid, key.Root);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                log.LogWarning(e, "Cannot watch {Root}", key.Root);
            }
        }
    }

    private FileSystemWatcher CreateWatcher(string sid, string root)
    {
        var w = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite,
            InternalBufferSize = 64 * 1024,
        };
        FileSystemEventHandler onChange = (_, e) =>
        {
            if (IsRelevant(root, e.FullPath))
                Schedule(sid, debounce);
        };
        w.Created += onChange;
        w.Changed += onChange;
        w.Deleted += onChange;
        w.Renamed += (_, e) =>
        {
            if (IsRelevant(root, e.FullPath) || IsRelevant(root, e.OldFullPath))
                Schedule(sid, debounce);
        };
        w.Error += (_, e) =>
        {
            var error = e.GetException();
            log.LogWarning(error, "Watcher error on {Root}; checking now", root);
            if (error is not InternalBufferOverflowException)
            {
                // Anything but an overflow ends the watching (the folder was deleted: a Discord reinstall). Forget this watcher,
                // or the entry would keep a new one from ever being created for the folder that comes back.
                lock (gate)
                {
                    if (!disposed && watchers.TryGetValue((sid, root), out var current) && ReferenceEquals(current, w))
                    {
                        watchers.Remove((sid, root));
                        w.Dispose();
                        RefreshWatchers();   // at once if the folder is already back, else at the next safety tick
                    }
                }
            }
            Schedule(sid, TimeSpan.Zero);
        };
        w.EnableRaisingEvents = true;
        return w;
    }

    private void Schedule(string sid, TimeSpan delay)
    {
        lock (gate)
        {
            if (disposed)
                return;
            if (!debounceTimers.TryGetValue(sid, out var timer))
            {
                timer = new Timer(_ => OnDebounced(sid), null, Timeout.Infinite, Timeout.Infinite);
                debounceTimers[sid] = timer;
            }
            timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDebounced(string sid)
    {
        lock (gate)
        {
            if (disposed)
                return;
        }
        var u = SafeRegistrations().FirstOrDefault(r => string.Equals(r.Sid, sid, StringComparison.OrdinalIgnoreCase));
        if (u is not null)
            CheckUser(u);
    }

    private void LogReport(UserRegistration u, InjectionReport report)
    {
        foreach (var f in report.Files)
        {
            switch (f.Outcome)
            {
                case FileOutcome.Patched:
                    log.LogInformation("Patched {Path} for user {Sid}", f.Path, u.Sid);
                    break;
                case FileOutcome.Error:
                    log.LogWarning("Could not patch {Path} for user {Sid}: {Detail}", f.Path, u.Sid, f.Detail);
                    break;
            }
        }
        foreach (var w in report.Warnings)
            log.LogDebug("Injection warning for user {Sid}: {Warning}", u.Sid, w);
    }
}
