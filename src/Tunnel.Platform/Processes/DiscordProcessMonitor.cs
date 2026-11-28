using System.Management;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tunnel.Contracts;
using Tunnel.Core.Abstractions;
using Tunnel.Platform.Zapret;

namespace Tunnel.Platform.Processes;

/// <summary>
/// Counts Discord processes in any session (spec 7.1): images named in <see cref="TunnelConstants.DiscordImageNames"/> whose path
/// is under a registered Discord root, or has the standard install shape <c>…\&lt;Discord|DiscordPTB|DiscordCanary&gt;\app-*\&lt;image&gt;</c>
/// (a Windows user with Discord but no Tunnel install still gets bypass). A process whose image path cannot be read is not
/// counted. Polls every second; with <c>useWmi</c> also re-counts at once on WMI process start/stop traces (needs admin; a WMI
/// failure is logged and polling goes on). <see cref="CountChanged"/> fires only on a change, on a pool thread, in the order the counts were taken.
/// </summary>
public sealed class DiscordProcessMonitor(IProcessQuery procs, Func<IReadOnlyList<string>> discordRoots, TimeProvider time, bool useWmi,
    ILogger<DiscordProcessMonitor>? log = null) : IDiscordProcessMonitor, IDisposable
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly ILogger log = (ILogger?)log ?? NullLogger.Instance;
    private readonly Lock gate = new();
    private readonly Lock countGate = new();
    private ITimer? timer;
    private readonly List<ManagementEventWatcher> watchers = [];
    private int count;
    private bool disposed;

    public int Count { get { lock (countGate) return count; } }

    public event Action<int>? CountChanged;

    /// <summary>True when the WMI subscriptions are active.</summary>
    public bool WmiActive { get { lock (gate) return watchers.Count > 0; } }

    public void Start()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (timer is not null)
                return;
            timer = time.CreateTimer(_ => Recount(), null, PollInterval, PollInterval);
        }
        Recount();
        if (useWmi)
            StartWmi();
    }

    public void Dispose()
    {
        ManagementEventWatcher[] ws;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            timer?.Dispose();
            ws = [.. watchers];
            watchers.Clear();
        }
        foreach (var w in ws)
        {
            try
            {
                w.Stop();
            }
            catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                // already stopped
            }
            w.Dispose();
        }
    }

    /// <summary>True when <paramref name="image"/> is a Discord image under one of <paramref name="roots"/> or in the standard install shape.</summary>
    public static bool IsDiscordImage(string? image, IReadOnlyList<string> roots)
    {
        if (string.IsNullOrEmpty(image))
            return false;
        var name = Path.GetFileName(image);
        if (!TunnelConstants.DiscordImageNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            return false;

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            var prefix = root.TrimEnd('\\', '/') + @"\";
            if (prefix.Length > 3 && image.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // ...\<Discord|DiscordPTB|DiscordCanary>\app-<anything>\<image>
        var appDir = Path.GetDirectoryName(image);
        if (appDir is null || !Path.GetFileName(appDir).StartsWith("app-", StringComparison.OrdinalIgnoreCase))
            return false;
        var variantDir = Path.GetDirectoryName(appDir);
        return variantDir is not null
            && TunnelConstants.DiscordFolderNames.Contains(Path.GetFileName(variantDir), StringComparer.OrdinalIgnoreCase);
    }

    private void Recount()
    {
        lock (countGate)
        {
            int now;
            lock (gate)
            {
                if (disposed)
                    return;
            }
            try
            {
                IReadOnlyList<string> roots;
                try
                {
                    roots = discordRoots() ?? [];
                }
                catch (Exception e)
                {
                    log.LogDebug(e, "Reading Discord roots failed");
                    roots = [];
                }
                now = 0;
                foreach (var name in TunnelConstants.DiscordImageNames)
                    now += procs.ByName(name).Count(p => IsDiscordImage(p.ImagePath, roots));
            }
            catch (Exception e)
            {
                log.LogDebug(e, "Discord process count failed");
                return;
            }
            var changed = now != count;
            count = now;
            // Raised inside the lock: the poll timer and the WMI events recount on different threads, and a later count must
            // never be delivered before an earlier one (the listener would keep "Discord runs" after the last exit, or the
            // reverse, until the next change). Handlers must only queue the value.
            if (changed)
                CountChanged?.Invoke(now);
        }
    }

    private void StartWmi()
    {
        var names = string.Join(" OR ", TunnelConstants.DiscordImageNames.Select(n => $"ProcessName='{n}'"));
        foreach (var cls in new[] { "Win32_ProcessStartTrace", "Win32_ProcessStopTrace" })
        {
            ManagementEventWatcher? w = null;
            try
            {
                w = new ManagementEventWatcher(new WqlEventQuery($"SELECT ProcessName FROM {cls} WHERE {names}"));
                w.EventArrived += (_, _) => Task.Run(Recount);
                w.Start();
                lock (gate)
                {
                    if (disposed)
                    {
                        w.Stop();
                        w.Dispose();
                        return;
                    }
                    watchers.Add(w);
                }
            }
            catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                w?.Dispose();
                log.LogWarning(e, "WMI subscription to {Class} failed; polling continues", cls);
            }
        }
    }
}
