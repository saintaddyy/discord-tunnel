namespace Tunnel.Core.Abstractions;

/// <summary>Counts running Discord processes (M10).</summary>
public interface IDiscordProcessMonitor
{
    int Count { get; }

    event Action<int>? CountChanged;
}
