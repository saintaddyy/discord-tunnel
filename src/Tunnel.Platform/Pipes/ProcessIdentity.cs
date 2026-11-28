using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Tunnel.Platform.Pipes;

/// <summary>Read-only facts about another process, by PID. Every member returns null / false when the process is gone or unreadable.</summary>
public static partial class ProcessIdentity
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008, TokenDuplicate = 0x0002;
    private const int TokenElevationClass = 20;

    /// <summary>Full Win32 path of the process image (<c>QueryFullProcessImageNameW</c>).</summary>
    public static string? ImagePath(int pid)
    {
        using var h = Open(pid);
        if (h is null)
            return null;
        Span<char> buf = stackalloc char[1024];
        var size = (uint)buf.Length;
        unsafe
        {
            fixed (char* p = buf)
            {
                if (!QueryFullProcessImageName(h, 0, p, ref size))
                    return null;
            }
        }
        return new string(buf[..(int)size]);
    }

    /// <summary>The user the process runs as.</summary>
    public static SecurityIdentifier? UserSid(int pid) => WithIdentity(pid, id => id.User);

    /// <summary>True when the process token is elevated and has an enabled BUILTIN\Administrators membership.</summary>
    public static bool IsElevatedAdmin(int pid) => WithIdentity(pid, id =>
        IsElevated(id.Token) && new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator));

    private static T? WithIdentity<T>(int pid, Func<WindowsIdentity, T> f)
    {
        using var h = Open(pid);
        if (h is null || !OpenProcessToken(h, TokenQuery | TokenDuplicate, out var token))
            return default;
        using (token)
        {
            try
            {
                using var id = new WindowsIdentity(token.DangerousGetHandle());
                return f(id);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            {
                return default;
            }
        }
    }

    private static unsafe bool IsElevated(nint token)
    {
        uint elevated = 0;
        return GetTokenInformation(token, TokenElevationClass, &elevated, sizeof(uint), out _) && elevated != 0;
    }

    private static SafeProcessHandle? Open(int pid)
    {
        if (pid <= 0)
            return null;
        var h = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (h.IsInvalid)
        {
            h.Dispose();
            return null;
        }
        return h;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, char* name, ref uint size);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetTokenInformation(nint token, int infoClass, void* info, uint length, out uint returned);
}
