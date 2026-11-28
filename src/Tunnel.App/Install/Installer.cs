using System.IO;
using Tunnel.App.SystemActions;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Control;
using Tunnel.Core.Injection;
using Tunnel.Core.Storage;
using Tunnel.Core.Updates;

namespace Tunnel.App.Install;

/// <summary>What the install page needs from the orchestrator (a fake in the view-model tests).</summary>
public interface IInstaller
{
    Task<InstallResult> InstallAsync(InstallOptions o, IProgress<InstallProgress> progress, CancellationToken ct);

    Task<InstallResult> ContinueAsync(IProgress<InstallProgress> progress, CancellationToken ct);

    /// <summary>Stops one conflict reported by the paused install; returns the conflicts that are left.</summary>
    Task<IReadOnlyList<ConflictInfo>> StopConflictAsync(string conflictId, CancellationToken ct);
}

/// <summary>
/// Install / Repair (spec 7.4), run by the elevated Tunnel.exe. Order: close Discord (asked) → Defender exclusion for the zapret
/// folder → create + lock <c>%ProgramData%\Tunnel</c> (purging a pre-existing, unlocked folder) → stop the old service → copy
/// service, app and zapret → mod into the user's profile (impersonated) → config → register + start the service + shortcut →
/// conflict check (pauses) → probe → patch index.js (impersonated) → start Discord. Running it again is Repair (idempotent).
/// </summary>
public sealed class Installer(TunnelPaths paths, IPayload payload, IDefender defender, IServiceInstaller svc, IDiscordCloser closer,
    IDiscordLauncher launcher, IShortcuts shortcuts, IUserContext users, Func<IControlClient> client, Action<string> applyFolderAcl,
    Func<string, bool> isFolderLocked, TimeProvider time, string? ownExePath = null, Action<string>? log = null) : IInstaller
{
    public const string StagingFolderName = "_staging";

    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(5);

    private readonly string? ownExe = ownExePath ?? Environment.ProcessPath;
    private readonly Action<string> trace = log ?? (_ => { });

    private InstallOptions? options;
    private IReadOnlyCollection<DiscordVariant> wasRunning = [];
    private readonly List<string> warnings = [];
    private IControlClient? connection;

    /// <summary>True once <see cref="CreateLockedRoot"/> succeeded in this run: the folder is locked and holds nothing planted.</summary>
    private bool rootIsOurs;

    private string Staging => Path.Combine(paths.Root, StagingFolderName);

    public async Task<InstallResult> InstallAsync(InstallOptions o, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        options = o;
        warnings.Clear();
        rootIsOurs = false;
        await DisposeConnectionAsync().ConfigureAwait(false);

        if (o.Variants.Count == 0)
            return Fail(InstallErrors.NoVariants);

        // CloseDiscord: never anything changed before the user agreed.
        wasRunning = closer.RunningFor(o.User.Sid);
        if (wasRunning.Count > 0)
        {
            if (!o.CloseDiscordConfirmed)
                return Fail(InstallErrors.DiscordRunning);
            Report(progress, InstallStep.CloseDiscord);
            closer.CloseAll(o.User.Sid);
        }

        // DefenderExclusion before any zapret file exists (decision 16).
        var defenderAdded = false;
        if (o.AddDefenderExclusion)
        {
            Report(progress, InstallStep.DefenderExclusion);
            try
            {
                defender.AddExclusion(paths.ZapretDir);
                defenderAdded = true;
            }
            catch (DefenderUnavailableException)
            {
                warnings.Add(InstallWarnings.DefenderUnavailable);
            }
        }

        Report(progress, InstallStep.CreateFolder);
        if (CreateLockedRoot() is { } folderError)
            return FailEarly(folderError.Code, defenderAdded, nameof(InstallStep.CreateFolder), folderError.Error);
        rootIsOurs = true;

        try
        {
            if (svc.Exists())
                svc.Stop();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception)
        {
            return FailEarly(InstallErrors.Service, defenderAdded, "StopService", e);
        }

        Report(progress, InstallStep.CopyFiles);
        try
        {
            ResetStaging();
            CopyFiles();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return FailEarly(InstallErrors.CopyFailed, defenderAdded, nameof(InstallStep.CopyFiles), e);
        }
        catch (InvalidOperationException e)
        {
            return FailEarly(InstallErrors.Payload, defenderAdded, nameof(InstallStep.CopyFiles), e);
        }

        Report(progress, InstallStep.InstallMod);
        try
        {
            InstallMod(o);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or UserNotLoggedOnException or InvalidOperationException)
        {
            return FailEarly(InstallErrors.ModInstall, defenderAdded, nameof(InstallStep.InstallMod), e);
        }
        finally
        {
            TryDeleteStaging();
        }

        Report(progress, InstallStep.WriteConfig);
        try
        {
            WriteConfig(o, defenderAdded);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return FailEarly(InstallErrors.Config, defenderAdded, nameof(InstallStep.WriteConfig), e);
        }

        Report(progress, InstallStep.RegisterService);
        try
        {
            svc.CreateOrUpdate(paths.ServiceExe);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            return Fail(InstallErrors.Service, "RegisterService", e);
        }
        try
        {
            svc.Start();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            return Fail(InstallErrors.Service, "StartService", e);
        }
        try
        {
            shortcuts.CreateAllUsers("Tunnel", paths.AppExe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            warnings.Add(InstallWarnings.ShortcutFailed);
        }

        return await CheckConflictsThenFinishAsync(progress, ct).ConfigureAwait(false);
    }

    public Task<InstallResult> ContinueAsync(IProgress<InstallProgress> progress, CancellationToken ct) =>
        options is null ? Task.FromResult(Fail(InstallErrors.NotStarted)) : CheckConflictsThenFinishAsync(progress, ct);

    public async Task<IReadOnlyList<ConflictInfo>> StopConflictAsync(string conflictId, CancellationToken ct)
    {
        var c = connection ?? throw new InvalidOperationException("Not connected to the service");
        var status = await c.SendAsync(Commands.StopConflict, new StopConflictArgs(conflictId), ct).ConfigureAwait(false);
        return status.Conflicts;
    }

    // ---------- folder ----------

    /// <summary>
    /// Makes <c>%ProgramData%\Tunnel</c> a locked folder of our own. Returns an error code or null.
    /// <para>
    /// Any user can create that folder before the install and own it (wave-2 review). Such a folder is never adopted: locking it
    /// in place is not enough, because a handle its creator opened earlier may still rewrite the ACL afterwards, and whatever is
    /// inside was planted. It is locked (nothing new can be added), emptied, removed, and a new folder is created; "already
    /// exists" at that point means someone is racing the install, and it stops. A new folder carries ProgramData's inherited
    /// ACL (users may create files in it) until the lock is applied, so anything that appeared in between is removed as well.
    /// Only a folder that was already locked (Repair, second Windows user) keeps its content.
    /// </para>
    /// </summary>
    private StepFailure? CreateLockedRoot()
    {
        var root = paths.Root;
        try
        {
            var info = new DirectoryInfo(root);
            if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                info.Delete();   // the link itself, never its target
            else if (File.Exists(root))
                File.Delete(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new StepFailure(InstallErrors.FolderNotClean, e);
        }

        var wasLocked = Directory.Exists(root) && isFolderLocked(root);
        trace("mkdir");
        try
        {
            if (!wasLocked)
            {
                if (Directory.Exists(root))
                {
                    if (ApplyAcl(root) is { } notLocked)
                        return notLocked;
                    trace("purge");
                    TreeCleaner.DeleteContents(root, takeControl: applyFolderAcl);
                    Directory.Delete(root);
                }
                if (!CreateNewFolder(root))
                    return new StepFailure(InstallErrors.FolderNotClean, new IOException($"'{root}' appeared again while it was being recreated."));
            }
            if (ApplyAcl(root) is { } error)
                return error;
            if (!wasLocked)
                TreeCleaner.DeleteContents(root, takeControl: applyFolderAcl);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or System.Security.Principal.IdentityNotMappedException)
        {
            return new StepFailure(InstallErrors.FolderNotClean, e);
        }
        return null;
    }

    private StepFailure? ApplyAcl(string dir)
    {
        try
        {
            applyFolderAcl(dir);
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or IOException or System.Security.Principal.IdentityNotMappedException)
        {
            return new StepFailure(InstallErrors.FolderAcl, e);
        }
    }

    /// <summary>Creates the folder; false when something with that name already exists (<c>Directory.CreateDirectory</c> cannot tell).</summary>
    internal static bool CreateNewFolder(string path)
    {
        if (NativeMethods.CreateDirectory(path, 0))
            return true;
        var error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
        return error switch
        {
            NativeMethods.ErrorAlreadyExists => false,
            // Also what a folder that is still being deleted answers (someone holds a handle to the one just removed).
            NativeMethods.ErrorAccessDenied => throw new UnauthorizedAccessException($"Cannot create '{path}'."),
            _ => throw new IOException($"Cannot create '{path}': {new System.ComponentModel.Win32Exception(error).Message}"),
        };
    }

    // ---------- files ----------

    private void ResetStaging()
    {
        TreeCleaner.DeleteTree(Staging);
        Directory.CreateDirectory(Staging);
    }

    private void TryDeleteStaging()
    {
        try
        {
            TreeCleaner.DeleteTree(Staging);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void CopyFiles()
    {
        Directory.CreateDirectory(paths.BinDir);
        using (var s = payload.ServiceExe())
            FileReplace.Write(s, paths.ServiceExe);
        trace("copy:service");

        if (ownExe is not null && !SamePath(ownExe, paths.AppExe))
        {
            using (var s = new FileStream(ownExe, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                FileReplace.Write(s, paths.AppExe);
            trace("copy:app");
        }
        FileReplace.CleanupOldCopies(paths.Root);

        CopyZapret();
    }

    /// <summary>
    /// Unpacks the bundled release next to its place and swaps it in unless that version is already there, file for file. So
    /// Repair brings back files an antivirus removed, and leaves a healthy folder (with its user lists) alone. Everything is
    /// staged inside the zapret folder: only that folder is covered by the Defender exclusion (decision 16), and the zip
    /// holds the same files Defender would flag anywhere else.
    /// </summary>
    private void CopyZapret()
    {
        var versionDir = paths.VersionDir(payload.ZapretVersion);
        var staging = Path.Combine(paths.ZapretDir, StagingFolderName);
        Directory.CreateDirectory(paths.ZapretDir);
        TreeCleaner.DeleteTree(staging);
        Directory.CreateDirectory(staging);
        try
        {
            var zip = Path.Combine(staging, "zapret.zip");
            using (var s = payload.ZapretZip())
                FileReplace.Write(s, zip);
            var fresh = Path.Combine(staging, "files");
            SafeZipExtractor.Extract(zip, fresh);
            if (!ContainsSameFiles(versionDir, fresh))
            {
                TreeCleaner.DeleteTree(versionDir);
                Directory.Move(fresh, versionDir);
                trace("extract:zapret");
            }
        }
        finally
        {
            try
            {
                TreeCleaner.DeleteTree(staging);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>True when every file of <paramref name="fresh"/> is in <paramref name="installed"/> with the same content (more files there are fine).</summary>
    internal static bool ContainsSameFiles(string installed, string fresh)
    {
        if (!Directory.Exists(installed))
            return false;
        foreach (var file in Directory.EnumerateFiles(fresh, "*", SearchOption.AllDirectories))
        {
            var other = new FileInfo(Path.Combine(installed, Path.GetRelativePath(fresh, file)));
            if (!other.Exists || other.Attributes.HasFlag(FileAttributes.ReparsePoint) || other.Length != new FileInfo(file).Length
                || !Hash(file).AsSpan().SequenceEqual(Hash(other.FullName)))
                return false;
        }
        return true;

        static byte[] Hash(string path)
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return System.Security.Cryptography.SHA256.HashData(s);
        }
    }

    /// <summary>Inside the user's impersonation (spec 7.2): the old mod folder goes, the new one is unpacked from the locked staging folder.</summary>
    private void InstallMod(InstallOptions o)
    {
        var zip = Path.Combine(Staging, "mod.zip");
        using (var s = payload.ModZip())
            FileReplace.Write(s, zip);
        users.RunAs(o.User.Sid, () =>
        {
            var mod = TunnelPaths.User.ModDir(o.User.LocalAppData);
            TreeCleaner.DeleteTree(mod);
            SafeZipExtractor.Extract(zip, mod);
            return true;
        });
        trace("mod");
    }

    private void WriteConfig(InstallOptions o, bool defenderAdded)
    {
        var configStore = new JsonFileStore<TunnelConfig>(paths.ConfigFile, TunnelConfig.Default);
        var config = configStore.Load();
        var reg = new UserRegistration(o.User.Sid, o.User.UserName, o.User.LocalAppData, o.User.Desktop,
            o.Variants.Distinct().Order().ToList());
        var list = config.Users.Where(u => u is not null).ToList();
        var i = list.FindIndex(u => string.Equals(u.Sid, reg.Sid, StringComparison.OrdinalIgnoreCase));
        if (i >= 0)
            list[i] = reg;
        else
            list.Add(reg);
        // A version whose folder is gone cannot run (the service would report "files missing" for good): back to the bundled one.
        var active = config.ActiveVersion is { } v && TunnelPaths.IsSafeVersion(v) && Directory.Exists(paths.VersionDir(v))
            ? v
            : payload.ZapretVersion;
        configStore.Save(config with { Users = list, ActiveVersion = active });

        var stateStore = new JsonFileStore<TunnelState>(paths.StateFile, TunnelState.Default);
        var state = stateStore.Load();
        stateStore.Save(state with { DefenderExclusionAdded = state.DefenderExclusionAdded || defenderAdded });
        trace("config");
    }

    // ---------- service conversation ----------

    private async Task<InstallResult> CheckConflictsThenFinishAsync(IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var o = options!;
        Report(progress, InstallStep.ConflictCheck);
        string? best = null;
        var c = await ConnectAsync(ct).ConfigureAwait(false);
        if (c is not null)
        {
            try
            {
                var status = await c.GetStatusAsync(ct).ConfigureAwait(false);
                if (status.Conflicts.Count > 0)
                    return new InstallResult(false, status.Conflicts, null, warnings.ToList(), InstallErrors.Conflicts);

                Report(progress, InstallStep.Probe);
                best = await ProbeAsync(c, progress, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or TimeoutException or InvalidDataException or System.Text.Json.JsonException)
            {
                warnings.Add(InstallWarnings.ServiceNotResponding);
            }
            catch (CommandException e)
            {
                warnings.Add(InstallWarnings.ProbeFailed + e.Code);
            }
        }

        Report(progress, InstallStep.Patch);
        Patch(o);

        Report(progress, InstallStep.LaunchDiscord);
        var toLaunch = o.Variants.Where(wasRunning.Contains).Distinct().Order().ToList();
        if (toLaunch.Count == 0)
            toLaunch = [o.Variants.Order().First()];
        foreach (var v in toLaunch)
        {
            if (!launcher.Launch(o.User, v))
                warnings.Add(InstallWarnings.LaunchFailed + VariantName(v));
        }

        await DisposeConnectionAsync().ConfigureAwait(false);
        Report(progress, InstallStep.Done);
        return new InstallResult(true, [], best, warnings.ToList(), null);
    }

    private async Task<IControlClient?> ConnectAsync(CancellationToken ct)
    {
        if (connection is not null)
            return connection;
        var c = client();
        try
        {
            await c.ConnectAsync(ConnectTimeout, ct).ConfigureAwait(false);
            connection = c;
            return c;
        }
        catch (Exception e) when (e is IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
        {
            await c.DisposeAsync().ConfigureAwait(false);
            warnings.Add(InstallWarnings.ServiceNotResponding);
            return null;
        }
    }

    /// <summary><c>startProbe</c> answers at once; progress arrives as status events until <c>probe.running</c> is false.</summary>
    private async Task<string?> ProbeAsync(IControlClient c, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var done = new TaskCompletionSource<StatusDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawRunning = 0;
        void OnStatus(StatusDto s)
        {
            if (s.Probe is { Running: true })
            {
                Volatile.Write(ref sawRunning, 1);
                progress.Report(new InstallProgress(InstallStep.Probe, s.Probe, s.Probe.Current));
            }
            else if (Volatile.Read(ref sawRunning) == 1)
            {
                if (s.Probe is not null)
                    progress.Report(new InstallProgress(InstallStep.Probe, s.Probe, null));
                done.TrySetResult(s);
            }
        }

        c.StatusReceived += OnStatus;
        try
        {
            var reply = await c.SendAsync(Commands.StartProbe, new StartProbeArgs(ConfirmDuringCall: true), ct).ConfigureAwait(false);
            if (reply.Probe is { Running: true })
            {
                Volatile.Write(ref sawRunning, 1);
                progress.Report(new InstallProgress(InstallStep.Probe, reply.Probe, reply.Probe.Current));
            }
            else if (Volatile.Read(ref sawRunning) == 0)
            {
                done.TrySetResult(reply);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var timeout = Task.Delay(ProbeTimeout, time, timeoutCts.Token);
            var first = await Task.WhenAny(done.Task, timeout).ConfigureAwait(false);
            timeoutCts.Cancel();
            ct.ThrowIfCancellationRequested();
            if (first != done.Task)
            {
                warnings.Add(InstallWarnings.ProbeTimeout);
                return null;
            }
            return (await done.Task.ConfigureAwait(false)).Strategy;
        }
        finally
        {
            c.StatusReceived -= OnStatus;
        }
    }

    private void Patch(InstallOptions o)
    {
        var loader = TunnelPaths.User.LoaderPath(o.User.LocalAppData);
        InjectionReport report;
        try
        {
            report = users.RunAs(o.User.Sid, () => Injector.PatchAll(o.User.LocalAppData, loader, o.Variants));
        }
        catch (UserNotLoggedOnException)
        {
            warnings.Add(InstallWarnings.PatchNotAsUser);
            return;
        }
        trace("patch");
        warnings.AddRange(report.Warnings);
        foreach (var f in report.Files.Where(f => f.Outcome == FileOutcome.Error))
            warnings.Add(InstallWarnings.PatchError + f.Path);
        if (!report.Files.Any(f => f.Outcome is FileOutcome.Patched or FileOutcome.AlreadyPatched))
            warnings.Add(InstallWarnings.NothingPatched);
    }

    // ---------- helpers ----------

    /// <summary>A failed step's code and the exception behind it.</summary>
    private sealed record StepFailure(string Code, Exception? Error);

    /// <summary>
    /// The result for a failed step. With <paramref name="step"/> the reason is kept: as <see cref="InstallResult.Detail"/> for the
    /// failure screen and as a line in <c>logs\install.log</c>.
    /// </summary>
    private InstallResult Fail(string error, string? step = null, Exception? e = null)
    {
        var detail = e is null ? null : InstallLog.Describe(e);
        if (step is not null)
            Log(step, error, detail);
        return new(false, [], null, warnings.ToList(), error, detail);
    }

    /// <summary>
    /// Only into a locked folder of our own: before <see cref="CreateLockedRoot"/> succeeded, <c>%ProgramData%\Tunnel</c> may belong to
    /// any user (a planted <c>logs</c> link would turn this elevated append into a write anywhere). "Locked" alone does not say
    /// so: a user's folder is locked first and emptied second, and when emptying fails it is locked with the planted content inside.
    /// </summary>
    private void Log(string step, string error, string? detail)
    {
        if (!rootIsOurs)
            return;
        try
        {
            var root = new DirectoryInfo(paths.Root);
            if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint) || !isFolderLocked(paths.Root))
                return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Security.Principal.IdentityNotMappedException)
        {
            return;
        }
        InstallLog.Append(paths.LogsDir, InstallLog.FormatLine(time.GetLocalNow(), step, error, detail));
    }

    /// <summary>
    /// A failure before the state file records the Defender exclusion: nothing would ever remove it, and the folder it covers
    /// may not even be ours (an excluded folder a user can write to is a hiding place for malware). So it is taken back,
    /// unless an earlier, finished install already recorded it (a failed Repair must not leave zapret unprotected).
    /// </summary>
    private InstallResult FailEarly(string error, bool defenderAdded, string step, Exception? e)
    {
        if (defenderAdded && !ExclusionRecorded())
        {
            try
            {
                defender.RemoveExclusion(paths.ZapretDir);
            }
            catch (DefenderUnavailableException)
            {
            }
        }
        return Fail(error, step, e);
    }

    private bool ExclusionRecorded()
    {
        try
        {
            return Directory.Exists(paths.Root) && isFolderLocked(paths.Root)
                && new JsonFileStore<TunnelState>(paths.StateFile, TunnelState.Default).Load().DefenderExclusionAdded;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Report(IProgress<InstallProgress> progress, InstallStep step) => progress.Report(new InstallProgress(step, null, null));

    private async Task DisposeConnectionAsync()
    {
        if (connection is null)
            return;
        var c = connection;
        connection = null;
        await c.DisposeAsync().ConfigureAwait(false);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    internal static string VariantName(DiscordVariant v) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(v.ToString());
}
