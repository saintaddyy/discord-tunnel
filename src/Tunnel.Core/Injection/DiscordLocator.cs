using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Injection;

/// <summary>Finds Discord desktop installs under one user's <c>%LOCALAPPDATA%</c> (spec 5 layout).</summary>
public static class DiscordLocator
{
    public const string AppPrefix = "app-";
    public const string CoreModulePrefix = "discord_desktop_core-";

    public static string FolderName(DiscordVariant v) => v switch
    {
        DiscordVariant.Stable => "Discord",
        DiscordVariant.Ptb => "DiscordPTB",
        DiscordVariant.Canary => "DiscordCanary",
        _ => throw new ArgumentOutOfRangeException(nameof(v), v, null),
    };

    public static string Root(string localAppData, DiscordVariant v) => Path.Combine(localAppData, FolderName(v));

    /// <summary>Variants whose folder exists; <c>app-*</c> sorted by <see cref="Version"/>; index files of all apps and all core modules.</summary>
    public static IReadOnlyList<DiscordInstall> Find(string localAppData)
    {
        var result = new List<DiscordInstall>();
        foreach (var variant in Enum.GetValues<DiscordVariant>())
        {
            var root = Root(localAppData, variant);
            if (Directory.Exists(root))
                result.Add(Scan(variant, root));
        }
        return result;
    }

    private static DiscordInstall Scan(DiscordVariant variant, string root)
    {
        var apps = new List<(Version Version, string Name, string Dir)>();
        foreach (var dir in SafeDirectories(root, AppPrefix + "*"))
        {
            var name = Path.GetFileName(dir);
            if (Version.TryParse(name[AppPrefix.Length..], out var v))
                apps.Add((v, name[AppPrefix.Length..], dir));
        }
        apps.Sort((a, b) => a.Version.CompareTo(b.Version));

        var indexFiles = new List<string>();
        var vencord = false;
        foreach (var app in apps)
        {
            var cores = SafeDirectories(Path.Combine(app.Dir, "modules"), CoreModulePrefix + "*")
                .Select(d => (Dir: d, N: int.TryParse(Path.GetFileName(d)[CoreModulePrefix.Length..], out var n) ? n : int.MaxValue))
                .OrderBy(c => c.N).ThenBy(c => c.Dir, StringComparer.OrdinalIgnoreCase);
            foreach (var core in cores)
            {
                var index = Path.Combine(core.Dir, "discord_desktop_core", "index.js");
                if (File.Exists(index))
                    indexFiles.Add(index);
            }
            var resources = Path.Combine(app.Dir, "resources");
            if (File.Exists(Path.Combine(resources, "_app.asar")) && File.Exists(Path.Combine(resources, "app.asar")))
                vencord = true;
        }

        return new DiscordInstall(variant, root, apps.Count > 0 ? apps[^1].Name : null, indexFiles, vencord);
    }

    private static IEnumerable<string> SafeDirectories(string dir, string pattern)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetDirectories(dir, pattern) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
