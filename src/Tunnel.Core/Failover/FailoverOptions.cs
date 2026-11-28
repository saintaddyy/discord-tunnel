namespace Tunnel.Core.Failover;

/// <summary>Failover trigger and anti-flapping values (spec 7.1, decision 17, 11.1 Q4).</summary>
public sealed record FailoverOptions
{
    /// <summary>Decision 17: a call whose voice is definitely lost for longer than this triggers failover. Fixed, not a tunable.</summary>
    public static TimeSpan VoiceLostThreshold { get; } = TimeSpan.FromSeconds(10);

    /// <summary>Consecutive failed health checks (Discord down, control up) that trigger failover.</summary>
    public int HealthFailuresToTrigger { get; init; } = 3;

    /// <summary>Minimum time between two automatic switches.</summary>
    public TimeSpan SwitchCooldown { get; init; } = TimeSpan.FromSeconds(60);

    public int MaxSwitchesPerWindow { get; init; } = 3;

    public TimeSpan SwitchWindow { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>A voice report older than this is ignored (the mod reports every 5 s during a call; same value as CallReportMaxAge).</summary>
    public TimeSpan VoiceReportMaxAge { get; init; } = TimeSpan.FromSeconds(30);
}
