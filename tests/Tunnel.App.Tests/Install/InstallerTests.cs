using System.IO;
using System.Text;
using System.Text.Json;
using Tunnel.App.Install;
using Tunnel.App.Tests.Fakes;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Storage;

namespace Tunnel.App.Tests.Install;

public class InstallerTests
{
    private static TunnelConfig Config(InstallHarness h) => new JsonFileStore<TunnelConfig>(h.Paths.ConfigFile, TunnelConfig.Default).Load();
    private static TunnelState State(InstallHarness h) => new JsonFileStore<TunnelState>(h.Paths.StateFile, TunnelState.Default).Load();

    private static async Task<(InstallHarness H, InstallResult R)> Run(Action<InstallHarness>? arrange = null)
    {
        var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        h.Closer.Running.Add(DiscordVariant.Stable);
        arrange?.Invoke(h);
        var r = await h.InstallAsync(InstallHarness.Options(h.UserA));
        return (h, r);
    }

    [Fact]
    public async Task Order_IsExactlyAsSpecified()
    {
        var (h, r) = await Run();
        using (h)
        {
            Assert.True(r.Ok, r.Error);
            Assert.Equal(["close", "defender:add", "mkdir", "acl", "download:zapret", "copy:service", "copy:app", "extract:zapret", "mod", "config",
                "svc:create", "svc:start", "shortcut", "status", "probe", "patch", "launch"], h.Journal.Entries);
            Assert.Equal("general (ALT3)", r.BestStrategy);
        }
    }

    [Fact]
    public async Task DefenderExclusion_BeforeAnyZapretFile_OnlyZapretDir()
    {
        var (h, r) = await Run();
        using (h)
        {
            Assert.Equal([h.Paths.ZapretDir], h.Defender.Paths);
            Assert.True(h.Journal.IndexOf("defender:add") < h.Journal.IndexOf("download:zapret"));
            Assert.True(h.Journal.IndexOf("defender:add") < h.Journal.IndexOf("extract:zapret"));
            Assert.True(State(h).DefenderExclusionAdded);
        }
    }

    [Fact]
    public async Task AclApplied_BeforeAnyFileCopied()
    {
        var (h, _) = await Run();
        using (h)
        {
            Assert.Equal([h.Paths.Root], h.AclCalls);
            Assert.True(h.Journal.IndexOf("acl") < h.Journal.IndexOf("copy:service"));
            Assert.Equal(FakePayload.ServiceBytes, File.ReadAllBytes(h.Paths.ServiceExe));
            Assert.Equal("installer exe"u8.ToArray(), File.ReadAllBytes(h.Paths.AppExe));
            Assert.Equal(FakePayload.WinwsBytes, File.ReadAllBytes(Path.Combine(h.Paths.VersionDir("1.10.4"), "bin", "winws.exe")));
            Assert.False(Directory.Exists(Path.Combine(h.Paths.Root, Installer.StagingFolderName)));
            Assert.False(Directory.Exists(ZapretSetup.StagingDir(h.Paths)));
        }
    }

