using System.IO;
namespace Tunnel.App.SystemActions;

/// <summary>
/// The files the installer carries (embedded by build/package.ps1): service exe, mod zip, and the pinned zapret version with the
/// SHA-256 of its release zip (from approved-versions.json at build time). The zapret zip itself is not carried: it is downloaded
/// from flowseal's GitHub release during the install and must have exactly <see cref="ZapretSha256"/>.
/// </summary>
public interface IPayload
{
    Stream ServiceExe();

    string ZapretVersion { get; }

    /// <summary>Lowercase hex SHA-256 of <c>zapret-discord-youtube-&lt;ZapretVersion&gt;.zip</c>.</summary>
    string ZapretSha256 { get; }

    Stream ModZip();
}
