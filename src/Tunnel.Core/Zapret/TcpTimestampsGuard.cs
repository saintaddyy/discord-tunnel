using Tunnel.Contracts.Config;

namespace Tunnel.Core.Zapret;

/// <summary>
/// The global TCP timestamps setting (<c>netsh interface tcp set global timestamps=…</c>). Three states; <c>allowed</c>
/// is the Windows default. <see cref="Get"/> returns null when the value cannot be read.
/// </summary>
public interface ITcpTimestamps
{
    TcpTimestampsMode? Get();

    void Set(TcpTimestampsMode mode);
}

/// <summary>
/// Reproduces flowseal's <c>service.bat tcp_enable</c> side effect (spec 5): anything that is not <c>enabled</c> is switched
/// to <c>enabled</c>; the value found the first time is remembered in <see cref="TunnelState.TcpTimestampsPrevious"/> so
/// uninstall can put back exactly that value. <paramref name="record"/> is called with the state that remembers it
/// <b>before</b> the setting is changed: the host saves it there, so a <see cref="ITcpTimestamps.Set"/> that fails after it
/// took effect (netsh timeout) or a crash in between cannot lose the original value.
/// </summary>
public static class TcpTimestampsGuard
{
    public static TunnelState EnsureEnabled(ITcpTimestamps t, TunnelState s, Action<TunnelState>? record = null)
    {
        var current = t.Get();
        if (current is null) return s;
        if (s.TcpTimestampsPrevious is null)
        {
            s = s with { TcpTimestampsPrevious = current };
            record?.Invoke(s);
        }
        if (current != TcpTimestampsMode.Enabled) t.Set(TcpTimestampsMode.Enabled);
        return s;
    }

    public static void Restore(ITcpTimestamps t, TunnelState s)
    {
        if (s.TcpTimestampsPrevious is TcpTimestampsMode.Disabled or TcpTimestampsMode.Allowed)
            t.Set(s.TcpTimestampsPrevious.Value);
    }
}
