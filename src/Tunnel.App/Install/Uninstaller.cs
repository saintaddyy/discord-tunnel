using System.IO;
using Tunnel.App.SystemActions;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Injection;
using Tunnel.Core.Storage;
using Tunnel.Core.Zapret;
using Tunnel.Platform.Services;
using Tunnel.Platform.Zapret;

namespace Tunnel.App.Install;

public sealed record UninstallStepResult(string Name, bool Ok, string? Detail);

/// <param name="RebootNeeded">Some files were in use and are deleted at the next restart.</param>
public sealed record UninstallResult(IReadOnlyList<UninstallStepResult> Steps, bool RebootNeeded)
{
    public bool Ok => Steps.All(s => s.Ok);
}

public interface IUninstaller
{
    Task<UninstallResult> UninstallAsync(CancellationToken ct);
}

/// <summary>
/// Uninstall (spec 7.4): stop + delete the service → kill Tunnel's own winws → stop an idle WinDivert → unpatch every registered
/// user's index.js → remove the Defender exclusion (only if Tunnel added it) → restore TCP timestamps → delete each user's
/// <c>%LOCALAPPDATA%\Tunnel</c> → remove the shortcut → delete <c>%ProgramData%\Tunnel</c>. A failing step is recorded and the
/// next step still runs.
/// <para>
/// Uninstall is normally started from the installed <c>%ProgramData%\Tunnel\Tunnel.exe</c>, which cannot delete itself while it
/// runs. A file in use is therefore moved out to <c>&lt;Windows&gt;\Temp</c> under a unique name (a running exe can be
/// renamed) and that copy is deleted at the next restart: the Tunnel folder is gone at once, and the pending delete can
/// never hit the files of a later reinstall. Only if the move fails is the file left in place for the restart.
/// </para>
/// </summary>
public sealed class Uninstaller(TunnelPaths paths, IServiceInstaller svc, IServiceControl svcControl, IConflictScanner scanner,
    IDefender defender, ITcpTimestamps tcp, IShortcuts shortcuts, IUserContext users, Func<string, int> killLeftovers,
    Action<string>? scheduleDeleteOnReboot = null, string? parkingDir = null,
    Func<(string Sid, string LocalAppData)?>? sessionUser = null, Func<string, bool>? isFolderLocked = null) : IUninstaller
{
    public const string ParkedPrefix = "Tunnel-removed-";

    private readonly Action<string> schedule = scheduleDeleteOnReboot ?? ScheduleWithMoveFileEx;

    /// <summary>Not writable by standard users for files they did not create, and on the system drive like <c>%ProgramData%</c>.</summary>
    private readonly string parking = parkingDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");

    public Task<UninstallResult> UninstallAsync(CancellationToken ct) => Task.Run(() => Run(ct), ct);

    private UninstallResult Run(CancellationToken ct)
    {
        var steps = new List<UninstallStepResult>();
        var reboot = false;

        void Step(string name, Action action)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                action();
                steps.Add(new UninstallStepResult(name, true, null));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                steps.Add(new UninstallStepResult(name, false, InstallLog.Describe(e)));
            }
        }

        // Read everything needed later before anything is deleted (a corrupt file → defaults, nothing to undo).
        TunnelConfig config;
        TunnelState state;
        try
        {
            config = new JsonFileStore<TunnelConfig>(paths.ConfigFile, TunnelConfig.Default).Load();
            state = new JsonFileStore<TunnelState>(paths.StateFile, TunnelState.Default).Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            config = TunnelConfig.Default;
            state = TunnelState.Default;
            steps.Add(new UninstallStepResult("read", false, InstallLog.Describe(e)));
        }
        var registered = config.Users.Where(u => u is not null).ToList();
        // The user who runs the uninstaller is cleaned up even when config.json is damaged or gone and names nobody:
        // unpatching only ever removes Tunnel's own line, and the profile folder is removed only if it holds Tunnel's loader.
        var extra = UnregisteredSessionUser(registered);

        // If the service list cannot be read, stop and delete are tried anyway (each is a recorded step; the rest still runs).
        var serviceThere = true;
        try
        {
            serviceThere = svc.Exists();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            steps.Add(new UninstallStepResult("svc:query", false, InstallLog.Describe(e)));
        }
        if (serviceThere)
        {
            Step("svc:stop", svc.Stop);
            Step("svc:delete", svc.Delete);
        }
        Step("kill", () => killLeftovers(paths.ZapretDir));
        Step("windivert", () => WinDivertCleanup.StopIfIdle(svcControl, scanner));

        foreach (var u in registered)
            Step("unpatch:" + u.Sid, () => Unpatch(u.Sid, u.LocalAppData));
        if (extra is { } x)
            Step("unpatch:" + x.Sid, () => Unpatch(x.Sid, x.LocalAppData));

        if (state.DefenderExclusionAdded)
            Step("defender:remove", () => defender.RemoveExclusion(paths.ZapretDir));
        Step("tcp:restore", () => TcpTimestampsGuard.Restore(tcp, state));

        foreach (var u in registered)
            Step("rm:mod:" + u.Sid, () => RemoveUserFolder(u.Sid, u.LocalAppData));
        if (extra is { } y && File.Exists(TunnelPaths.User.LoaderPath(y.LocalAppData)))
            Step("rm:mod:" + y.Sid, () => RemoveUserFolder(y.Sid, y.LocalAppData));

        Step("shortcut:remove", () => shortcuts.RemoveAllUsers("Tunnel"));
        Step("rm:root", () =>
        {
            if (!Directory.Exists(paths.Root))
                return;
            LeaveFolder(paths.Root);
            TreeCleaner.DeleteTree(paths.Root, path =>
            {
                if (Park(path) is { } parked)
                {
                    schedule(parked);   // out of the way now, deleted at the next restart; nothing left for the user to wait for
                    return;
                }
                schedule(path);
                reboot = true;
            });
        });

        LogFailures(steps);
        return new UninstallResult(steps, reboot);
    }

    /// <summary>
    /// Failed steps go to <c>logs\install.log</c> only while the Tunnel folder is still there and locked: a removed folder is never
    /// recreated for a log, and an elevated write never goes into a folder a user could have prepared.
    /// </summary>
    private void LogFailures(List<UninstallStepResult> steps)
    {
        if (isFolderLocked is null || steps.All(s => s.Ok))
            return;
        try
        {
            var root = new DirectoryInfo(paths.Root);
            if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint) || !isFolderLocked(paths.Root))
                return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or System.Security.Principal.IdentityNotMappedException)
        {
            return;
        }
        var now = DateTimeOffset.Now;
        foreach (var s in steps.Where(s => !s.Ok))
            InstallLog.Append(paths.LogsDir, InstallLog.FormatLine(now, "Uninstall:" + s.Name, "uninstall", s.Detail));
    }

    private (string Sid, string LocalAppData)? UnregisteredSessionUser(List<UserRegistration> registered)
    {
        try
        {
            return sessionUser?.Invoke() is { } s && !string.IsNullOrEmpty(s.Sid) && Path.IsPathFullyQualified(s.LocalAppData)
                && !registered.Any(u => string.Equals(u.Sid, s.Sid, StringComparison.OrdinalIgnoreCase))
                ? s
                : null;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Unpatch(string sid, string localAppData)
    {
        InjectionReport report;
        try
        {
            report = users.RunAs(sid, () => Injector.UnpatchAll(localAppData));
        }
        catch (UserNotLoggedOnException)
        {
            // No token: unpatch as the admin, but only when nothing on the way is a junction or symlink.
            var files = DiscordLocator.Find(localAppData).SelectMany(i => i.IndexFiles).ToList();
            if (!ReparseGuard.PathIsClean(localAppData) || !files.All(ReparseGuard.PathIsClean))
                throw new IOException("A reparse point is on the way to this user's Discord files; not unpatching with admin rights.");
            report = Injector.UnpatchAll(localAppData);
        }
        var errors = report.Files.Where(f => f.Outcome == FileOutcome.Error).ToList();
        if (errors.Count > 0)
            throw new IOException(string.Join("; ", errors.Select(f => f.Path + ": " + f.Detail)));
    }

    private void RemoveUserFolder(string sid, string localAppData)
    {
        var dir = Path.Combine(localAppData, "Tunnel");
        try
        {
            users.RunAs(sid, () =>
            {
                TreeCleaner.DeleteTree(dir);
                return true;
            });
        }
        catch (UserNotLoggedOnException)
        {
            if (!ReparseGuard.PathIsClean(dir))
                throw new IOException($"'{dir}' passes through a reparse point; not deleting with admin rights.");
            TreeCleaner.DeleteTree(dir);
        }
    }

    /// <summary>Moves a file that is in use out of the Tunnel folder; null when it is a folder or cannot be moved.</summary>
    private string? Park(string path)
    {
        if (!File.Exists(path))
            return null;
        var target = Path.Combine(parking, ParkedPrefix + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Move(path, target);
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another volume: the move became copy + delete and the delete failed. Do not leave the copy behind.
            try
            {
                if (File.Exists(target) && File.Exists(path))
                    File.Delete(target);
            }
            catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException)
            {
            }
            return null;
        }
    }

    /// <summary>The Start-menu shortcut starts Tunnel.exe in its own folder; a current directory inside the folder would keep it alive.</summary>
    private static void LeaveFolder(string root)
    {
        try
        {
            var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if ((Path.GetFullPath(Environment.CurrentDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar)
                .StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                Environment.CurrentDirectory = Environment.SystemDirectory;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private static void ScheduleWithMoveFileEx(string path)
    {
        if (!NativeMethods.MoveFileEx(path, null, NativeMethods.MoveFileDelayUntilReboot))
            throw new IOException($"Could not schedule '{path}' for deletion at restart.");
    }
}
