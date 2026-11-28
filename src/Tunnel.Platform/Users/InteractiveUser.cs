using System.Diagnostics;
using System.Security.Principal;

namespace Tunnel.Platform.Users;

/// <summary>The user signed in on the active console session, with that user's own folders.</summary>
public sealed record InteractiveUserInfo(string Sid, string UserName, string LocalAppData, string Desktop, string RoamingAppData);

/// <summary>
/// Finds the signed-in interactive user (spec 7.1 "standard accounts"): the elevated installer may run as a
/// different admin, so its own profile is never used; everything comes from explorer.exe's token in the console session.
/// </summary>
public static class InteractiveUser
{
    /// <summary>
    /// The user on whose desktop the caller runs: the owner of explorer.exe in the caller's own Windows session. An elevated
    /// process stays in the session of the user who started it, also when UAC elevated it as a different administrator, and
    /// also over Remote Desktop or in a Hyper-V enhanced session, where that session is not the console. Never another
    /// session's user: null when explorer.exe is not running in this session. (Session 0, a service: the console user.)
    /// </summary>
    public static InteractiveUserInfo? GetSessionUser()
    {
        int own;
        using (var self = Process.GetCurrentProcess())
            own = self.SessionId;
        return own > 0 ? FromSession((uint)own) : GetActiveConsoleUser();
    }

    /// <summary>Null when no one is signed in on the console (or explorer.exe is not running).</summary>
    public static InteractiveUserInfo? GetActiveConsoleUser()
    {
        var session = UserNative.WTSGetActiveConsoleSessionId();
        return session == UserNative.InvalidSessionId ? null : FromSession(session);
    }

    private static InteractiveUserInfo? FromSession(uint session)
    {
        foreach (var process in Process.GetProcessesByName("explorer").OrderBy(p => p.Id))
        {
            using (process)
            {
                int sessionId;
                try
                {
                    sessionId = process.SessionId;
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    continue;   // exited meanwhile
                }
                if (sessionId != (int)session)
                    continue;

                // With SeDebugPrivilege when needed: the installer may be elevated as a different administrator, who is not in
                // the access list of this user's explorer.exe (the same retry UserContext.RunAs does).
                using var token = UserNative.OpenProcessTokenWithDebug(process.Id, UserNative.TokenQuery | UserNative.TokenImpersonate | UserNative.TokenDuplicate)
                    ?? UserNative.OpenProcessTokenWithDebug(process.Id, UserNative.TokenQuery);
                if (token is null)
                    continue;
                var info = FromToken(token);
                if (info is not null)
                    return info;
            }
        }
        return null;
    }

    private static InteractiveUserInfo? FromToken(Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token)
    {
        using var identity = new WindowsIdentity(token.DangerousGetHandle());
        var sid = identity.User;
        if (sid is null)
            return null;

        string name;
        try
        {
            name = ((NTAccount)sid.Translate(typeof(NTAccount))).Value;
        }
        catch (IdentityNotMappedException)
        {
            name = sid.Value;
        }

        var raw = token.DangerousGetHandle();
        var local = UserNative.KnownFolder(UserNative.FolderIdLocalAppData, raw);
        var desktop = UserNative.KnownFolder(UserNative.FolderIdDesktop, raw);
        var roaming = UserNative.KnownFolder(UserNative.FolderIdRoamingAppData, raw);
        GC.KeepAlive(token);
        if (local is null || desktop is null || roaming is null)
            return null;
        return new InteractiveUserInfo(sid.Value, name, local, desktop, roaming);
    }
}
