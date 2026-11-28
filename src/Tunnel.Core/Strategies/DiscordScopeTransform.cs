namespace Tunnel.Core.Strategies;

/// <summary>
/// Keeps only the Discord part of a strategy (spec 7.1). Rule-based by profile content, never by position,
/// count or profile name. Works on raw (unexpanded) arguments.
/// </summary>
public static class DiscordScopeTransform
{
    public const string TunnelHostlistArg = "--hostlist=%LISTS%tunnel-discord.txt";

    private const string NewProfile = "--new";
    private static readonly string[] ProfileStartPrefixes = ["--filter-", "--hostlist", "--ipset", "--template", "--import", "--name"];
    private static readonly string[] DropMarkers = ["list-google.txt", "ipset-all.txt", "%GameFilter"];

    private enum Kind { Template, Discord, Drop, General }

    public static IReadOnlyList<string> Apply(IReadOnlyList<string> args)
    {
        var segments = Split(args);

        // Global prefix: leading tokens of segment 0 before the first profile token.
        var first = segments[0];
        var prefixLength = first.FindIndex(t => ProfileStartPrefixes.Any(p => t.StartsWith(p, StringComparison.Ordinal)));
        if (prefixLength < 0) prefixLength = first.Count;
        var result = new List<string>();
        foreach (var token in first.Take(prefixLength))
        {
            var cleaned = CleanWinDivertFilter(token);
            if (cleaned is not null) result.Add(cleaned);
        }
        segments[0] = first.Skip(prefixLength).ToList();

        var kept = new List<List<string>>();
        var hasDiscord = false;
        foreach (var segment in segments)
        {
            if (segment.Count == 0) continue;
            switch (Classify(segment))
            {
                case Kind.Template:
                    kept.Add(segment);
                    break;
                case Kind.Discord:
                    kept.Add(segment);
                    hasDiscord = true;
                    break;
                case Kind.General:
                    kept.Add(ReplaceGeneralHostlists(segment));
                    hasDiscord = true;
                    break;
                case Kind.Drop:
                    break;
            }
        }
        if (!hasDiscord) throw new StrategyParseException("no Discord profile");

        for (var i = 0; i < kept.Count; i++)
        {
            if (i > 0) result.Add(NewProfile);
            result.AddRange(kept[i]);
        }
        return result;
    }

    private static List<List<string>> Split(IReadOnlyList<string> args)
    {
        var segments = new List<List<string>> { new() };
        foreach (var a in args)
        {
            if (a == NewProfile) segments.Add([]);
            else segments[^1].Add(a);
        }
        return segments;
    }

    /// <summary>Removes GameFilter entries from <c>--wf-tcp*</c>/<c>--wf-udp*</c>; null when nothing is left.</summary>
    private static string? CleanWinDivertFilter(string token)
    {
        if (!token.StartsWith("--wf-tcp", StringComparison.Ordinal) && !token.StartsWith("--wf-udp", StringComparison.Ordinal)) return token;
        var eq = token.IndexOf('=');
        if (eq < 0) return token;
        var entries = token[(eq + 1)..].Split(',')
            .Where(e => e.Length > 0 && !e.Contains("%GameFilter", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return entries.Length == 0 ? null : token[..(eq + 1)] + string.Join(',', entries);
    }

    private static Kind Classify(List<string> segment)
    {
        if (segment.Any(t => t.StartsWith("--template", StringComparison.Ordinal))) return Kind.Template;
        if (segment.Any(t => ListContains(t, "--filter-l7=", "discord") || ListContains(t, "--hostlist-domains=", "discord.media")))
            return Kind.Discord;
        if (segment.Any(t => DropMarkers.Any(m => t.Contains(m, StringComparison.OrdinalIgnoreCase)))) return Kind.Drop;
        if (segment.Any(t => IsHostlist(t) && t.Contains("list-general.txt", StringComparison.OrdinalIgnoreCase))) return Kind.General;
        var text = string.Join(' ', segment);
        throw new StrategyParseException("unknown profile: " + (text.Length > 80 ? text[..80] : text));
    }

    private static bool ListContains(string token, string prefix, string value) =>
        token.StartsWith(prefix, StringComparison.Ordinal) &&
        token[prefix.Length..].Split(',').Any(v => v.Equals(value, StringComparison.OrdinalIgnoreCase));

    private static bool IsHostlist(string token) => token.StartsWith("--hostlist=", StringComparison.Ordinal);

    private static List<string> ReplaceGeneralHostlists(List<string> segment)
    {
        var result = new List<string>();
        var inserted = false;
        foreach (var t in segment)
        {
            if (IsHostlist(t) && t.Contains("list-general", StringComparison.OrdinalIgnoreCase))
            {
                if (!inserted) result.Add(TunnelHostlistArg);
                inserted = true;
            }
            else result.Add(t);
        }
        return result;
    }
}
