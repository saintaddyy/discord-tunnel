using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Tunnel.Platform.Pipes;

/// <summary>
/// The DACL of <c>\\.\pipe\Tunnel</c> (spec 7.2): SYSTEM and Administrators full control (they may create further instances),
/// each registered Windows user read/write only (enough to connect; no new instances, no ACL changes), and an explicit deny
/// for NT AUTHORITY\NETWORK so the pipe is not reachable over SMB. No Everyone / Users / Authenticated Users entries.
/// </summary>
public static class PipeAcl
{
    public static PipeSecurity Create(IEnumerable<SecurityIdentifier> userSids)
    {
        var s = new PipeSecurity();
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        foreach (var sid in userSids.Distinct())
            s.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return s;
    }
}
