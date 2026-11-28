using System.Diagnostics;
using Tunnel.Platform.Zapret;

namespace Tunnel.Platform.Tests.Zapret;

public sealed class JobObjectTests
{
    [Fact]
    public void Dispose_KillsAssignedProcess()
    {
        var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "PING.EXE"))
        {
            ArgumentList = { "-n", "30", "127.0.0.1" }, CreateNoWindow = true, UseShellExecute = false,
        })!;
        try
        {
            var job = new JobObject();
            job.Assign(p);
            job.Dispose();
            Assert.True(p.WaitForExit(3000));
        }
        finally
        {
            if (!p.HasExited) p.Kill();
        }
    }

    [Fact]
    public void Dispose_Twice_DoesNotThrow()
    {
        var job = new JobObject();
        job.Dispose();
        job.Dispose();
    }

    [Fact]
    public void Assign_AfterDispose_Throws()
    {
        var job = new JobObject();
        job.Dispose();
        Assert.Throws<ObjectDisposedException>(() => job.Assign(Process.GetCurrentProcess()));
    }
}
