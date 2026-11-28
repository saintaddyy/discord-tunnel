using System.Diagnostics;

namespace Tunnel.Platform.Tests.Pipes;

/// <summary>A renamed copy of PING.EXE running from a temp folder (pinging 127.0.0.1 for ~10 s); killed and deleted on dispose.</summary>
internal sealed class TestProcess : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("tunnel-auth-").FullName;
    public string ExePath { get; }
    public Process Process { get; }

    public TestProcess(string relativeExe)
    {
        ExePath = Path.Combine(Root, relativeExe);
        Directory.CreateDirectory(Path.GetDirectoryName(ExePath)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), ExePath);
        var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        psi.ArgumentList.Add("-n");
        psi.ArgumentList.Add("10");
        psi.ArgumentList.Add("127.0.0.1");
        Process = Process.Start(psi)!;
    }

    public void Dispose()
    {
        try
        {
            Process.Kill();
            Process.WaitForExit(5000);
        }
        catch (InvalidOperationException)
        {
        }
        Process.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
