namespace Tunnel.App.SystemActions;

/// <summary>Registers <c>TunnelService</c> (LocalSystem, Automatic, restart on failure). Only <see cref="Exists"/> works unelevated.</summary>
public interface IServiceInstaller
{
    bool Exists();

    void CreateOrUpdate(string exePath);

    void Start();

    /// <summary>No-op when the service is not running.</summary>
    void Stop();

    void Delete();
}
