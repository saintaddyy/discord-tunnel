namespace Tunnel.Core.Lifecycle;

/// <summary>
/// Decides whether the bypass should run (spec 7.1 lifecycle, 11.1 Q1): it follows auto-on when Discord starts, a manual
/// override lasts until the last Discord process exits (+ <see cref="LifecycleOptions.ExitGrace"/>), and the bypass never runs
/// while no Discord process exists. Thread-safe; <see cref="ShouldRunChanged"/> is raised outside the lock, only on a real change.
/// </summary>
public sealed class BypassLifecycle(TimeProvider time, LifecycleOptions options, bool autoOn)
{
    private readonly Lock _lock = new();
    private bool _autoOn = autoOn;
    private int _count;
    private ITimer? _grace;
    private long _graceGeneration;
    private bool _shouldRun;
    private bool? _manual;

    public event Action<bool>? ShouldRunChanged;

    public bool ShouldRun { get { lock (_lock) return _shouldRun; } }

    public bool? ManualOverride { get { lock (_lock) return _manual; } }

    /// <summary>A Discord process runs, or the exit grace is still pending.</summary>
    public bool DiscordPresent { get { lock (_lock) return _count > 0 || _grace is not null; } }

    public void OnDiscordCount(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        bool? changed;
        lock (_lock)
        {
            var previous = _count;
            _count = count;
            if (previous == 0 && count > 0)
            {
                CancelGrace();
                changed = Set(_manual ?? _autoOn);
            }
            else if (previous > 0 && count == 0)
            {
                StartGrace();
                changed = null;
            }
            else
            {
                changed = null;
            }
        }
        Raise(changed);
    }

    /// <summary>Manual on/off from the panel or the Tunnel window. Refused (false, nothing changes) while no Discord is present.</summary>
    public bool OnManual(bool enabled)
    {
        bool? changed;
        lock (_lock)
        {
            if (_count == 0 && _grace is null)
                return false;
            _manual = enabled;
            changed = Set(enabled);
        }
        Raise(changed);
        return true;
    }

    /// <summary>Stores the setting; it takes effect at the next Discord start.</summary>
    public void OnAutoOnChanged(bool autoOn)
    {
        lock (_lock)
            _autoOn = autoOn;
    }

    private void StartGrace()
    {
        CancelGrace();
        var generation = ++_graceGeneration;
        _grace = time.CreateTimer(_ => OnGraceExpired(generation), null, options.ExitGrace, Timeout.InfiniteTimeSpan);
    }

    private void CancelGrace()
    {
        _grace?.Dispose();
        _grace = null;
        _graceGeneration++;
    }

    private void OnGraceExpired(long generation)
    {
        bool? changed;
        lock (_lock)
        {
            if (generation != _graceGeneration || _count > 0)
                return;
            _grace?.Dispose();
            _grace = null;
            _manual = null;
            changed = Set(false);
        }
        Raise(changed);
    }

    /// <returns>The new value if it changed, else null.</returns>
    private bool? Set(bool value)
    {
        if (_shouldRun == value)
            return null;
        _shouldRun = value;
        return value;
    }

    private void Raise(bool? changed)
    {
        if (changed is { } v)
            ShouldRunChanged?.Invoke(v);
    }
}
