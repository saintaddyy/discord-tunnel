using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tunnel.Contracts;

namespace Tunnel.Core.Injection;

/// <summary>
/// Prepends / removes Tunnel's fail-safe line in Discord's core-module <c>index.js</c> (spec 7.3).
/// Works on raw bytes so that unpatch restores the original byte for byte (BOM, CRLF, trailing newline).
/// </summary>
public static partial class IndexJsPatcher
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [GeneratedRegex("""^try \{ require\(("(?:[^"\\]|\\.)*")\); \} catch \(e\) \{\} // tunnel\r?$""", RegexOptions.CultureInvariant)]
    private static partial Regex OurLine();

    /// <summary><c>try { require("&lt;path&gt;"); } catch (e) {} // tunnel</c>; the path is a JSON string literal, pure ASCII.</summary>
    public static string PatchLine(string loaderPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(loaderPath);
        // The default encoder escapes every non-ASCII char as \uXXXX and '\' as "\\": a valid, ASCII-only JS string literal.
        return $"try {{ require({JsonSerializer.Serialize(loaderPath)}); }} catch (e) {{}} {TunnelConstants.PatchMarker}";
    }

    public static PatchState Classify(byte[] content, string loaderPath)
    {
        var parsed = Parse(content);
        if (parsed.Kind == Kind.Stock)
            return PatchState.Stock;
        if (parsed.Kind == Kind.Ours)
            return parsed.Line == PatchLine(loaderPath) ? PatchState.PatchedCurrent : PatchState.PatchedOther;
        return PatchState.Foreign;
    }

    /// <summary>Stock → BOM? + line + "\n" + original; PatchedOther → re-patched; PatchedCurrent → unchanged; Foreign → throws.</summary>
    public static byte[] Patch(byte[] content, string loaderPath)
    {
        switch (Classify(content, loaderPath))
        {
            case PatchState.PatchedCurrent:
                return content;
            case PatchState.PatchedOther:
                return Patch(Unpatch(content), loaderPath);
            case PatchState.Stock:
                var bomLength = HasBom(content) ? Bom.Length : 0;
                var line = Encoding.ASCII.GetBytes(PatchLine(loaderPath) + "\n");
                var result = new byte[content.Length + line.Length];
                content.AsSpan(0, bomLength).CopyTo(result);
                line.CopyTo(result.AsSpan(bomLength));
                content.AsSpan(bomLength).CopyTo(result.AsSpan(bomLength + line.Length));
                return result;
            default:
                throw new InvalidOperationException("index.js has foreign content (another mod or an unknown Discord change); not patching.");
        }
    }

    /// <summary>Removes our first line and its "\n"; anything that is not stock + our line is returned unchanged.</summary>
    public static byte[] Unpatch(byte[] content)
    {
        var parsed = Parse(content);
        if (parsed.Kind != Kind.Ours)
            return content;
        var bomLength = HasBom(content) ? Bom.Length : 0;
        var restStart = parsed.RestStart;
        var result = new byte[content.Length - (restStart - bomLength)];
        content.AsSpan(0, bomLength).CopyTo(result);
        content.AsSpan(restStart).CopyTo(result.AsSpan(bomLength));
        return result;
    }

    private enum Kind { Stock, Ours, Foreign }

    private readonly record struct Parsed(Kind Kind, string? Line = null, int RestStart = 0);

    private static Parsed Parse(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var start = HasBom(content) ? Bom.Length : 0;
        if (!TryDecode(content, start, content.Length - start, out var text))
            return new(Kind.Foreign);
        if (IsStock(text))
            return new(Kind.Stock);

        var newline = Array.IndexOf(content, (byte)'\n', start);
        if (newline < 0)
            return new(Kind.Foreign);
        // The first line is ASCII if it is ours; decoding it from bytes keeps byte offsets exact.
        var first = Encoding.UTF8.GetString(content, start, newline - start);
        if (!OurLine().IsMatch(first))
            return new(Kind.Foreign);
        if (!TryDecode(content, newline + 1, content.Length - newline - 1, out var rest) || !IsStock(rest))
            return new(Kind.Foreign);
        return new(Kind.Ours, first.TrimEnd('\r'), newline + 1);
    }

    private static bool IsStock(string text) => text.Trim() == TunnelConstants.StockIndexLine;

    private static bool HasBom(byte[] content) => content.AsSpan().StartsWith(Bom);

    private static bool TryDecode(byte[] content, int index, int count, out string text)
    {
        try
        {
            text = StrictUtf8.GetString(content, index, count);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = "";
            return false;
        }
    }
}
