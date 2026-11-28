namespace Tunnel.App.SystemActions;

/// <summary>Relaunches Tunnel.exe elevated with exactly one fixed verb (owner decision 1).</summary>
public interface IElevator
{
    /// <summary>False when the user cancelled the UAC prompt. Throws <see cref="ArgumentException"/> for an unknown verb.</summary>
    bool Relaunch(string verb);
}
