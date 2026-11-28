using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;

namespace Tunnel.Core.Failover;

/// <summary>
/// Anti-flapping failover (spec 7.1, decision 17, 11.1 Q4). Pure logic: the host feeds health checks, voice reports and a 1 s
/// <see cref="Tick"/>, and acts on the returned <see cref="FailoverDecision"/>. An "episode" runs from the first trigger until a
/// passing health check or a Connected voice report; within it every candidate is tried at most once.
/// </summary>
public sealed class FailoverController(TimeProvider time, FailoverOptions options)
{
    private static readonly FailoverDecision NoDecision = new FailoverDecision.None();

    private readonly Lock _lock = new();
    private readonly HashSet<string> _tried = [];
    private readonly List<DateTimeOffset> _switches = [];
    private IReadOnlyList<StrategyProbeResult> _ranking = [];
    private string _current = "";
    private string? _lastWorking;
    private bool _enabled = true;
    private int _healthFailures;
    private VoiceReportArgs? _voice;
    private DateTimeOffset _voiceAt;
    private DateTimeOffset? _voiceBadSince;
    private bool _pending;
    private bool _gaveUp;

    public bool Enabled
    {
        get { lock (_lock) return _enabled; }
        set
        {
            lock (_lock)
            {
                _enabled = value;
                if (!value)
                    ClearTriggers();
            }
        }
    }

    public string Current { get { lock (_lock) return _current; } }

    public string? LastWorking { get { lock (_lock) return _lastWorking; } }

    /// <summary>After a probe or a manual selection: new ranking (Ok, then Partial are candidates, in this order) and a fresh state.</summary>
    public void Reset(IReadOnlyList<StrategyProbeResult> ranking, string current, string? lastWorking)
    {
        lock (_lock)
        {
            _ranking = [.. ranking];
            _current = current;
            _lastWorking = lastWorking;
            _switches.Clear();
            EndEpisode();
        }
    }

    /// <summary>Periodic HTTPS check: <paramref name="discordOk"/> = Discord target passed, <paramref name="controlOk"/> = a control target passed.</summary>
    public FailoverDecision OnHealthCheck(bool discordOk, bool controlOk)
    {
        lock (_lock)
        {
            if (discordOk)
            {
                // HTTPS passing says nothing about voice: while the call is lost the voice episode goes on
                // (otherwise a voice-only block would cycle strategies forever and never give up).
                if (VoiceLostNow())
                {
                    _healthFailures = 0;
                    return Evaluate();
                }
                MarkWorking();
                return NoDecision;
            }
            if (!_enabled)
                return NoDecision;
            // Control down: our internet is gone, not the strategy — neither counts nor resets.
            // Healthy call: the user hears voice, so the strategy works for what matters — counter frozen.
            if (controlOk && !HealthyCall())
            {
                _healthFailures++;
                if (_healthFailures >= options.HealthFailuresToTrigger)
                    _pending = true;
            }
            return Evaluate();
        }
    }

    public FailoverDecision OnVoice(VoiceReportArgs v)
    {
        lock (_lock)
        {
            _voice = v;
            _voiceAt = time.GetUtcNow();
            if (v is { InCall: true, State: VoiceState.Connected })
            {
                // Ends the episode, but the health counter is only frozen during a healthy call (trigger (a) deferred).
                var failures = _healthFailures;
                MarkWorking();
                _healthFailures = failures;
                return NoDecision;
            }
            if (IsLost(v))
                _voiceBadSince ??= _voiceAt;
            else
                _voiceBadSince = null; // Unknown, None, InCall false
            return _enabled ? Evaluate() : NoDecision;
        }
    }

    /// <summary>Called every second by the host: fires the voice-lost timer and retries a trigger blocked by the anti-flapping limits.</summary>
    public FailoverDecision Tick()
    {
        lock (_lock)
        {
            if (!_enabled)
                return NoDecision;
            var now = time.GetUtcNow();
            if (_voiceBadSince is { } since && VoiceFresh(now) && now - since > FailoverOptions.VoiceLostThreshold)
                _pending = true;
            return Evaluate();
        }
    }

    private FailoverDecision Evaluate()
    {
        if (!_pending || !_enabled)
            return NoDecision;
        if (_gaveUp)
        {
            _pending = false;
            return NoDecision;
        }

        var candidate = _ranking
            .Where(r => r.Outcome is ProbeOutcome.Ok or ProbeOutcome.Partial)
            .OrderBy(r => r.Outcome == ProbeOutcome.Ok ? 0 : 1) // stable: keeps the ranking's order inside each group
            .Select(r => r.StrategyId)
            .FirstOrDefault(id => id != _current && !_tried.Contains(id));

        if (candidate is null)
        {
            _gaveUp = true;
            ClearTriggers();
            if (_lastWorking is not null)
                _current = _lastWorking;
            return new FailoverDecision.GiveUp(_lastWorking);
        }

        var now = time.GetUtcNow();
        _switches.RemoveAll(t => now - t >= options.SwitchWindow);
        var cooling = _switches.Count > 0 && now - _switches[^1] < options.SwitchCooldown;
        if (cooling || _switches.Count >= options.MaxSwitchesPerWindow)
            return NoDecision; // keep the trigger pending

        _tried.Add(_current);
        _current = candidate;
        _switches.Add(now);
        _pending = false;
        _healthFailures = 0;
        // The new strategy gets its own full voice-lost window.
        if (_voiceBadSince is not null)
            _voiceBadSince = now;
        return new FailoverDecision.SwitchTo(candidate);
    }

    private void MarkWorking()
    {
        _lastWorking = _current;
        EndEpisode();
    }

    private void EndEpisode()
    {
        _tried.Clear();
        _gaveUp = false;
        ClearTriggers();
    }

    private void ClearTriggers()
    {
        _pending = false;
        _healthFailures = 0;
        _voiceBadSince = null;
    }

    private bool HealthyCall() =>
        _voice is { InCall: true, State: VoiceState.Connected } && VoiceFresh(time.GetUtcNow());

    private bool VoiceLostNow() => _voice is not null && IsLost(_voice) && VoiceFresh(time.GetUtcNow());

    private bool VoiceFresh(DateTimeOffset now) => now - _voiceAt < options.VoiceReportMaxAge;

    private static bool IsLost(VoiceReportArgs v) =>
        v.InCall && v.State is VoiceState.Connecting or VoiceState.Disconnected or VoiceState.NoRoute;
}
