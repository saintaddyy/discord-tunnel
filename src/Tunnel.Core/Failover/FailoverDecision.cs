namespace Tunnel.Core.Failover;

/// <summary>What the host should do after a failover input.</summary>
public abstract record FailoverDecision
{
    private FailoverDecision() { }

    /// <summary>Nothing to do.</summary>
    public sealed record None : FailoverDecision;

    /// <summary>Restart winws with this strategy.</summary>
    public sealed record SwitchTo(string StrategyId) : FailoverDecision;

    /// <summary>All candidates tried: restart with <paramref name="ReturnTo"/> (keep the current one if null) and show red NoWorkingStrategy.</summary>
    public sealed record GiveUp(string? ReturnTo) : FailoverDecision;
}
