using System.Text;
using Tunnel.Core.Abstractions;

namespace Tunnel.Core.Strategies;

/// <summary>Builds <c>lists\tunnel-discord.txt</c>, the Discord-only hostlist (spec 7.1).</summary>
public static class HostlistGenerator
{
    public const string FileName = "tunnel-discord.txt";
    private const string SourceFileName = "list-general.txt";
    private const string CloudflareEch = "cloudflare-ech.com";

    private static readonly string[] BaseDomains =
    [
        "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media", "discordcdn.com",
        "discord.dev", "discord.new", "discord.gift", "discordstatus.com", "dis.gd", "discord.co",
    ];

    public static IReadOnlyList<string> Build(IEnumerable<string> listGeneralLines, HostlistOptions options)
    {
        var set = new HashSet<string>(BaseDomains, StringComparer.Ordinal);
        foreach (var line in listGeneralLines)
        {
            var entry = line.Trim().ToLowerInvariant();
            if (entry.Length == 0 || entry.StartsWith('#')) continue;
            if (entry.StartsWith("discord", StringComparison.Ordinal) || entry == "dis.gd") set.Add(entry);
        }
        if (options.IncludeCloudflareEch) set.Add(CloudflareEch);
        return set.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Reads <c>lists\list-general.txt</c> and atomically writes <c>lists\tunnel-discord.txt</c> (LF, no BOM).</summary>
    public static void Write(string versionDir, HostlistOptions options)
    {
        var lists = Path.Combine(versionDir, "lists");
        var entries = Build(File.ReadLines(Path.Combine(lists, SourceFileName)), options);
        var target = Path.Combine(lists, FileName);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, string.Concat(entries.Select(e => e + "\n")), new UTF8Encoding(false));
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
