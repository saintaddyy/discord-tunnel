using System.Security.AccessControl;
using System.Security.Principal;

namespace Tunnel.Platform.Security;

/// <summary>
/// The locked security of <c>%ProgramData%\Tunnel</c> (spec 7.2): owner Administrators, inheritance from ProgramData off (its
/// default lets any user create files in new subfolders), SYSTEM and Administrators full control, Users read/execute, nothing
/// else; all inherited by subfolders and files. Applied by the installer before any file is copied; checked by the service at
/// startup.
/// <para>
/// The owner matters as much as the DACL: an owner may always rewrite the DACL, and any user can create
/// <c>C:\ProgramData\Tunnel</c> before Tunnel is installed and so own it. A folder that existed before <see cref="ApplyLocked"/>
/// ran can also hold files and subfolders planted with their own security; locking the folder does not clean those. The
/// installer therefore treats the content of a folder that was not <see cref="IsLocked"/> as untrusted (M11).
/// </para>
/// </summary>
public static class FolderAcl
{
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    private static readonly SecurityIdentifier[] TrustedOwners = [System, Admins];

    private const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    /// <summary>Any right that lets a holder change what is in the folder or who may do so (generic write/all included).</summary>
    private const FileSystemRights WriteLike =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.WriteAttributes | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.Delete |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership |
        (FileSystemRights)0x40000000 /* GENERIC_WRITE */ | (FileSystemRights)0x10000000 /* GENERIC_ALL */;

    /// <summary>
    /// Makes Administrators the owner of <paramref name="dir"/> and replaces its DACL. Needs an elevated administrator (anyone
    /// else may not hand ownership to Administrators and gets <see cref="InvalidOperationException"/> or
    /// <see cref="UnauthorizedAccessException"/>; nothing is changed then). Refuses a junction or symlink
    /// (<see cref="IOException"/>): the security would land on its target while the link itself stays replaceable.
    /// </summary>
    public static void ApplyLocked(string dir) => Apply(dir, Admins);

    /// <summary><see cref="ApplyLocked"/> with a chosen owner; null leaves the owner as it is (tests run unelevated).</summary>
    internal static void Apply(string dir, SecurityIdentifier? owner)
    {
        var info = new DirectoryInfo(dir);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"'{dir}' is a reparse point (junction or symlink); not locking through it.");

        var s = new DirectorySecurity();
        s.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        s.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        s.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        s.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, Inherit, PropagationFlags.None, AccessControlType.Allow));
        if (owner is not null)
            s.SetOwner(owner);
        info.SetAccessControl(s);
    }

    /// <summary>
    /// True when the folder is a real directory owned by SYSTEM or Administrators, its DACL is protected and no allow rule gives
    /// any other SID a write, create, delete, change-permissions or take-ownership right. False for a missing or unreadable
    /// folder and for a junction or symlink.
    /// </summary>
    public static bool IsLocked(string dir) => IsLocked(dir, TrustedOwners);

    internal static bool IsLocked(string dir, IReadOnlyCollection<SecurityIdentifier> trustedOwners)
    {
        DirectorySecurity acl;
        try
        {
            var info = new DirectoryInfo(dir);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
            acl = info.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
        if (acl.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !trustedOwners.Contains(owner))
            return false;
        if (!acl.AreAccessRulesProtected)
            return false;

        foreach (FileSystemAccessRule r in acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (r.AccessControlType != AccessControlType.Allow)
                continue;
            var sid = (SecurityIdentifier)r.IdentityReference;
            if (sid == System || sid == Admins)
                continue;
            if ((r.FileSystemRights & WriteLike) != 0)
                return false;
        }
        return true;
    }
}
