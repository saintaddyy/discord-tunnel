using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Tunnel.Platform.Zapret;

/// <summary>
/// Unnamed, non-inheritable Job Object with <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>: when the handle is closed
/// (Dispose, or the owning process dies), every assigned process is killed (spec 4, 7.1 process hygiene).
/// </summary>
public sealed class JobObject : IDisposable
{
    private readonly SafeJobHandle _handle;

    public unsafe JobObject()
    {
        _handle = NativeMethods.CreateJobObject(IntPtr.Zero, null);
        if (_handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            _handle.Dispose();
            throw new Win32Exception(error, "CreateJobObject failed");
        }

        var info = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!NativeMethods.SetInformationJobObject(_handle, NativeMethods.JobObjectExtendedLimitInformation, &info,
                (uint)sizeof(NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))
        {
            var error = Marshal.GetLastPInvokeError();
            _handle.Dispose();
            throw new Win32Exception(error, "SetInformationJobObject failed");
        }
    }

    public void Assign(Process p)
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        if (!NativeMethods.AssignProcessToJobObject(_handle, p.SafeHandle))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "AssignProcessToJobObject failed");
    }

    public void Dispose() => _handle.Dispose();
}
