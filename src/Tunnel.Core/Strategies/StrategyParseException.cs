namespace Tunnel.Core.Strategies;

/// <summary>A strategy file uses something the parser does not recognise; the strategy is then "unsupported".</summary>
public sealed class StrategyParseException(string message) : Exception(message)
{
    public const string NoStartLine = "no start line";
}