    [Fact]
    public async Task NoDefender_WhenUnchecked()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        var r = await h.InstallAsync(InstallHarness.Options(h.UserA, defender: false));
        Assert.True(r.Ok);
        Assert.DoesNotContain("defender:add", h.Journal.Entries);
        Assert.False(State(h).DefenderExclusionAdded);
    }

    [Fact]
    public async Task DefenderFails_WarningAndInstallContinues()
    {
        var (h, r) = await Run(x => x.Defender.Fail = true);
        using (h)
        {
            Assert.True(r.Ok);
            Assert.Contains(InstallWarnings.DefenderUnavailable, r.Warnings);
            Assert.False(State(h).DefenderExclusionAdded);
            Assert.Contains("launch", h.Journal.Entries);
        }
    }

    [Fact]
    public async Task DiscordRunning_NotConfirmed_NothingChanged()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        h.Closer.Running.Add(DiscordVariant.Stable);
        var r = await h.InstallAsync(InstallHarness.Options(h.UserA, confirm: false));
        Assert.False(r.Ok);
        Assert.Equal(InstallErrors.DiscordRunning, r.Error);
        Assert.Empty(h.Journal.Entries);
        Assert.False(Directory.Exists(h.Paths.Root));
    }

    [Fact]
    public async Task Conflicts_PauseBeforeProbe_ContinueResumes()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        var conflict = new ConflictInfo("service:GoodbyeDPI", "service", "GoodbyeDPI");
        h.Client.Conflicts.Add(conflict);
        var installer = h.CreateInstaller();

        var r = await h.InstallAsync(InstallHarness.Options(h.UserA), installer);
        Assert.False(r.Ok);
        Assert.Equal(InstallErrors.Conflicts, r.Error);
        Assert.Equal([conflict], r.Conflicts);
        Assert.DoesNotContain("probe", h.Journal.Entries);
        Assert.DoesNotContain("patch", h.Journal.Entries);

        var left = await installer.StopConflictAsync(conflict.Id, CancellationToken.None);
        Assert.Empty(left);
        var done = await installer.ContinueAsync(new SyncProgress<InstallProgress>(), CancellationToken.None);
        Assert.True(done.Ok, done.Error);
        var e = h.Journal.Entries;
        Assert.True(e.ToList().IndexOf("stopConflict") < e.ToList().IndexOf("probe"));
        Assert.Contains("patch", e);
        Assert.Contains("launch", e);
    }

    [Fact]
    public async Task Repair_IsIdempotent()
    {
        using var h = new InstallHarness();
        var index = h.AddDiscord(h.UserA);
        Assert.True((await h.InstallAsync(InstallHarness.Options(h.UserA))).Ok);
        var once = File.ReadAllBytes(index);
        Assert.True((await h.InstallAsync(InstallHarness.Options(h.UserA))).Ok);

        Assert.Equal(once, File.ReadAllBytes(index));
        Assert.Equal(1, CountOccurrences(Encoding.UTF8.GetString(once), TunnelConstants.PatchMarker));
        Assert.Single(Config(h).Users);
        Assert.Single(h.Journal.Entries, "extract:zapret");   // the second run found the same files and left them alone
        Assert.Single(h.Journal.Entries, "download:zapret");  // ... without downloading them again
        Assert.Single(h.Downloader.Urls);
        Assert.Contains("svc:stop", h.Journal.Entries);   // second run stops the existing service before replacing its exe
    }

    [Fact]
    public async Task SecondWindowsUser_AddedServiceShared()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        h.AddDiscord(h.UserB, "DiscordPTB");
        Assert.True((await h.InstallAsync(InstallHarness.Options(h.UserA))).Ok);
        Assert.True((await h.InstallAsync(InstallHarness.Options(h.UserB, variants: DiscordVariant.Ptb))).Ok);

        var users = Config(h).Users;
        Assert.Equal(["S-1-5-21-100", "S-1-5-21-200"], users.Select(u => u.Sid));
        Assert.Equal([DiscordVariant.Ptb], users[1].Variants);
        Assert.Equal(h.UserB.LocalAppData, users[1].LocalAppData);
        Assert.Equal(1, h.Service.Creates);
        Assert.Equal(1, h.Service.Updates);
        Assert.Equal("1.10.4", Config(h).ActiveVersion);
    }

    [Fact]
    public async Task ForeignIndexJs_WarningAndNotPatched()
    {
        var foreign = Encoding.UTF8.GetBytes("require('betterdiscord');\n" + TunnelConstants.StockIndexLine);
        string file = "";
        var (h, r) = await Run(x => file = x.AddDiscord(x.UserA, "Discord", "1.0.9201", 1, foreign));
        using (h)
        {
            Assert.True(r.Ok);
            Assert.Contains(r.Warnings, w => w.StartsWith("foreign:", StringComparison.Ordinal));
            Assert.Equal(foreign, File.ReadAllBytes(file));
        }
    }

    [Fact]
    public async Task ModInstalledInsideImpersonation()
    {
        var (h, _) = await Run();
        using (h)
        {
            Assert.All(h.Users.Sids, s => Assert.Equal(h.UserA.Sid, s));
            Assert.Contains(h.UserA.Sid, h.Users.Sids);
            Assert.True(File.Exists(TunnelPaths.User.LoaderPath(h.UserA.LocalAppData)));
            Assert.Null(DirectUserContext.Inside);   // nothing leaked out of RunAs
        }
    }

    [Fact]
    public async Task Mod_OldFolderReplaced()
    {
        var (h, _) = await Run(x =>
        {
            var mod = TunnelPaths.User.ModDir(x.UserA.LocalAppData);
            Directory.CreateDirectory(mod);
            File.WriteAllText(Path.Combine(mod, "stale.js"), "old");
        });
        using (h)
        {
            var mod = TunnelPaths.User.ModDir(h.UserA.LocalAppData);
            Assert.False(File.Exists(Path.Combine(mod, "stale.js")));
            Assert.True(File.Exists(Path.Combine(mod, "main.js")));
        }
    }

    [Fact]
    public async Task PreexistingUnlockedRoot_ContentPurgedBeforeAnyCopy()
    {
        var (h, r) = await Run(x =>
        {
            var bin = Path.Combine(x.Paths.Root, "zapret", "1.10.4", "bin");
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, "winws.exe"), "planted");
            var planted = TunnelConfig.Default with { Users = [new UserRegistration("S-1-5-21-666", "evil", @"C:\evil", @"C:\evil", [])] };
            File.WriteAllText(x.Paths.ConfigFile, JsonSerializer.Serialize(planted, TunnelJson.Options));
            File.WriteAllText(Path.Combine(x.Paths.Root, "planted.txt"), "x");
            x.RootLocked = false;
        });
        using (h)
        {
            Assert.True(r.Ok, r.Error);
            Assert.True(h.Journal.IndexOf("acl") < h.Journal.IndexOf("purge"));
            Assert.True(h.Journal.IndexOf("purge") < h.Journal.IndexOf("copy:service"));
            Assert.Equal(FakePayload.WinwsBytes, File.ReadAllBytes(Path.Combine(h.Paths.VersionDir("1.10.4"), "bin", "winws.exe")));
            Assert.Contains("extract:zapret", h.Journal.Entries);
            Assert.False(File.Exists(Path.Combine(h.Paths.Root, "planted.txt")));
            Assert.Equal([h.UserA.Sid], Config(h).Users.Select(u => u.Sid));
        }
    }

    [Fact]
    public async Task LockedRoot_Repair_KeepsConfigAndZapret()
    {
        var (h, r) = await Run(x =>
        {
            var ver = x.Paths.VersionDir("1.10.4");
            FakePayload.WriteRelease(ver);   // from an earlier version of Tunnel: no manifest, so it is downloaded and compared
            File.WriteAllText(Path.Combine(ver, "marker.txt"), "kept");
            Directory.CreateDirectory(x.Paths.VersionDir("1.10.3"));
            var existing = TunnelConfig.Default with { ActiveVersion = "1.10.3", Users = [new UserRegistration(x.UserB.Sid, "boris", x.UserB.LocalAppData, x.UserB.Desktop, [DiscordVariant.Stable])] };
            File.WriteAllText(x.Paths.ConfigFile, JsonSerializer.Serialize(existing, TunnelJson.Options));
            File.WriteAllText(x.Paths.StateFile, JsonSerializer.Serialize(TunnelState.Default with { DefenderExclusionAdded = true }, TunnelJson.Options));
            x.RootLocked = true;
        });
        using (h)
        {
            Assert.True(r.Ok, r.Error);
            Assert.DoesNotContain("purge", h.Journal.Entries);
            Assert.DoesNotContain("extract:zapret", h.Journal.Entries);
            Assert.True(File.Exists(Path.Combine(h.Paths.VersionDir("1.10.4"), "marker.txt")));
            var c = Config(h);
            Assert.Equal([h.UserB.Sid, h.UserA.Sid], c.Users.Select(u => u.Sid));
            Assert.Equal("1.10.3", c.ActiveVersion);
            Assert.True(State(h).DefenderExclusionAdded);
        }
    }

    [Fact]
    public async Task Repair_RestoresAZapretFileTheAntivirusRemoved()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        Assert.True((await h.InstallAsync(InstallHarness.Options(h.UserA))).Ok);
        var ver = h.Paths.VersionDir("1.10.4");
        var winws = Path.Combine(ver, "bin", "winws.exe");
        File.Delete(winws);                                                   // quarantined
        File.WriteAllText(Path.Combine(ver, "general.bat"), "damaged");
        Directory.CreateDirectory(Path.Combine(ver, "lists"));
        File.WriteAllText(Path.Combine(ver, "lists", "list-general-user.txt"), "mine");

        Assert.True((await h.InstallAsync(InstallHarness.Options(h.UserA))).Ok);

        Assert.Equal(FakePayload.WinwsBytes, File.ReadAllBytes(winws));
        Assert.Equal("@echo off", File.ReadAllText(Path.Combine(ver, "general.bat")));
        Assert.Equal(2, h.Journal.Entries.Count(e => e == "extract:zapret"));
        Assert.Equal(2, h.Journal.Entries.Count(e => e == "download:zapret"));   // "zapret files are missing" recovery downloads again
        Assert.False(Directory.Exists(ZapretSetup.StagingDir(h.Paths)));
    }

    [Fact]
    public async Task Repair_ActiveVersionFolderGone_FallsBackToTheBundledVersion()
    {
        var (h, r) = await Run(x =>
        {
            Directory.CreateDirectory(x.Paths.Root);
            var existing = TunnelConfig.Default with { ActiveVersion = "1.11.0", SelectedStrategy = "general" };
            File.WriteAllText(x.Paths.ConfigFile, JsonSerializer.Serialize(existing, TunnelJson.Options));
            x.RootLocked = true;
        });
        using (h)
        {
            Assert.True(r.Ok, r.Error);
            Assert.Equal("1.10.4", Config(h).ActiveVersion);
            Assert.Equal("general", Config(h).SelectedStrategy);
        }
    }

    [Fact]
    public async Task PreexistingUnlockedRoot_IsRemovedAndCreatedAnew()
    {
        // Whoever made the folder may hold a handle that can still rewrite its ACL: it is never adopted.
        var created = DateTime.MinValue;
        var (h, r) = await Run(x =>
        {
            Directory.CreateDirectory(x.Paths.Root);
            Directory.SetCreationTimeUtc(x.Paths.Root, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            created = Directory.GetCreationTimeUtc(x.Paths.Root);
            x.RootLocked = false;
        });
        using (h)
        {
            Assert.True(r.Ok, r.Error);
            Assert.Equal([h.Paths.Root, h.Paths.Root], h.AclCalls);   // locked, emptied, removed; then the new one locked
            Assert.NotEqual(created, Directory.GetCreationTimeUtc(h.Paths.Root));
        }
    }

    [Fact]
    public async Task FilesPlantedBeforeTheLock_AreGoneBeforeAnyCopy()
    {
        // A new folder has ProgramData's inherited ACL until it is locked: a watching user can drop a bin\ folder of their own
        // (and stay its owner) in that moment.
        var (h, r) = await Run(x => x.BeforeLock = dir =>
        {
            Directory.CreateDirectory(Path.Combine(dir, "bin"));
            File.WriteAllText(Path.Combine(dir, "bin", "version.dll"), "planted");
            x.BeforeLock = null;
        });
        using (h)
        {
            Assert.True(r.Ok, r.Error);
            Assert.False(File.Exists(Path.Combine(h.Paths.BinDir, "version.dll")));
            Assert.Equal(FakePayload.ServiceBytes, File.ReadAllBytes(h.Paths.ServiceExe));
        }
    }

    [Fact]
    public async Task JunctionAtRoot_LinkRemoved_TargetUntouched()
    {
        string outside = "";
        var (h, r) = await Run(x =>
        {
            outside = Path.Combine(x.Temp, "elsewhere");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "keep.txt"), "not Tunnel's");
            CreateJunction(x.Paths.Root, outside);
        });
        using (h)
        {
            Assert.True(r.Ok, r.Error);
            Assert.False(new DirectoryInfo(h.Paths.Root).Attributes.HasFlag(FileAttributes.ReparsePoint));
            Assert.True(File.Exists(h.Paths.ServiceExe));
            Assert.Equal(["keep.txt"], Directory.EnumerateFileSystemEntries(outside).Select(Path.GetFileName));
            Assert.Equal("not Tunnel's", File.ReadAllText(Path.Combine(outside, "keep.txt")));
        }
    }

    [Fact]
    public void CreateNewFolder_SaysWhenTheFolderAlreadyExists()
    {
        using var h = new InstallHarness();
        var dir = Path.Combine(h.Temp, "fresh");
        Assert.True(Installer.CreateNewFolder(dir));
        Assert.True(Directory.Exists(dir));
        Assert.False(Installer.CreateNewFolder(dir));
    }

    [Fact]
    public void Purge_TakesControlOfAFolderThatDeniesAccess()
    {
        using var h = new InstallHarness();
        var root = Path.Combine(h.Temp, "hostile");
        var sub = new DirectoryInfo(Path.Combine(root, "locked"));
        sub.Create();
        File.WriteAllText(Path.Combine(sub.FullName, "planted.dll"), "x");
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = sub.GetAccessControl();
        deny.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(me,
            System.Security.AccessControl.FileSystemRights.ListDirectory | System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles,
            System.Security.AccessControl.AccessControlType.Deny));
        sub.SetAccessControl(deny);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => TreeCleaner.DeleteContents(root));

            var taken = new List<string>();
            TreeCleaner.DeleteContents(root, takeControl: dir =>
            {
                taken.Add(dir);
                var s = new System.Security.AccessControl.DirectorySecurity();
                s.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                s.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(me, System.Security.AccessControl.FileSystemRights.FullControl,
                    System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                    System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
                new DirectoryInfo(dir).SetAccessControl(s);
            });
            Assert.Equal([sub.FullName], taken);
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            if (sub.Exists)
            {
                var open = sub.GetAccessControl();
                open.RemoveAccessRuleAll(new System.Security.AccessControl.FileSystemAccessRule(me,
                    System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny));
                sub.SetAccessControl(open);
            }
        }
    }

    [Fact]
    public async Task FailureBeforeConfig_TakesBackTheDefenderExclusionItAdded()
    {
        var (h, r) = await Run(x => x.AclFailure = new UnauthorizedAccessException("not elevated"));
        using (h)
        {
            Assert.False(r.Ok);
            Assert.Contains("defender:add", h.Journal.Entries);
            Assert.True(h.Journal.IndexOf("defender:add") < h.Journal.IndexOf("defender:remove"));
        }
    }

    [Fact]
    public async Task FailedRepair_KeepsTheExclusionAnEarlierInstallRecorded()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        Assert.True((await h.InstallAsync(InstallHarness.Options(h.UserA))).Ok);
        Assert.True(State(h).DefenderExclusionAdded);

        h.Users.NotLoggedOn.Add(h.UserA.Sid);   // the mod step fails
        var r = await h.InstallAsync(InstallHarness.Options(h.UserA));
        Assert.Equal(InstallErrors.ModInstall, r.Error);
        Assert.DoesNotContain("defender:remove", h.Journal.Entries);
    }

    /// <summary>A directory junction needs no privilege (a symlink needs Developer Mode or admin).</summary>
    internal static void CreateJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "/d", "/c", "mklink", "/J", link, target })
            psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, "mklink /J failed: " + err);
    }

    [Fact]
    public async Task AclFailure_StopsInstall_NothingCopied()
    {
        var (h, r) = await Run(x => x.AclFailure = new UnauthorizedAccessException("not elevated"));
        using (h)
        {
            Assert.False(r.Ok);
            Assert.Equal(InstallErrors.FolderAcl, r.Error);
            Assert.False(File.Exists(h.Paths.ServiceExe));
            Assert.False(File.Exists(h.Paths.AppExe));
            Assert.False(Directory.Exists(h.Paths.ZapretDir));
            Assert.DoesNotContain("svc:create", h.Journal.Entries);
        }
    }

    [Fact]
    public async Task AclFailure_KeepsTheReason_ButLogsNothingIntoAFolderNotOurs()
    {
        var (h, r) = await Run(x => x.AclFailure = new UnauthorizedAccessException("not elevated"));
        using (h)
        {
            Assert.Equal("UnauthorizedAccessException: not elevated", r.Detail);
            Assert.False(Directory.Exists(h.Paths.LogsDir));
        }
    }

    [Fact]
    public async Task PurgeFailure_AfterTheLock_LogsNothingIntoTheUntrustedFolder()
    {
        // A user's folder is locked first and emptied second. When emptying fails, the folder already looks locked but still
        // holds what the user planted (a "logs" junction would send the elevated append anywhere).
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        Directory.CreateDirectory(h.Paths.LogsDir);
        var held = Path.Combine(h.Paths.LogsDir, "held.txt");
        File.WriteAllText(held, "planted");
        InstallResult r;
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
            r = await h.InstallAsync(InstallHarness.Options(h.UserA));

        Assert.Equal(InstallErrors.FolderNotClean, r.Error);
        Assert.NotNull(r.Detail);
        Assert.True(h.RootLocked);
        Assert.False(File.Exists(Path.Combine(h.Paths.LogsDir, InstallLog.FileName)));
    }

    [Fact]
    public async Task ServiceFailure_DetailReturnedAndLogged()
    {
        var (h, r) = await Run(x => x.Service.FailStart = true);
        using (h)
        {
            Assert.Equal(InstallErrors.Service, r.Error);
            Assert.Equal("InvalidOperationException: start failed", r.Detail);
            var line = Assert.Single(File.ReadAllLines(Path.Combine(h.Paths.LogsDir, InstallLog.FileName)));
            Assert.EndsWith(" StartService service InvalidOperationException: start failed", line, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Rerun_OverHalfInstall_WithoutService_CreatesIt()
    {
        // The owner's state: files, config and the locked folder are there, the service was never created.
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        Assert.True((await h.InstallAsync(InstallHarness.Options(h.UserA))).Ok);
        h.Service.Installed = false;
        var before = h.Journal.Entries.Count;

        var r = await h.InstallAsync(InstallHarness.Options(h.UserA));
        Assert.True(r.Ok, r.Error);
        var second = h.Journal.Entries.Skip(before).ToList();
        Assert.Equal(2, h.Service.Creates);
        Assert.Equal(0, h.Service.Updates);
        Assert.DoesNotContain("svc:stop", second);
        Assert.DoesNotContain("purge", second);
        Assert.Contains("svc:start", second);
        Assert.True(File.Exists(h.Paths.ConfigFile));
    }

    [Fact]
    public async Task RunningFromInstalledCopy_AppExeNotCopied()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        Directory.CreateDirectory(h.Paths.Root);
        File.WriteAllText(h.Paths.AppExe, "installed copy");
        h.RootLocked = true;
        var installer = new Installer(h.Paths, h.Payload, h.Zapret(), h.Defender, h.Service, h.Closer, h.Launcher, h.Shortcuts, h.Users, () => h.Client,
            _ => h.Journal.Add("acl"), _ => true, h.Time, h.Paths.AppExe.ToUpperInvariant(), h.Journal.Add);
        var r = await h.InstallAsync(InstallHarness.Options(h.UserA), installer);
        Assert.True(r.Ok, r.Error);
        Assert.DoesNotContain("copy:app", h.Journal.Entries);
        Assert.Equal("installed copy", File.ReadAllText(h.Paths.AppExe));
    }

    [Fact]
    public async Task ServiceNotResponding_WarningStillPatches()
    {
        var (h, r) = await Run(x => x.Client.FailConnect = true);
        using (h)
        {
            Assert.True(r.Ok);
            Assert.Contains(InstallWarnings.ServiceNotResponding, r.Warnings);
            Assert.Contains("patch", h.Journal.Entries);
            Assert.DoesNotContain("probe", h.Journal.Entries);
        }
    }

    [Fact]
    public async Task ProbeRefused_WarningStillPatches()
    {
        var (h, r) = await Run(x => x.Client.FailCommandCode = ErrorCodes.Busy);
        using (h)
        {
            Assert.True(r.Ok);
            Assert.Contains(InstallWarnings.ProbeFailed + ErrorCodes.Busy, r.Warnings);
            Assert.Contains("patch", h.Journal.Entries);
        }
    }

    [Fact]
    public async Task ProbeTimeout_AfterFiveMinutes_Warning()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        h.Client.ProbeNeverEnds = true;
        var task = h.InstallAsync(InstallHarness.Options(h.UserA));
        for (var i = 0; i < 200 && !task.IsCompleted; i++)
        {
            await Task.Delay(20);
            if (h.Journal.Entries.Contains("probe"))
                h.Time.Advance(TimeSpan.FromMinutes(1));
        }
        var r = await task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(r.Ok);
        Assert.Contains(InstallWarnings.ProbeTimeout, r.Warnings);
        Assert.Contains("patch", h.Journal.Entries);
    }

    [Fact]
    public async Task ProbeProgress_IsReported()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        var progress = new SyncProgress<InstallProgress>();
        var r = await h.CreateInstaller().InstallAsync(InstallHarness.Options(h.UserA), progress, CancellationToken.None);
        Assert.True(r.Ok);
        Assert.Contains(progress.Reports, p => p.Step == InstallStep.Probe && p.Probe is { Done: 2, Total: 3 });
        Assert.Equal(InstallStep.Done, progress.Reports[^1].Step);
    }

    [Fact]
    public async Task Launch_RunningVariantsOrFirstChosen()
    {
        using var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        h.AddDiscord(h.UserA, "DiscordCanary");
        h.Closer.Running.Add(DiscordVariant.Canary);
        var r = await h.InstallAsync(InstallHarness.Options(h.UserA, variants: [DiscordVariant.Stable, DiscordVariant.Canary]));
        Assert.True(r.Ok);
        Assert.Equal([DiscordVariant.Canary], h.Launcher.Launched);

        using var h2 = new InstallHarness();
        h2.AddDiscord(h2.UserA, "DiscordPTB");
        Assert.True((await h2.InstallAsync(InstallHarness.Options(h2.UserA, variants: DiscordVariant.Ptb))).Ok);
        Assert.Equal([DiscordVariant.Ptb], h2.Launcher.Launched);
    }

    private static int CountOccurrences(string s, string what)
    {
        var n = 0;
        for (var i = s.IndexOf(what, StringComparison.Ordinal); i >= 0; i = s.IndexOf(what, i + 1, StringComparison.Ordinal))
            n++;
        return n;
    }
}
