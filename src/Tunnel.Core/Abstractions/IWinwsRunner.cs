namespace Tunnel.Core.Abstractions;

/// <summary>Runs one winws process inside a kill-on-close Job Object (M2).</summary>
public interface IWinwsRunner
{
    Task<WinwsStartResult> StartAsync(WinwsLaunch launch, CancellationToken ct);

    Task StopAsync();

    bool IsRunning { get; }

    /// <summary>Exit code; raised only for unexpected exits (not after <see cref="StopAsync"/>).</summary>
    event Action<int>? Exited;
}
