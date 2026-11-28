using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Tunnel.Platform.Security;

namespace Tunnel.Platform.Tests.Security;

/// <summary>
/// The tests run unelevated, where nobody may hand a folder to Administrators: the DACL is applied with the owner left alone
/// (<c>FolderAcl.Apply(dir, null)</c>) and the DACL rules are checked with the test user accepted as owner. The owner rule
/// itself is tested separately.
/// </summary>
public sealed class FolderAclTests : IDisposable
{
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    private readonly string dir = Directory.CreateTempSubdirectory("tunnel-acl-").FullName;

    /// <summary>Locking took write away from the (non-admin) test user; as owner it may still rewrite the DACL.</summary>
    public void Dispose()
    {
        var s = new DirectorySecurity();
        s.SetAccessRuleProtection(true, false);
        s.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(dir).SetAccessControl(s);   // SetNamedSecurityInfo propagates the inheritable rule to the files inside
        Directory.Delete(dir, recursive: true);
    }

    private static bool Elevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    private SecurityIdentifier Owner(string? path = null) =>
        (SecurityIdentifier)new DirectoryInfo(path ?? dir).GetAccessControl().GetOwner(typeof(SecurityIdentifier))!;

    private void Lock() => FolderAcl.Apply(dir, owner: null);

    /// <summary>The DACL rules alone: whoever owns the test folder counts as a trusted owner.</summary>
    private bool DaclLocked() => FolderAcl.IsLocked(dir, [Owner()]);

    private List<FileSystemAccessRule> Rules() =>
        new DirectoryInfo(dir).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();

    [Fact]
    public void Apply_ThenDaclIsLocked()
    {
        Lock();
        Assert.True(DaclLocked());
    }

    [Fact]
    public void DefaultTempAcl_IsNotLocked()
    {
        Assert.False(FolderAcl.IsLocked(dir));
        Assert.False(DaclLocked());
    }

    [Fact]
    public void UsersGetReadExecuteOnly()
    {
        Lock();
        var users = Assert.Single(Rules(), r => r.IdentityReference.Value == "S-1-5-32-545");
        Assert.Equal(AccessControlType.Allow, users.AccessControlType);
        Assert.Equal(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, users.FileSystemRights);
        Assert.Equal(InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, users.InheritanceFlags);
    }

    [Fact]
    public void Apply_OnlySystemAdminsUsers_ProtectedNoInherited()
    {
        Lock();
        var acl = new DirectoryInfo(dir).GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        var rules = Rules();
        Assert.All(rules, r => Assert.False(r.IsInherited));
        Assert.Equal(["S-1-5-18", "S-1-5-32-544", "S-1-5-32-545"], rules.Select(r => r.IdentityReference.Value).Order(StringComparer.Ordinal));
        foreach (var sid in new[] { "S-1-5-18", "S-1-5-32-544" })
            Assert.Contains(rules, r => r.IdentityReference.Value == sid && r.FileSystemRights.HasFlag(FileSystemRights.FullControl)
                && r.AccessControlType == AccessControlType.Allow);
    }

    [Fact]
    public void Apply_NullOwner_DoesNotChangeOwner()
    {
        var before = Owner();
        Lock();
        Assert.Equal(before, Owner());
    }

    /// <summary>An owner can always rewrite the DACL, so a locked DACL on a folder an ordinary user owns is not locked.</summary>
    [Fact]
    public void LockedDacl_IsLockedOnlyWhenSystemOrAdministratorsOwnTheFolder()
    {
        Lock();
        var owner = Owner();
        Assert.Equal(owner == Admins || owner == LocalSystem, FolderAcl.IsLocked(dir));
        Assert.False(FolderAcl.IsLocked(dir, [new SecurityIdentifier("S-1-5-21-1-2-3-1001")]));
    }

    [Fact]
    public void ApplyLocked_HandsTheFolderToAdministrators_OrChangesNothingWhenNotElevated()
    {
        if (Elevated)
        {
            FolderAcl.ApplyLocked(dir);
            Assert.Equal(Admins, Owner());
            Assert.True(FolderAcl.IsLocked(dir));
            return;
        }

        var before = Owner();
        var e = Record.Exception(() => FolderAcl.ApplyLocked(dir));
        Assert.True(e is InvalidOperationException or UnauthorizedAccessException, e?.ToString());
        Assert.Equal(before, Owner());
        Assert.False(new DirectoryInfo(dir).GetAccessControl().AreAccessRulesProtected);   // the DACL was not replaced either
        Assert.False(FolderAcl.IsLocked(dir));
    }

    [Fact]
    public void Apply_NewFileInheritsReadOnlyForUsers()
    {
        var file = Path.Combine(dir, "a.txt");
        File.WriteAllText(file, "x");
        Lock();
        var rules = new FileInfo(file).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        Assert.Contains(rules, r => r.IdentityReference.Value == "S-1-5-32-545" && r.IsInherited);
        Assert.DoesNotContain(rules, r => r.IdentityReference.Value == WindowsIdentity.GetCurrent().User!.Value);
    }

    [Theory]
    [InlineData(FileSystemRights.WriteData)]
    [InlineData(FileSystemRights.AppendData)]
    [InlineData(FileSystemRights.Delete)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
    [InlineData(FileSystemRights.WriteAttributes)]
    public void LockedPlusUserWriteRight_IsNotLocked(FileSystemRights right)
    {
        Lock();
        var s = new DirectoryInfo(dir).GetAccessControl();
        s.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-11"), right, AccessControlType.Allow));
        new DirectoryInfo(dir).SetAccessControl(s);
        Assert.False(DaclLocked());
    }

    [Fact]
    public void UnprotectedButOtherwiseSame_IsNotLocked()
    {
        Lock();
        var s = new DirectoryInfo(dir).GetAccessControl();
        s.SetAccessRuleProtection(false, false);
        new DirectoryInfo(dir).SetAccessControl(s);
        Assert.False(DaclLocked());
    }

    [Fact]
    public void MissingFolder_IsNotLocked() => Assert.False(FolderAcl.IsLocked(Path.Combine(dir, "nope"), [Owner()]));

    /// <summary>
    /// A user can plant <c>C:\ProgramData\Tunnel</c> as a junction before the install. Locking "it" would secure the target while
    /// the link stays replaceable, so a junction is never locked and never counts as locked.
    /// </summary>
    [Fact]
    public void Junction_IsRefusedAndNeverLocked()
    {
        var target = Path.Combine(dir, "target");
        Directory.CreateDirectory(target);
        FolderAcl.Apply(target, owner: null);
        Assert.True(FolderAcl.IsLocked(target, [Owner(target)]));

        var link = Path.Combine(dir, "link");
        CreateJunction(link, target);
        try
        {
            Assert.True(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));

            Assert.False(FolderAcl.IsLocked(link, [Owner(target)]));
            Assert.Throws<IOException>(() => FolderAcl.Apply(link, owner: null));
            Assert.Throws<IOException>(() => FolderAcl.ApplyLocked(link));
        }
        finally
        {
            Directory.Delete(link);   // removes the link only; a recursive delete of the parent trips over a junction to a locked folder
        }
    }

    /// <summary>A directory junction needs no privilege (a symlink needs Developer Mode or admin).</summary>
    private static void CreateJunction(string link, string target)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "/d", "/c", "mklink", "/J", link, target })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, "mklink /J failed: " + err);
    }
}
