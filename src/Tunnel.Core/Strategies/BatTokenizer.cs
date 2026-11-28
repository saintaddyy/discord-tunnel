using System.Text;

namespace Tunnel.Core.Strategies;

public sealed record BatToken(string Text, bool StartedQuoted);

/// <summary>Splits one logical cmd line into arguments the way cmd + the C runtime would for winws.</summary>
public static class BatTokenizer
{
    public static IReadOnlyList<BatToken> Tokenize(string line)
    {
        var tokens = new List<BatToken>();
        var sb = new StringBuilder();
        var inToken = false;
        var startedQuoted = false;
        var inQuotes = false;

        void Flush()
        {
            if (inToken) tokens.Add(new BatToken(sb.ToString(), startedQuoted));
            sb.Clear();
            inToken = false;
            startedQuoted = false;
        }

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"') inQuotes = false;
                else sb.Append(c);
                continue;
            }
            switch (c)
            {
                case ' ' or '\t':
                    Flush();
                    break;
                case '"':
                    if (!inToken) startedQuoted = true;
                    inToken = true;
                    inQuotes = true;
                    break;
                case '^':
                    inToken = true;
                    if (i + 1 < line.Length) sb.Append(line[++i]);
                    break;
                case '&' or '|' or '<' or '>':
                    throw new StrategyParseException("shell operator");
                default:
                    inToken = true;
                    sb.Append(c);
                    break;
            }
        }
        if (inQuotes) throw new StrategyParseException("unbalanced quote");
        Flush();
        return tokens;
    }
}
