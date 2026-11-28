using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Tunnel.App.SystemActions;

internal static class NativeMethods
{
    public const uint ProcessQueryLimitedInformation = 0x1000;
    public const uint TokenAssignPrimary = 0x0001;
    public const uint TokenDuplicate = 0x0002;
    public const uint TokenImpersonate = 0x0004;
    public const uint TokenQuery = 0x0008;
    public const uint TokenAdjustDefault = 0x0080;
    public const uint TokenAdjustSessionId = 0x0100;
    public const uint MaximumAllowed = 0x02000000;
    public const int SecurityImpersonation = 2;
    public const int TokenTypePrimary = 1;
    public const uint CreateUnicodeEnvironment = 0x00000400;
    public const uint MoveFileDelayUntilReboot = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation
    {
        public nint hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern nint OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(nint handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool OpenProcessToken(nint process, uint desiredAccess, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool DuplicateTokenEx(nint existingToken, uint desiredAccess, nint tokenAttributes,
        int impersonationLevel, int tokenType, out nint newToken);

    [DllImport("userenv.dll", SetLastError = true)]
    public static extern bool CreateEnvironmentBlock(out nint environment, nint token, bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    public static extern bool DestroyEnvironmentBlock(nint environment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcessWithTokenW(nint token, uint logonFlags, string? applicationName, string? commandLine,
        uint creationFlags, nint environment, string? currentDirectory, ref StartupInfo startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool MoveFileEx(string existingFileName, string? newFileName, uint flags);

    public const int ErrorAccessDenied = 5;
    public const int ErrorAlreadyExists = 183;

    /// <summary>Unlike <c>Directory.CreateDirectory</c>, fails with <see cref="ErrorAlreadyExists"/> when the folder is already there.</summary>
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateDirectoryW")]
    public static extern bool CreateDirectory(string path, nint securityAttributes);

    /// <summary>Owner SID of a process, or null when its token cannot be read (exited, protected, other user's elevated process).</summary>
    public static string? ProcessOwnerSid(int pid)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == 0)
            return null;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token))
                return null;
            using var safe = new SafeAccessTokenHandle(token);
            using var identity = new WindowsIdentity(safe.DangerousGetHandle());
            return identity.User?.Value;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
        finally
        {
            CloseHandle(process);
        }
    }
}
