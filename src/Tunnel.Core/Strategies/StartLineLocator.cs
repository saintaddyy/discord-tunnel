namespace Tunnel.Core.Strategies;

/// <summary>Finds the single <c>start … winws…</c> line of a strategy file.</summary>
public static class StartLineLocator
{
    public static string Find(IReadOnlyList<string> lines)
    {
        string? found = null;
        var startLines = 0;
        foreach (var line in lines)
        {
            if (!IsStartCommand(line)) continue;
            startLines++;
            if (line.Contains("winws", StringComparison.OrdinalIgnoreCase)) found ??= line;
        }
        if (found is null) throw new StrategyParseException(StrategyParseException.NoStartLine);
        if (startLines > 1) throw new StrategyParseException("second start line");
        return found;
    }

    /// <summary>Line text after trimming and dropping one leading <c>@</c>.</summary>
    internal static string Body(string line)
    {
        var t = line.Trim();
        return t.StartsWith('@') ? t[1..].TrimStart() : t;
    }

    internal static bool IsStartCommand(string line)
    {
        var body = Body(line);
        if (!body.StartsWith("start", StringComparison.OrdinalIgnoreCase)) return false;
        return body.Length == 5 || char.IsWhiteSpace(body[5]) || body[5] == '"';
    }
}
