using System.Text.RegularExpressions;

namespace Tunnel.Core.Strategies;

/// <summary>The winws command of a strategy file: raw tokens, variables not expanded.</summary>
public sealed record StrategyCommand(string ExeToken, IReadOnlyList<string> Args, IReadOnlyDictionary<string, string> SetVariables);

public static partial class StrategyCommandReader
{
    public static StrategyCommand Read(string batText)
    {
        if (batText.Contains("enabledelayedexpansion", StringComparison.OrdinalIgnoreCase))
            throw new StrategyParseException("delayed expansion");

        var lines = BatLineJoiner.Join(batText);
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var m = SetLine().Match(line);
            if (m.Success) vars[m.Groups[1].Value] = m.Groups[2].Value;
        }

        var start = StartLineLocator.Body(StartLineLocator.Find(lines));
        var tokens = BatTokenizer.Tokenize(start);
        // tokens[0] is "start"; tokens[1] must be the quoted window title.
        if (tokens.Count < 2 || !tokens[1].StartedQuoted) throw new StrategyParseException("start line has no quoted title");
        var i = 2;
        while (i < tokens.Count && tokens[i].Text.StartsWith('/')) i++;
        if (i >= tokens.Count) throw new StrategyParseException("start line has no program");
        return new StrategyCommand(tokens[i].Text, tokens.Skip(i + 1).Select(t => t.Text).ToArray(), vars);
    }

    [GeneratedRegex("""^\s*@?set\s+"([A-Za-z_][A-Za-z0-9_]*)=([^"]*)"\s*$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetLine();
}
