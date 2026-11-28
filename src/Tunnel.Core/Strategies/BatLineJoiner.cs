namespace Tunnel.Core.Strategies;

/// <summary>Joins cmd caret (<c>^</c>) continuation lines into logical lines.</summary>
public static class BatLineJoiner
{
    public static IReadOnlyList<string> Join(string text)
    {
        var lines = text.Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l).ToArray();
        var result = new List<string>();
        var i = 0;
        while (i < lines.Length)
        {
            var current = lines[i++];
            while (EndsWithContinuation(current))
            {
                current = current.TrimEnd()[..^1].TrimEnd();
                // zapret2 layout: one empty line directly after a caret is still part of the command.
                if (i < lines.Length && lines[i].Length == 0) i++;
                // A second empty line, a whitespace-only line or end of file ends the command (as in cmd).
                if (i >= lines.Length || lines[i].Trim().Length == 0) break;
                current = current + " " + lines[i++].TrimStart();
            }
            result.Add(current);
        }
        return result;
    }

    /// <summary>True when the right-trimmed line ends with an odd number of carets (an even run is literal carets).</summary>
    private static bool EndsWithContinuation(string line)
    {
        var t = line.TrimEnd();
        var n = 0;
        while (n < t.Length && t[t.Length - 1 - n] == '^') n++;
        return n % 2 == 1;
    }
}
