using System.IO;
using System.ComponentModel;

namespace Tunnel.App.SystemActions;

/// <summary><c>&lt;System32&gt;\WindowsPowerShell\v1.0\powershell.exe -Command "Add-MpPreference -ExclusionPath '…'"</c>.</summary>
public sealed class Defender : IDefender
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public static string Exe => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    public void AddExclusion(string path) => Run(BuildArgs(true, path));

    public void RemoveExclusion(string path) => Run(BuildArgs(false, path));

    /// <summary>The path goes into a PowerShell single-quoted literal, so the only special character is <c>'</c> (doubled).</summary>
    public static IReadOnlyList<string> BuildArgs(bool add, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var cmdlet = add ? "Add-MpPreference" : "Remove-MpPreference";
        return ["-NoProfile", "-NonInteractive", "-Command", $"{cmdlet} -ExclusionPath '{path.Replace("'", "''")}'"];
    }

    private static void Run(IReadOnlyList<string> args)
    {
        ProcessRunner.Result r;
        try
        {
            r = ProcessRunner.Run(Exe, args, Timeout);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or TimeoutException)
        {
            throw new DefenderUnavailableException("PowerShell could not be run: " + e.Message, e);
        }
        if (r.ExitCode != 0)
            throw new DefenderUnavailableException($"Defender refused (exit {r.ExitCode}): {r.Output}");
    }
}
