using System.IO;
using System.Reflection;
using Tunnel.Contracts;
using Tunnel.Core.Updates;

namespace Tunnel.App.SystemActions;

/// <summary>Manifest resources <c>payload/TunnelService.exe</c>, <c>payload/zapret.version</c>, <c>payload/zapret.sha256</c>, <c>payload/mod.zip</c>.</summary>
public sealed class EmbeddedPayload(Assembly? assembly = null) : IPayload
{
    public const string ServiceExeName = "payload/TunnelService.exe", ZapretVersionName = "payload/zapret.version",
        ZapretSha256Name = "payload/zapret.sha256", ModZipName = "payload/mod.zip";

    /// <summary>Every resource of a complete installer, in the order package.ps1 writes them.</summary>
    public static readonly IReadOnlyList<string> AllNames = [ServiceExeName, ZapretVersionName, ZapretSha256Name, ModZipName];

    private readonly Assembly assembly = assembly ?? typeof(EmbeddedPayload).Assembly;

    public Stream ServiceExe() => Open(ServiceExeName);

    public Stream ModZip() => Open(ModZipName);

    public string ZapretVersion
    {
        get
        {
            var v = ReadText(ZapretVersionName);
            return TunnelPaths.IsSafeVersion(v) ? v : throw new InvalidOperationException($"Bad embedded zapret version '{v}'");
        }
    }

    public string ZapretSha256
    {
        get
        {
            var h = ReadText(ZapretSha256Name);
            return ReleaseDownload.IsSha256Hex(h) ? h.ToLowerInvariant() : throw new InvalidOperationException($"Bad embedded zapret SHA-256 '{h}'");
        }
    }

    /// <summary>True when every payload resource is present (false in a build without package.ps1's payload).</summary>
    public bool IsComplete => AllNames.All(n => assembly.GetManifestResourceInfo(n) is not null);

    private string ReadText(string name)
    {
        using var reader = new StreamReader(Open(name));
        return reader.ReadToEnd().Trim();
    }

    private Stream Open(string name) =>
        assembly.GetManifestResourceStream(name)
        ?? throw new InvalidOperationException($"Installer payload '{name}' is missing from this build of Tunnel.exe.");
}
