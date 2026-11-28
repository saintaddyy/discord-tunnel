using System.IO;
using System.Reflection;
using Tunnel.Contracts;

namespace Tunnel.App.SystemActions;

/// <summary>Manifest resources <c>payload/TunnelService.exe</c>, <c>payload/zapret.zip</c>, <c>payload/zapret.version</c>, <c>payload/mod.zip</c>.</summary>
public sealed class EmbeddedPayload(Assembly? assembly = null) : IPayload
{
    public const string ServiceExeName = "payload/TunnelService.exe", ZapretZipName = "payload/zapret.zip",
        ZapretVersionName = "payload/zapret.version", ModZipName = "payload/mod.zip";

    private readonly Assembly assembly = assembly ?? typeof(EmbeddedPayload).Assembly;

    public Stream ServiceExe() => Open(ServiceExeName);

    public Stream ZapretZip() => Open(ZapretZipName);

    public Stream ModZip() => Open(ModZipName);

    public string ZapretVersion
    {
        get
        {
            using var reader = new StreamReader(Open(ZapretVersionName));
            var v = reader.ReadToEnd().Trim();
            return TunnelPaths.IsSafeVersion(v) ? v : throw new InvalidOperationException($"Bad embedded zapret version '{v}'");
        }
    }

    /// <summary>True when every payload resource is present (false in a build without M12's packaging).</summary>
    public bool IsComplete => new[] { ServiceExeName, ZapretZipName, ZapretVersionName, ModZipName }
        .All(n => assembly.GetManifestResourceInfo(n) is not null);

    private Stream Open(string name) =>
        assembly.GetManifestResourceStream(name)
        ?? throw new InvalidOperationException($"Installer payload '{name}' is missing from this build of Tunnel.exe.");
}
