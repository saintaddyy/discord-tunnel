using System.Text;
using Tunnel.Contracts;

namespace Tunnel.Core.Tests.Injection;

/// <summary>A fake <c>%LOCALAPPDATA%</c> with Discord layouts under a temp folder (never the real one).</summary>
public sealed class FakeDiscordTree : IDisposable
{
    public string LocalAppData { get; } = Directory.CreateTempSubdirectory("tunnel-fake-lad-").FullName;

    public string LoaderPath => TunnelPaths.User.LoaderPath(LocalAppData);

    public static byte[] StockBytes { get; } = new UTF8Encoding(false).GetBytes(TunnelConstants.StockIndexLine);

    /// <summary>Creates <c>&lt;variant&gt;\app-&lt;ver&gt;\modules\discord_desktop_core-&lt;n&gt;\discord_desktop_core\index.js</c>.</summary>
    public string AddCore(string variantFolder, string appVersion, int core, byte[]? content = null)
    {
        var dir = Path.Combine(LocalAppData, variantFolder, "app-" + appVersion, "modules", $"discord_desktop_core-{core}", "discord_desktop_core");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "index.js");
        File.WriteAllBytes(file, content ?? StockBytes);
        return file;
    }

    public void AddResources(string variantFolder, string appVersion, bool appAsar = true, bool underscoreAppAsar = false)
    {
        var dir = Directory.CreateDirectory(Path.Combine(LocalAppData, variantFolder, "app-" + appVersion, "resources")).FullName;
        if (appAsar)
            File.WriteAllBytes(Path.Combine(dir, "app.asar"), [1]);
        if (underscoreAppAsar)
            File.WriteAllBytes(Path.Combine(dir, "_app.asar"), [2]);
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(LocalAppData, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(LocalAppData, recursive: true);
    }
}
