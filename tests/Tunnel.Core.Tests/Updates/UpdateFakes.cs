using Tunnel.Core.Abstractions;
using Tunnel.Core.Updates;

namespace Tunnel.Core.Tests.Updates;

internal sealed class FakeCatalog(bool supported) : IStrategyCatalog
{
    public List<string> LoadedDirs { get; } = [];

    public IReadOnlyList<StrategyInfo> Load(string versionDir, HostlistOptions options)
    {
        LoadedDirs.Add(versionDir);
        var launch = new WinwsLaunch(Path.Combine(versionDir, "bin", "winws.exe"), [], Path.Combine(versionDir, "bin"));
        return supported
            ? [new StrategyInfo("general", "general.bat", true, null, launch), new StrategyInfo("general (ALT5)", "general (ALT5).bat", false, "x", null)]
            : [new StrategyInfo("general", "general.bat", false, "unknown variable", null)];
    }
}

internal sealed class FakeVerifier(bool valid) : IAuthenticodeVerifier
{
    public List<string> Checked { get; } = [];

    public bool IsValid(string filePath)
    {
        Checked.Add(filePath);
        return valid && File.Exists(filePath);
    }
}

internal static class ReleaseTree
{
    public static readonly string[] Files = ["bin/winws.exe", "bin/WinDivert.dll", "bin/WinDivert64.sys", "lists/list-general.txt", "general.bat"];

    public static void Write(string dir, params string[] skip)
    {
        foreach (var f in Files.Except(skip))
        {
            var p = Path.Combine(dir, f);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, f);
        }
    }
}
