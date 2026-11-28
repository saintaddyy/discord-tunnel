namespace Tunnel.Core.Lifecycle;

public sealed record LifecycleOptions
{
    /// <summary>After the last Discord process exits the bypass keeps running this long (covers Discord restarting itself for an update).</summary>
    public TimeSpan ExitGrace { get; init; } = TimeSpan.FromSeconds(10);
}
