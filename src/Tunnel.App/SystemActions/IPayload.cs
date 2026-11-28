using System.IO;
namespace Tunnel.App.SystemActions;

/// <summary>The files the installer carries (embedded by M12): service exe, pinned zapret release zip and its version, mod zip.</summary>
public interface IPayload
{
    Stream ServiceExe();

    Stream ZapretZip();

    string ZapretVersion { get; }

    Stream ModZip();
}
