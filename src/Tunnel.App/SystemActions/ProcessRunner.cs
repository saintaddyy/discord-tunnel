using System.IO;
using System.ComponentModel;
using System.Diagnostics;

namespace Tunnel.App.SystemActions;

/// <summary>Runs a system tool by absolute path (index rule 6) with <see cref="ProcessStartInfo.ArgumentList"/>, hidden, and waits.</summary>
internal static class ProcessRunner
{
    public sealed record Result(int ExitCode, string Output);

    public static Result Run(string exe, IReadOnlyList<string> args, TimeSpan timeout)
    {
        if (!Path.IsPathFullyQualified(exe))
            throw new ArgumentException("System tools are started by absolute path only", nameof(exe));

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.SystemDirectory,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{Path.GetFileName(exe)} did not start");
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout))
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            throw new TimeoutException($"{Path.GetFileName(exe)} timed out");
        }
        p.WaitForExit();
        return new Result(p.ExitCode, (stdout.Result + " " + stderr.Result).Trim());
    }
}
