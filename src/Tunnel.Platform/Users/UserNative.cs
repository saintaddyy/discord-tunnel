using System.Runtime.InteropServices;

namespace Tunnel.Platform.Users;

internal static partial class UserNative
{
    internal const uint ProcessQueryLimitedInformation = 0x1000;
    internal const uint TokenDuplicate = 0x0002;
    internal const uint TokenImpersonate = 0x0004;
    internal const uint TokenQuery = 0x0008;
    internal const uint TokenAdjustPrivileges = 0x0020;
    internal const int SecurityImpersonation = 2;
    internal const int TokenTypeImpersonation = 2;
    internal const uint SePrivilegeEnabled = 0x00000002;
    internal const int ErrorAccessDenied = 5;
    internal const uint InvalidSessionId = 0xFFFFFFFF;

    internal static readonly Guid FolderIdLocalAppData = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
    internal static readonly Guid FolderIdDesktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    internal static readonly Guid FolderIdRoamingAppData = new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D");

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TokenPrivileges1
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }

    [LibraryImport("kernel32.dll")]
    internal static partial uint WTSGetActiveConsoleSessionId();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial nint OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll")]
    internal static partial nint GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DuplicateTokenEx(nint existingToken, uint desiredAccess, nint tokenAttributes,
        int impersonationLevel, int tokenType, out nint newToken);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool LookupPrivilegeValue(string? systemName, string name, out Luid luid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AdjustTokenPrivileges(nint token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        in TokenPrivileges1 newState, uint bufferLength, nint previousState, nint returnLength);

    [LibraryImport("shell32.dll")]
    internal static partial int SHGetKnownFolderPath(in Guid folderId, uint flags, nint token, out nint path);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(nint handle);

    /// <summary>Opens the primary token of process <paramref name="pid"/>; on failure returns null and the Win32 error.</summary>
    internal static Microsoft.Win32.SafeHandles.SafeAccessTokenHandle? OpenProcessTokenOf(int pid, uint access, out int error)
    {
        error = 0;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (process == 0)
        {
            error = Marshal.GetLastPInvokeError();
            return null;
        }
        try
        {
            if (!OpenProcessToken(process, access, out var token))
            {
                error = Marshal.GetLastPInvokeError();
                return null;
            }
            return new Microsoft.Win32.SafeHandles.SafeAccessTokenHandle(token);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static readonly object DebugLock = new();
    private static bool debugPrivilegeTried;

    /// <summary>
    /// <see cref="OpenProcessTokenOf"/>, and on "access denied" once more after enabling SeDebugPrivilege: an installer elevated
    /// as a different administrator is not in the access list of the signed-in user's processes (spec 7.1 standard accounts).
    /// </summary>
    internal static Microsoft.Win32.SafeHandles.SafeAccessTokenHandle? OpenProcessTokenWithDebug(int pid, uint access)
    {
        var token = OpenProcessTokenOf(pid, access, out var error);
        if (token is null && error == ErrorAccessDenied && TryEnableDebugPrivilegeOnce())
            token = OpenProcessTokenOf(pid, access, out _);
        return token;
    }

    /// <summary>Enables SeDebugPrivilege on the own process token, once per process. True if it was enabled by this call.</summary>
    internal static bool TryEnableDebugPrivilegeOnce()
    {
        lock (DebugLock)
        {
            if (debugPrivilegeTried)
                return false;
            debugPrivilegeTried = true;

            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var own))
                return false;
            try
            {
                if (!LookupPrivilegeValue(null, "SeDebugPrivilege", out var luid))
                    return false;
                var tp = new TokenPrivileges1 { PrivilegeCount = 1, Luid = luid, Attributes = SePrivilegeEnabled };
                // AdjustTokenPrivileges succeeds with ERROR_NOT_ALL_ASSIGNED when the privilege is absent.
                return AdjustTokenPrivileges(own, false, tp, 0, 0, 0) && Marshal.GetLastPInvokeError() == 0;
            }
            finally
            {
                CloseHandle(own);
            }
        }
    }

    /// <summary>The folder for <paramref name="token"/>'s user, or null on failure.</summary>
    internal static string? KnownFolder(Guid id, nint token)
    {
        var hr = SHGetKnownFolderPath(id, 0, token, out var ptr);
        try
        {
            return hr == 0 ? Marshal.PtrToStringUni(ptr) : null;
        }
        finally
        {
            if (ptr != 0)
                Marshal.FreeCoTaskMem(ptr);
        }
    }
}
