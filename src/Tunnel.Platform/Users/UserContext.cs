using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Tunnel.Contracts;
using Tunnel.Core.Abstractions;

namespace Tunnel.Platform.Users;

/// <summary>
/// Runs code while impersonating a logged-on user (spec 7.2): the SYSTEM service never writes into a user's
/// profile with its own rights. The token comes from a process the user owns (explorer.exe first, then Discord).
/// </summary>
public sealed class UserContext : IUserContext
{
    public T RunAs<T>(string sid, Func<T> action)
    {
        ArgumentException.ThrowIfNullOrEmpty(sid);
        ArgumentNullException.ThrowIfNull(action);
        using var token = FindImpersonationToken(sid) ?? throw new UserNotLoggedOnException(sid);
        return WindowsIdentity.RunImpersonated(token, action);
    }

    private static SafeAccessTokenHandle? FindImpersonationToken(string sid)
    {
        foreach (var pid in CandidateProcessIds())
        {
            var primary = OpenToken(pid);
            if (primary is null)
                continue;
            using (primary)
            {
                if (!OwnedBy(primary, sid))
                    continue;
                if (UserNative.DuplicateTokenEx(primary.DangerousGetHandle(),
                        UserNative.TokenQuery | UserNative.TokenImpersonate | UserNative.TokenDuplicate, 0,
                        UserNative.SecurityImpersonation, UserNative.TokenTypeImpersonation, out var dup))
                    return new SafeAccessTokenHandle(dup);
            }
        }
        return null;
    }

    /// <summary>explorer.exe first, then any Discord image.</summary>
    private static List<int> CandidateProcessIds()
    {
        var ids = new List<int>();
        var names = new[] { "explorer" }.Concat(TunnelConstants.DiscordImageNames.Select(Path.GetFileNameWithoutExtension));
        foreach (var name in names)
        {
            foreach (var p in Process.GetProcessesByName(name!))
            {
                using (p)
                    ids.Add(p.Id);
            }
        }
        return ids;
    }

    private static SafeAccessTokenHandle? OpenToken(int pid) =>
        UserNative.OpenProcessTokenWithDebug(pid, UserNative.TokenQuery | UserNative.TokenDuplicate);

    private static bool OwnedBy(SafeAccessTokenHandle token, string sid)
    {
        try
        {
            using var identity = new WindowsIdentity(token.DangerousGetHandle());
            return string.Equals(identity.User?.Value, sid, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return false;
        }
    }
}
