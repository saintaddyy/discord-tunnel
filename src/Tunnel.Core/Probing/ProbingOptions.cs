namespace Tunnel.Core.Probing;

/// <summary>Prober and health-check timing (spec 9 leaves the values to the builder; plan M3).</summary>
public sealed record ProbingOptions
{
    /// <summary>Wait after winws started before the first check.</summary>
    public TimeSpan SettleAfterStart { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Upper bound for all checks of one strategy (and of the baseline).</summary>
    public TimeSpan PerStrategyTimeout { get; init; } = TimeSpan.FromSeconds(25);

    /// <summary>One request.</summary>
    public TimeSpan CheckTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>How long the service waits for the mod's <c>reportProbeResult</c>.</summary>
    public TimeSpan ModReplyTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Periodic HTTPS health check while the bypass runs.</summary>
    public TimeSpan HealthCheckInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>A voice report older than this no longer counts as "in a call".</summary>
    public TimeSpan CallReportMaxAge { get; init; } = TimeSpan.FromSeconds(30);
}
