namespace Tunnel.Core.Updates;

public static class UpdateSchedule
{
    public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>
    /// <c>max(serviceStart + 2 min, lastCheck + 24 h)</c>. A <paramref name="lastCheck"/> in the future (clock moved back) counts as
    /// <paramref name="now"/>, so a bogus timestamp cannot stop checks for years.
    /// </summary>
    public static DateTimeOffset NextCheck(DateTimeOffset? lastCheck, DateTimeOffset now, DateTimeOffset serviceStart)
    {
        var first = serviceStart + FirstCheckDelay;
        if (lastCheck is not { } last)
            return first;
        if (last > now)
            last = now;
        var next = last + Interval;
        return next > first ? next : first;
    }
}
