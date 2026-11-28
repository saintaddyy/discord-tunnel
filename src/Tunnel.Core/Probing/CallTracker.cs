using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Probing;

/// <summary>Last voice report from the mod; a call counts as active only while that report is fresh (mod gone → no call).</summary>
public sealed class CallTracker(TimeProvider time, TimeSpan maxAge)
{
    private readonly Lock _lock = new();
    private VoiceReportArgs? _last;
    private DateTimeOffset _at;

    public void Report(VoiceReportArgs v)
    {
        lock (_lock)
        {
            _last = v;
            _at = time.GetUtcNow();
        }
    }

    /// <summary>Last report says InCall and is younger than maxAge.</summary>
    public bool CallActive
    {
        get
        {
            lock (_lock)
                return _last is { InCall: true } && time.GetUtcNow() - _at < maxAge;
        }
    }

    public VoiceReportArgs? Last { get { lock (_lock) return _last; } }

    public int? PingMs { get { lock (_lock) return _last?.PingMs; } }
}
