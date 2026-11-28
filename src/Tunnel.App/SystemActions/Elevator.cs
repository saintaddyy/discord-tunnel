using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace Tunnel.App.SystemActions;

/// <summary><c>ShellExecute</c> verb <c>runas</c> of <see cref="Environment.ProcessPath"/> with one argument from <see cref="StartupPlan.Verbs"/>.</summary>
public sealed class Elevator(Func<ProcessStartInfo, bool>? start = null, string? exePath = null) : IElevator
{
    private const int ErrorCancelled = 1223;

    private readonly Func<ProcessStartInfo, bool> start = start ?? (psi =>
    {
        using var p = Process.Start(psi);
        return true;
    });

    public bool Relaunch(string verb)
    {
        if (!StartupPlan.Verbs.Contains(verb, StringComparer.Ordinal))
            throw new ArgumentException($"Unknown verb '{verb}'", nameof(verb));
        var exe = exePath ?? Environment.ProcessPath ?? throw new InvalidOperationException("Own exe path unknown");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", Arguments = verb };
        try
        {
            return start(psi);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
    }

    /// <summary>True when this process runs with a full (elevated) administrator token.</summary>
    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
