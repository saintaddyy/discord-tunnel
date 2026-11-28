using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Control;
using Tunnel.Core.Failover;
using Tunnel.Core.Lifecycle;
using Tunnel.Core.Probing;
using Tunnel.Core.Strategies;
using Tunnel.Core.Updates;
using Tunnel.Core.Zapret;
using Tunnel.Platform.Zapret;

namespace Tunnel.Service;

/// <summary>
/// The service's brain (spec 7.1). Every state change runs on one actor loop (<see cref="Channel{T}"/> of work items read by a
/// single task): commands, timers, Discord process counts, runner exits, voice reports and the ends of background work are
/// posted to it, and nothing else mutates state. Long work (probes, health checks, update check/install, the injection
/// watchdog) runs as background tasks that post their result back, so a command never waits behind a probe. While a probe
/// runs, only the prober touches the runner.
/// </summary>
public sealed class TunnelController : IAsyncDisposable
{
    public static readonly IReadOnlyList<string> HealthTargets = ["api", "control-ya", "control-gstatic"];
    public static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CrashWindow = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan BaselineRetryInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan ScanMaxAge = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan StatusDebounce = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    /// <summary>hello / getStatus wait this long for the actor loop, then answer with the last published status.</summary>
    public static readonly TimeSpan StatusWait = TimeSpan.FromSeconds(3);

    /// <summary>While a conflict blocks a wanted start, the scan is repeated this often (the other program may be closed by hand).</summary>
    public static readonly TimeSpan ConflictRescanInterval = TimeSpan.FromSeconds(10);

    /// <summary>After netsh failed to enable TCP timestamps it is not tried again for this long (each try can block the loop for 10 s).</summary>
    public static readonly TimeSpan TcpRetryInterval = TimeSpan.FromMinutes(10);

    /// <summary>checkUpdate answers within this even when GitHub is slow (clients give up after 30 s); the result follows as a status event.</summary>
    public static readonly TimeSpan CheckUpdateWait = TimeSpan.FromSeconds(25);

    /// <summary>
    /// Upper bounds for one update check and one update install. HttpClient's own timeout ends at the response headers, so a
    /// connection that freezes in the middle of a body (throttled networks do that) would otherwise keep "a check is running" /
    /// "an update is running" set until the service restarts: no later check, and every probe and install refused as busy.
    /// </summary>
    public static readonly TimeSpan UpdateCheckLimit = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan UpdateInstallLimit = TimeSpan.FromMinutes(10);

    private enum ProbePurpose { Auto, Manual, UpdateVerify, BaselineRetry, RollbackCheck }

    private readonly ControllerDeps d;
    private readonly ILogger log;
    private readonly Channel<Func<Task>> queue = Channel.CreateUnbounded<Func<Task>>();   // one reader (LoopAsync); not SingleReader so Reader.Count works
    private readonly CancellationTokenSource cts = new();
    private readonly List<Task> background = [];
    private readonly BypassLifecycle lifecycle;
    private readonly FailoverController failover;
    private readonly CallTracker calls;
    private readonly Prober prober;
    private readonly ModProbeChecker modProbe;
    private readonly ModProbeChecker modHealth;
    private readonly List<string> modConnections = [];
    private volatile string? modTarget;

    private Task? loop;
    private bool started;
    private int disposed;

    // ---- actor state (touched only on the loop) ----
    private TunnelConfig cfg = TunnelConfig.Default;
    private TunnelState st = TunnelState.Default;
    private IReadOnlyList<StrategyInfo> catalog = [];
    private IReadOnlyList<ConflictInfo> conflicts = [];
    private DateTimeOffset lastScan = DateTimeOffset.MinValue;
    private DateTimeOffset tcpRetryAt = DateTimeOffset.MinValue;
    private string? running;
    private bool probing;
    private ProbePurpose purpose;
    private ProbeProgress? progress;
    private bool filesMissing;
    private bool noWorking;
    private bool winwsExited;
    private StatusReason? probeAbort;
    private bool sessionProbeDone;
    private bool recheckRunning;
    private bool healthRunning;
    private Task? watchdogTask;
    private DateTimeOffset? firstExitAt;
    private int lastCount;
    private ITimer? restartTimer, baselineTimer, healthTimer, tickTimer, updateTimer, debounceTimer;
    private UpdateInfo update = new(UpdateState.Idle, null);
    private ReleaseInfo? release;
    private bool updateBusy;
    private bool pendingAutoInstall;
    private bool pendingUpdateProbe;

    /// <summary>A winws start was attempted (bypass, probe, rollback check) since the last WinDivert cleanup: the driver may be
    /// loaded even though nothing counts as running (failed start, failed probe).</summary>
    private bool driverMayBeLoaded;
    private Task? checkTask;
    private ProbeReport? preUpdateProbe;
    private string? preUpdateWorking;
    private DateTimeOffset serviceStart;
    private string statusJson = "";
    private volatile StatusDto status;

    public TunnelController(ControllerDeps deps)
    {
        d = deps;
        log = deps.Log;
        lifecycle = new BypassLifecycle(d.Time, d.Lifecycle, autoOn: true);
        failover = new FailoverController(d.Time, d.Failover);
        calls = new CallTracker(d.Time, d.Probing.CallReportMaxAge);
        prober = new Prober(d.Runner, d.Dns, d.Time, d.Probing);
        modProbe = new ModProbeChecker(dto => SendToModAsync(dto), d.Time, d.Probing.CheckTimeout, d.Probing.ModReplyTimeout, reuseSession: false);
        modHealth = new ModProbeChecker(dto => SendToModAsync(dto), d.Time, d.Probing.CheckTimeout, d.Probing.ModReplyTimeout, reuseSession: true);
        status = StatusBuilder.Build(Snapshot());
    }

    /// <summary>Latest status (rebuilt after every actor step).</summary>
    public StatusDto Status => status;

    /// <summary>Debounced (100 ms) status changes; raised on the actor loop. Handlers must not block.</summary>
    public event Action<StatusDto>? StatusChanged;

    /// <summary>A copy of the config the controller works with (pipe ACL, authorizer roots).</summary>
    public TunnelConfig Config => Volatile.Read(ref cfgSnapshot);

    private TunnelConfig cfgSnapshot = TunnelConfig.Default;

    // =====================================================================================================================
    // Start / stop
    // =====================================================================================================================

    public async Task StartAsync(CancellationToken ct)
    {
        if (started)
            throw new InvalidOperationException("Already started");
        started = true;

        // Process hygiene first (spec 7.1): winws of a crashed service may have escaped its job in the few ms before it joined it.
        try
        {
            d.KillLeftovers();
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Killing leftover winws failed");
        }

        serviceStart = d.Time.GetUtcNow();
        cfg = LoadOr(d.ConfigStore.Load, TunnelConfig.Default, "config");
        st = LoadOr(d.StateStore.Load, TunnelState.Default, "state");
        Volatile.Write(ref cfgSnapshot, cfg);
        lifecycle.OnAutoOnChanged(cfg.AutoOn);
        failover.Enabled = cfg.Failover;
        catalog = TryLoadCatalog(cfg.ActiveVersion) ?? [];
        ResetFailover(cfg.SelectedStrategy, st.LastWorkingStrategy);
        Scan();
        if (!d.Updater.Configured)
            update = new UpdateInfo(UpdateState.NotConfigured, null);

        lifecycle.ShouldRunChanged += OnShouldRunChanged;
        d.Runner.Exited += OnRunnerExited;
        d.Monitor.CountChanged += OnCountChanged;

        loop = Task.Run(LoopAsync, CancellationToken.None);

        healthTimer = d.Time.CreateTimer(_ => Post(HealthTickAsync), null, d.Probing.HealthCheckInterval, d.Probing.HealthCheckInterval);
        tickTimer = d.Time.CreateTimer(_ => Post(TickAsync), null, TickInterval, TickInterval);

        try
        {
            d.StartWatchdog();
        }
        catch (Exception e)
        {
            log.LogError(e, "Injection watchdog did not start");
        }

        await PostAsync(async () =>
        {
            ArmUpdateTimer();
            await OnCountAsync(d.Monitor.Count);
        }).ConfigureAwait(false);
        log.LogInformation("Controller started: zapret {Version}, strategy {Strategy}", cfg.ActiveVersion ?? "-", cfg.SelectedStrategy ?? "-");
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        lifecycle.ShouldRunChanged -= OnShouldRunChanged;
        d.Runner.Exited -= OnRunnerExited;
        d.Monitor.CountChanged -= OnCountChanged;
        cts.Cancel();
        foreach (var t in new[] { restartTimer, baselineTimer, healthTimer, tickTimer, updateTimer, debounceTimer })
            t?.Dispose();
        queue.Writer.TryComplete();
        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (Exception e)
            {
                log.LogDebug(e, "Actor loop ended with an error");
            }
        }
        Task[] bg;
        lock (background)
            bg = [.. background];
        try
        {
            await Task.WhenAll(bg).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.LogDebug(e, "Background work ended with an error during shutdown");
        }
        try
        {
            await d.Runner.StopAsync().ConfigureAwait(false);
            WinDivertCleanup.StopIfIdle(d.Services, d.Conflicts);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Stopping winws at shutdown failed");
        }
        cts.Dispose();
    }

    // =====================================================================================================================
    // Commands (called by the command handler; each runs on the actor loop and returns the status after it)
    // =====================================================================================================================

    /// <summary>
    /// The status after a fresh conflict scan. When the loop is busy for longer than <see cref="StatusWait"/> (a WinDivert driver
    /// stop can take 15 s, netsh 10 s) the last published status is returned instead: hello / getStatus always answer quickly.
    /// </summary>
    public async Task<StatusDto> GetStatusAsync()
    {
        var fresh = PostAsync(() =>
        {
            if (d.Time.GetUtcNow() - lastScan > ScanMaxAge)
                Scan();
            return Task.FromResult(Publish());
        });
        try
        {
            return await fresh.WaitAsync(StatusWait, d.Time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return status;
        }
    }

    public Task<StatusDto> SetEnabledAsync(bool enabled) => PostAsync(async () =>
    {
        if (!lifecycle.OnManual(enabled))
            throw new CommandException(ErrorCodes.DiscordNotRunning, "Discord is not running");
        if (enabled)
            ClearFailureFlags();
        await ApplyShouldRunAsync();
        if (enabled && conflicts.Count > 0)
        {
            Publish();
            throw new CommandException(ErrorCodes.Conflict, "Another DPI bypass program is running");
        }
        return Publish();
    });

    public Task<StatusDto> SelectStrategyAsync(string id) => PostAsync(async () =>
    {
        if (probing)
            throw new CommandException(ErrorCodes.Busy, "A probe is running");
        if (!IsSupported(id))
            throw new CommandException(ErrorCodes.UnknownStrategy, "Unknown or unsupported strategy");
        cfg = cfg with { SelectedStrategy = id };
        SaveConfig();
        ClearFailureFlags();
        noWorking = false;
        ResetFailover(id, st.LastWorkingStrategy);
        if (lifecycle.ShouldRun && Prepare())
            await StartStrategyAsync(id);
        return Publish();
    });

    public Task<StatusDto> StartProbeAsync(bool confirmDuringCall) => PostAsync(() =>
    {
        if (ProbePolicy.ManualProbeError(calls.CallActive, confirmDuringCall) is { } code)
            throw new CommandException(code, "A call is active");
        if (probing || updateBusy)
            throw new CommandException(ErrorCodes.Busy, "A probe or an update is running");
        ClearFailureFlags();
        if (!Prepare())
        {
            if (conflicts.Count > 0)
            {
                Publish();
                throw new CommandException(ErrorCodes.Conflict, "Another DPI bypass program is running");
            }
            return Task.FromResult(Publish());
        }
        sessionProbeDone = true;
        StartProbe(ProbePurpose.Manual, catalog);
        return Task.FromResult(Publish());
    });

    public Task<StatusDto> SetSettingAsync(string key, JsonElement value) => PostAsync(() =>
    {
        switch (key)
        {
            case "autoOn" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                cfg = cfg with { AutoOn = value.GetBoolean() };
                lifecycle.OnAutoOnChanged(cfg.AutoOn);
                break;
            case "failover" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                cfg = cfg with { Failover = value.GetBoolean() };
                failover.Enabled = cfg.Failover;
                break;
            case "updateMode" when value.ValueKind == JsonValueKind.String && value.GetString() is "offer" or "auto":
                cfg = cfg with { UpdateMode = value.GetString() == "auto" ? UpdateMode.Auto : UpdateMode.Offer };
                break;
            default:
                throw new CommandException(ErrorCodes.BadRequest, "Unknown setting or bad value");
        }
        SaveConfig();
        return Task.FromResult(Publish());
    });

    /// <summary>"Stop it" for an id of the latest scan. The stop itself (up to 20 s) runs off the actor loop.</summary>
    public async Task<StatusDto> StopConflictAsync(string id)
    {
        var known = await PostAsync(() => Task.FromResult(conflicts.Any(c => c.Id == id))).ConfigureAwait(false);
        if (!known)
            throw new CommandException(ErrorCodes.BadRequest, "Unknown conflict id");
        bool ok;
        try
        {
            ok = await d.Conflicts.StopAsync(id).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Stopping conflict {Id} failed", id);
            ok = false;
        }
        log.LogInformation("Stop conflict {Id}: {Result}", id, ok ? "stopped" : "failed");
        return await PostAsync(async () =>
        {
            Scan();
            if (conflicts.Count == 0)
                await ApplyShouldRunAsync();
            return Publish();
        }).ConfigureAwait(false);
    }

    public async Task<StatusDto> CheckUpdateAsync()
    {
        var task = await PostAsync(() => Task.FromResult(StartUpdateCheck())).ConfigureAwait(false);
        try
        {
            await task.WaitAsync(CheckUpdateWait, d.Time, cts.Token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // the result arrives as a status event
        }
        return await GetStatusAsync().ConfigureAwait(false);
    }

    public Task<StatusDto> InstallUpdateAsync() => PostAsync(() =>
    {
        if (update.State != UpdateState.Available || release is null)
            throw new CommandException(ErrorCodes.NotAvailable, "No update available");
        if (calls.CallActive)
            throw new CommandException(ErrorCodes.CallActive, "Finish the call first");
        if (probing || updateBusy)
            throw new CommandException(ErrorCodes.Busy, "A probe or an update is running");
        StartInstall();
        return Task.FromResult(Publish());
    });

    // =====================================================================================================================
    // Inputs from the pipe (fire and forget)
    // =====================================================================================================================

    /// <summary>A Discord client connected (before its hello). The most recently connected one receives probe requests.</summary>
    public void OnModClientConnected(string connectionId) => Post(() =>
    {
        RegisterMod(connectionId);
        return Task.CompletedTask;
    });

    /// <summary>The mod's hello: registers the connection and re-checks a service-side pick through the mod once.</summary>
    public void OnModConnected(string connectionId, HelloArgs hello) => Post(() =>
    {
        RegisterMod(connectionId);
        log.LogInformation("Mod hello on {Id}: {Variant} {Version}, mod {Mod}", connectionId, hello.Variant, hello.DiscordVersion, hello.ModVersion);
        MaybeRecheckViaMod();
        return Task.CompletedTask;
    });

    public void OnModDisconnected(string connectionId) => Post(() =>
    {
        var wasTarget = modTarget == connectionId;
        modConnections.Remove(connectionId);
        modTarget = modConnections.Count > 0 ? modConnections[^1] : null;
        if (wasTarget)
        {
            modProbe.Disconnected();
            modHealth.Disconnected();
        }
        return Task.CompletedTask;
    });

    public void OnVoice(VoiceReportArgs v) => Post(async () =>
    {
        calls.Report(v);
        if (running is not null && !probing)
            await ActAsync(failover.OnVoice(v));
        await RunDeferredAsync();
    });

    /// <summary>A reportProbeResult: completes the matching pending probe request (unknown ids are ignored).</summary>
    public void OnProbeResult(ProbeResultArgs r)
    {
        modProbe.Complete(r);
        modHealth.Complete(r);
    }

    /// <summary>Test hook: returns once the loop is idle and no background work is pending.</summary>
    /// <remarks>
    /// The check runs as a loop item. Taken off the loop (after the item's task completed) it raced the loop: a background task
    /// could post its end and complete right after the item ran, the loop then took that post (queue empty again) and the check
    /// saw "nothing pending, queue empty" while that step was still half done (config saved, status not yet published, the next
    /// background task not yet tracked). On the loop nothing else runs, every earlier step has finished and published, every
    /// background task started so far is in <see cref="background"/>, and a finished one has already posted its end.
    /// </remarks>
    internal async Task SettleAsync()
    {
        for (var i = 0; i < 1000; i++)
        {
            var (pending, queued) = await PostAsync(() =>
            {
                Task[] open;
                lock (background)
                    open = [.. background.Where(t => !t.IsCompleted)];
                return Task.FromResult((open, queue.Reader.Count));
            }).ConfigureAwait(false);
            if (pending.Length == 0 && queued == 0)
                return;
            if (pending.Length > 0)
                await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        throw new TimeoutException("Controller did not settle");
    }

    // =====================================================================================================================
    // Actor plumbing
    // =====================================================================================================================

    private async Task LoopAsync()
    {
        await foreach (var work in queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            await work().ConfigureAwait(false);
            try
            {
                Publish();
            }
            catch (Exception e)
            {
                log.LogError(e, "Building the status failed");
            }
        }
    }

    private Task<T> PostAsync<T>(Func<Task<T>> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.Writer.TryWrite(async () =>
            {
                try
                {
                    tcs.TrySetResult(await work().ConfigureAwait(false));
                }
                catch (Exception e)
                {
                    tcs.TrySetException(e);
                }
            }))
            tcs.TrySetException(new ObjectDisposedException(nameof(TunnelController)));
        return tcs.Task;
    }

    private Task PostAsync(Func<Task> work) => PostAsync(async () =>
    {
        await work().ConfigureAwait(false);
        return true;
    });

    private void Post(Func<Task> work) => queue.Writer.TryWrite(async () =>
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.LogError(e, "Controller step failed");
        }
    });

    private void Track(Func<Task> work)
    {
        var t = Task.Run(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
            catch (Exception e)
            {
                log.LogError(e, "Background work failed");
            }
        });
        lock (background)
        {
            background.RemoveAll(b => b.IsCompleted);
            background.Add(t);
        }
    }

    private StatusDto Publish()
    {
        var dto = StatusBuilder.Build(Snapshot());
        status = dto;
        var json = JsonSerializer.Serialize(dto, TunnelJson.Options);
        if (json != statusJson)
        {
            statusJson = json;
            if (Volatile.Read(ref disposed) == 0)
                debounceTimer ??= d.Time.CreateTimer(_ => Post(RaiseStatus), null, StatusDebounce, Timeout.InfiniteTimeSpan);
        }
        return dto;
    }

    private Task RaiseStatus()
    {
        debounceTimer?.Dispose();
        debounceTimer = null;
        try
        {
            StatusChanged?.Invoke(status);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "A status listener failed");
        }
        return Task.CompletedTask;
    }

    private ControllerSnapshot Snapshot()
    {
        var visibleProbe = probing && purpose != ProbePurpose.BaselineRetry;
        return new ControllerSnapshot(
            Probing: visibleProbe,
            Probe: visibleProbe ? progress : null,
            Conflicts: conflicts,
            Wanted: lifecycle.ShouldRun,
            ManualOverride: lifecycle.ManualOverride,
            DiscordRunning: lastCount > 0,
            AutoOn: cfg.AutoOn,
            Running: running is not null && !probing,
            FilesMissing: filesMissing,
            ProbeAbort: probeAbort,
            NoWorkingStrategy: noWorking,
            WinwsExited: winwsExited,
            Strategy: running ?? (IsSupported(cfg.SelectedStrategy) ? cfg.SelectedStrategy : null),
            Catalog: catalog,
            LastProbe: st.LastProbe,
            ActiveVersion: cfg.ActiveVersion,
            PingMs: calls.CallActive ? calls.PingMs : null,
            Voice: calls.Last?.State ?? VoiceState.Unknown,
            Update: update,
            Settings: new SettingsDto(cfg.AutoOn, cfg.Failover, cfg.UpdateMode),
            ServiceVersion: d.ServiceVersion);
    }

    // =====================================================================================================================
    // Event sources → loop
    // =====================================================================================================================

    private void OnShouldRunChanged(bool _) => Post(ApplyShouldRunAsync);

    private void OnRunnerExited(int code) => Post(() => OnRunnerExitedAsync(code));

    private void OnCountChanged(int n) => Post(() => OnCountAsync(n));

    private async Task OnCountAsync(int n)
    {
        var previous = lastCount;
        lastCount = n;
        if (previous == 0 && n > 0 && !lifecycle.DiscordPresent)
        {
            // A new Discord session (not a restart inside the exit grace): failures wait for this, auto probe may run again.
            ClearFailureFlags();
            sessionProbeDone = false;
            noWorking = false;
        }
        lifecycle.OnDiscordCount(n);
        if (n > previous)
            StartWatchdogCheck();
        await ApplyShouldRunAsync();
    }

    private void StartWatchdogCheck()
    {
        if (watchdogTask is { IsCompleted: false })
            return;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watchdogTask = tcs.Task;
        // CheckAll is synchronous and impersonates: never on the actor loop.
        Track(() =>
        {
            try
            {
                d.WatchdogCheckAll();
            }
            catch (Exception e)
            {
                log.LogError(e, "Injection check failed");
            }
            finally
            {
                tcs.TrySetResult();
            }
            return Task.CompletedTask;
        });
    }

    private async Task OnRunnerExitedAsync(int code)
    {
        if (probing || running is null)
            return;
        var id = running;
        running = null;
        var now = d.Time.GetUtcNow();
        log.LogWarning("winws ({Strategy}) exited unexpectedly with code {Code}", id, code);
        if (firstExitAt is { } first && now - first < CrashWindow)
        {
            winwsExited = true;
            firstExitAt = null;
            await StopBypassAsync(cleanup: true);
            return;
        }
        firstExitAt = now;
        restartTimer?.Dispose();
        restartTimer = d.Time.CreateTimer(_ => Post(async () =>
        {
            restartTimer?.Dispose();
            restartTimer = null;
            if (!lifecycle.ShouldRun || probing || running is not null)
                return;
            if (Prepare())
            {
                await StartStrategyAsync(id);
                if (running is null && !filesMissing && conflicts.Count == 0)
                    winwsExited = true;
            }
        }), null, RestartDelay, Timeout.InfiniteTimeSpan);
    }

    // =====================================================================================================================
    // Bypass on / off
    // =====================================================================================================================

    private async Task ApplyShouldRunAsync()
    {
        if (!lifecycle.DiscordPresent)
            sessionProbeDone = false;
        if (probing)
            return;   // the probe's end applies ShouldRun
        if (lifecycle.ShouldRun)
            await EnsureRunningAsync();
        else
            await StopBypassAsync(cleanup: false);
    }

    private async Task EnsureRunningAsync()
    {
        if (probing || (running is not null && d.Runner.IsRunning))
            return;
        if (filesMissing || winwsExited || restartTimer is not null || baselineTimer is not null)
            return;   // waits for a command, the next Discord session, the pending restart or the baseline retry
        if (!Prepare())
            return;
        var selected = IsSupported(cfg.SelectedStrategy) ? cfg.SelectedStrategy : null;
        if (!sessionProbeDone && ProbePolicy.ShouldAutoProbe(cfg with { SelectedStrategy = selected }, st, calls.CallActive))
        {
            sessionProbeDone = true;
            StartProbe(ProbePurpose.Auto, catalog);
            return;
        }
        if (selected is not null)
            await StartStrategyAsync(selected);
    }

    private async Task StopBypassAsync(bool cleanup)
    {
        restartTimer?.Dispose();
        restartTimer = null;
        baselineTimer?.Dispose();
        baselineTimer = null;
        var wasRunning = running is not null || d.Runner.IsRunning;
        if (wasRunning)
        {
            await d.Runner.StopAsync();
            running = null;
            log.LogInformation("Bypass stopped");
        }
        if (wasRunning || cleanup || driverMayBeLoaded)
        {
            driverMayBeLoaded = false;
            try
            {
                if (WinDivertCleanup.StopIfIdle(d.Services, d.Conflicts))
                    log.LogInformation("WinDivert driver stopped");
            }
            catch (Exception e)
            {
                log.LogWarning(e, "WinDivert cleanup failed");
            }
        }
    }

    private async Task StartStrategyAsync(string id)
    {
        var s = catalog.FirstOrDefault(x => x.Id == id && x.Supported && x.Launch is not null);
        if (s is null)
            return;
        WinwsStartResult r;
        driverMayBeLoaded = true;
        try
        {
            r = await d.Runner.StartAsync(s.Launch!, cts.Token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Starting winws for {Strategy} failed", id);
            r = new WinwsStartResult(false, StartFailure.LaunchError, e.Message);
        }
        if (r.Ok)
        {
            running = id;
            probeAbort = null;
            log.LogInformation("Bypass on with {Strategy}", id);
            return;
        }
        running = null;
        log.LogWarning("winws start for {Strategy} failed: {Failure} {Detail}", id, r.Failure, r.Detail);
        switch (r.Failure)
        {
            case StartFailure.FilesMissing:
                filesMissing = true;
                break;
            case StartFailure.Conflict:
                Scan();
                break;
            default:
                winwsExited = true;
                break;
        }
    }

    /// <summary>
    /// Runs before every winws start, for bypass or probe: conflict scan, catalog of the active version, user lists, Discord
    /// hostlist, TCP timestamps. False = do not start (conflict or missing files; the status says which).
    /// </summary>
    private bool Prepare()
    {
        Scan();
        if (conflicts.Count > 0)
            return false;
        if (cfg.ActiveVersion is not { } version || !TunnelPaths.IsSafeVersion(version))
        {
            filesMissing = true;
            return false;
        }
        var dir = d.Paths.VersionDir(version);
        var options = new HostlistOptions(cfg.IncludeCloudflareEch);
        try
        {
            catalog = d.Catalog.Load(dir, options);
            HostlistGenerator.Write(dir, options);
            UserLists.Ensure(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "zapret {Version} files are missing or unreadable", version);
            filesMissing = true;
            return false;
        }
        if (d.Time.GetUtcNow() >= tcpRetryAt)
        {
            try
            {
                // Saved from inside, before the setting is touched: if netsh then times out after it has applied the change,
                // or the service dies, uninstall still knows the value to put back.
                TcpTimestampsGuard.EnsureEnabled(d.Tcp, st, recorded =>
                {
                    st = recorded;
                    SaveState();
                });
            }
            catch (InvalidOperationException e)
            {
                // A broken or hanging netsh must not hold every later start (failover switch, restart) for its whole timeout.
                tcpRetryAt = d.Time.GetUtcNow() + TcpRetryInterval;
                log.LogWarning(e, "Could not enable TCP timestamps; starting winws anyway");
            }
        }
        return true;
    }

    private void Scan()
    {
        try
        {
            conflicts = d.Conflicts.Scan();
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Conflict scan failed");
        }
        lastScan = d.Time.GetUtcNow();
    }

    private void ClearFailureFlags()
    {
        filesMissing = false;
        winwsExited = false;
        firstExitAt = null;
        probeAbort = null;
    }

    // =====================================================================================================================
    // Probing
    // =====================================================================================================================

    private IProbeChecker ProbeChecker => modTarget is not null ? modProbe : d.ServiceChecker;

    private void StartProbe(ProbePurpose why, IReadOnlyList<StrategyInfo> strategies)
    {
        restartTimer?.Dispose();
        restartTimer = null;
        baselineTimer?.Dispose();
        baselineTimer = null;
        probing = true;
        driverMayBeLoaded = true;
        purpose = why;
        running = null;
        probeAbort = null;
        progress = new ProbeProgress(true, 0, strategies.Count, null);
        var version = cfg.ActiveVersion!;
        var primary = ProbeChecker;
        var report = new PostingProgress(p => Post(() =>
        {
            if (probing && p.Running)
                progress = p;
            return Task.CompletedTask;
        }));
        log.LogInformation("Probe ({Purpose}) of {Count} strategies with the {Client} checker", why, strategies.Count, primary.ClientKind);
        Track(async () =>
        {
            ProbeRun? run = null;
            try
            {
                run = await prober.RunAsync(strategies, version, primary, d.ServiceChecker, report, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                log.LogError(e, "Probe failed");
            }
            Post(() => run is null ? OnProbeFailedAsync() : OnProbeFinishedAsync(why, run));
        });
    }

    private async Task OnProbeFailedAsync()
    {
        probing = false;
        progress = null;
        await ApplyShouldRunAsync();
    }

    private async Task OnProbeFinishedAsync(ProbePurpose why, ProbeRun run)
    {
        probing = false;
        progress = null;

        if (why == ProbePurpose.BaselineRetry)
        {
            if (run.Abort is StatusReason.NoInternet or StatusReason.DnsProblem)
            {
                probeAbort = run.Abort;
                if (lifecycle.ShouldRun)
                    ScheduleBaselineRetry();
            }
            else if (lifecycle.ShouldRun && Prepare())
            {
                probeAbort = null;
                StartProbe(ProbePurpose.Auto, catalog);
            }
            return;
        }

        // An aborted run (no internet, DNS, missing files, conflict) scored nothing. Keep the last complete report: failover
        // ranks by it, the panel shows it, and its client tells whether the mod still has to re-check a service-side pick.
        if (run.Abort is null)
            st = st with { LastProbe = run.Report };
        switch (run.Abort)
        {
            case StatusReason.FilesMissing:
                filesMissing = true;
                break;
            case StatusReason.Conflict:
                Scan();
                break;
            case StatusReason.NoInternet or StatusReason.DnsProblem:
                probeAbort = run.Abort;
                break;
        }
        if (run.Best is { } best)
        {
            cfg = cfg with { SelectedStrategy = best };
            st = st with { LastWorkingStrategy = best };
            ResetFailover(best, best);
            noWorking = false;
            SaveConfig();
        }
        else if (run.Abort is null)
        {
            noWorking = true;
        }
        SaveState();
        log.LogInformation("Probe ({Purpose}) ended: best {Best}, abort {Abort}", why, run.Best ?? "-", run.Abort?.ToString() ?? "-");

        if (why == ProbePurpose.UpdateVerify && run.Best is null && cfg.PreviousVersion is not null)
        {
            StartRollbackCheck();
            return;
        }

        if (run.Abort is StatusReason.NoInternet or StatusReason.DnsProblem && lifecycle.ShouldRun)
        {
            // Discord at boot often beats the network: run the known strategy anyway so it is up for Discord's retry.
            var selected = IsSupported(cfg.SelectedStrategy) ? cfg.SelectedStrategy : null;
            if (selected is not null)
            {
                if (Prepare())
                    await StartStrategyAsync(selected);
            }
            else
            {
                ScheduleBaselineRetry();
            }
            return;
        }

        if (lifecycle.ShouldRun)
            await EnsureRunningAsync();
        else
            await StopBypassAsync(cleanup: true);   // the probe loaded WinDivert; nothing keeps running after the installer's probe
    }

    private void ScheduleBaselineRetry()
    {
        baselineTimer?.Dispose();
        baselineTimer = d.Time.CreateTimer(_ => Post(() =>
        {
            baselineTimer?.Dispose();
            baselineTimer = null;
            if (lifecycle.ShouldRun && !probing && running is null && Prepare())
                StartProbe(ProbePurpose.BaselineRetry, []);
            return Task.CompletedTask;
        }), null, BaselineRetryInterval, Timeout.InfiniteTimeSpan);
    }

    private void MaybeRecheckViaMod()
    {
        if (recheckRunning || probing || running is not { } selected || !ProbePolicy.NeedsModRecheck(st, modTarget is not null, calls.CallActive))
            return;
        recheckRunning = true;
        log.LogInformation("Re-checking {Strategy} through the mod", selected);
        Track(async () =>
        {
            StrategyProbeResult? result = null;
            try
            {
                result = await prober.CheckRunningAsync(selected, modProbe, cts.Token).ConfigureAwait(false);
            }
            catch (ProbeCheckerUnavailableException e)
            {
                log.LogInformation("Mod re-check not possible: {Reason}", e.Message);
            }
            Post(() =>
            {
                recheckRunning = false;
                if (result is null || probing || st.LastProbe is null)
                    return Task.CompletedTask;
                if (result.Outcome == ProbeOutcome.Ok)
                {
                    st = st with { LastProbe = st.LastProbe with { Client = "mod" } };
                    SaveState();
                }
                else if (lifecycle.ShouldRun && !calls.CallActive && Prepare())
                {
                    sessionProbeDone = true;
                    StartProbe(ProbePurpose.Auto, catalog);
                }
                return Task.CompletedTask;
            });
        });
    }

    // =====================================================================================================================
    // Failover and health checks
    // =====================================================================================================================

    private Task TickAsync() => TickCoreAsync();

    private async Task TickCoreAsync()
    {
        if (running is not null && !probing)
            await ActAsync(failover.Tick());
        // A conflict that went away without "Stop it" (the user closed the other program by hand): start without waiting for a
        // command. EnsureRunning scans again; while the conflict stays, nothing else happens.
        if (lifecycle.ShouldRun && running is null && !probing && conflicts.Count > 0
            && d.Time.GetUtcNow() - lastScan >= ConflictRescanInterval)
            await ApplyShouldRunAsync();
        await RunDeferredAsync();
    }

    private Task HealthTickAsync()
    {
        if (running is null || probing || healthRunning)
            return Task.CompletedTask;
        healthRunning = true;
        var checker = modTarget is not null ? modHealth : d.ServiceChecker;
        Track(async () =>
        {
            IReadOnlyList<CheckResult>? results = null;
            try
            {
                results = await HealthCheckAsync(checker).ConfigureAwait(false);
            }
            catch (ProbeCheckerUnavailableException)
            {
                results = await HealthCheckAsync(d.ServiceChecker).ConfigureAwait(false);
            }
            Post(async () =>
            {
                healthRunning = false;
                if (results is null || running is null || probing)
                    return;
                var apiOk = results.Any(c => c is { TargetId: "api", Ok: true });
                var controlOk = results.Any(c => c is { Ok: true } && c.TargetId.StartsWith("control", StringComparison.Ordinal));
                await ActAsync(failover.OnHealthCheck(apiOk, controlOk));
                var voiceLost = calls.CallActive && calls.Last is { State: VoiceState.Connecting or VoiceState.Disconnected or VoiceState.NoRoute };
                if (apiOk && !voiceLost)
                    PromoteIfWorking();   // HTTPS passing says nothing about a lost call
            });
        });
        return Task.CompletedTask;
    }

    private async Task<IReadOnlyList<CheckResult>?> HealthCheckAsync(IProbeChecker checker)
    {
        using var bound = new CancellationTokenSource(d.Probing.PerStrategyTimeout, d.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, bound.Token);
        try
        {
            return await checker.RunAsync(HealthTargets, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cts.IsCancellationRequested)
        {
            return null;   // timed out: no verdict
        }
    }

    /// <summary>A failover pick becomes the user's selection once a health check or a connected call proved it.</summary>
    private void PromoteIfWorking()
    {
        if (running is null || failover.LastWorking != running)
            return;
        noWorking = false;
        if (cfg.SelectedStrategy != running || st.LastWorkingStrategy != running)
        {
            cfg = cfg with { SelectedStrategy = running };
            st = st with { LastWorkingStrategy = running };
            SaveConfig();
            SaveState();
        }
    }

    private async Task ActAsync(FailoverDecision decision)
    {
        switch (decision)
        {
            case FailoverDecision.SwitchTo s:
                log.LogWarning("Failover: switching to {Strategy}", s.StrategyId);
                if (Prepare())
                    await StartStrategyAsync(s.StrategyId);
                break;
            case FailoverDecision.GiveUp g:
                log.LogWarning("Failover gave up; returning to {Strategy}", g.ReturnTo ?? running ?? "-");
                noWorking = true;
                if (g.ReturnTo is { } back && back != running && Prepare())
                    await StartStrategyAsync(back);
                break;
            default:
                if (decision is FailoverDecision.None && calls.Last is { InCall: true, State: VoiceState.Connected })
                    PromoteIfWorking();
                break;
        }
    }

    private void ResetFailover(string? current, string? lastWorking)
    {
        var results = st.LastProbe is { } p && p.Version == cfg.ActiveVersion ? p.Results.Where(r => r is not null).ToList() : [];
        failover.Reset(ProbeScorer.Rank(results), current ?? "", lastWorking);
    }

    // =====================================================================================================================
    // Updates
    // =====================================================================================================================

    private void ArmUpdateTimer()
    {
        updateTimer?.Dispose();
        updateTimer = null;
        if (!d.Updater.Configured)
            return;   // no approved-versions address in this build: never check
        var now = d.Time.GetUtcNow();
        var due = UpdateSchedule.NextCheck(st.LastUpdateCheck, now, serviceStart) - now;
        if (due < TimeSpan.Zero)
            due = TimeSpan.Zero;
        updateTimer = d.Time.CreateTimer(_ => Post(() =>
        {
            StartUpdateCheck();
            return Task.CompletedTask;
        }), null, due, Timeout.InfiniteTimeSpan);
    }

    private Task StartUpdateCheck()
    {
        if (!d.Updater.Configured)
            return Task.CompletedTask;   // the status already says NotConfigured; nothing is fetched
        if (checkTask is { IsCompleted: false })
            return checkTask;
        var c = cfg;
        var s = st;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        checkTask = tcs.Task;
        Track(async () =>
        {
            CheckOutcome? outcome = null;
            try
            {
                using var limit = new CancellationTokenSource(UpdateCheckLimit, d.Time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, limit.Token);
                outcome = await d.Updater.CheckAsync(c, s, linked.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cts.IsCancellationRequested)
            {
                log.LogDebug(e, "Update check failed");   // silent (spec 7.1)
            }
            try
            {
                await PostAsync(() => OnCheckedAsync(outcome)).ConfigureAwait(false);
            }
            finally
            {
                tcs.TrySetResult();
            }
        });
        return checkTask;
    }

    private Task OnCheckedAsync(CheckOutcome? outcome)
    {
        st = st with { LastUpdateCheck = d.Time.GetUtcNow() };
        SaveState();
        ArmUpdateTimer();
        if (outcome is null || updateBusy)
            return Task.CompletedTask;
        var version = outcome.Release?.Version;
        if (update.State == UpdateState.NeedsNewerTunnel && version == update.AvailableVersion)
            return Task.CompletedTask;   // already known to need a newer Tunnel
        release = outcome.State == UpdateState.Available ? outcome.Release : null;
        update = outcome.State == UpdateState.Idle ? new UpdateInfo(UpdateState.Idle, null) : new UpdateInfo(outcome.State, version);
        pendingAutoInstall = outcome.State == UpdateState.Available && cfg.UpdateMode == UpdateMode.Auto;
        if (outcome.State == UpdateState.Available)
            log.LogInformation("zapret update {Version} available (mode {Mode})", version, cfg.UpdateMode);
        return RunDeferredAsync();
    }

    private void StartInstall()
    {
        var r = release!;
        var active = cfg.ActiveVersion;
        updateBusy = true;
        pendingAutoInstall = false;
        update = new UpdateInfo(UpdateState.Downloading, r.Version);
        log.LogInformation("Installing zapret {Version}", r.Version);
        Track(async () =>
        {
            (UpdateState State, string? InstalledVersion) result;
            try
            {
                using var limit = new CancellationTokenSource(UpdateInstallLimit, d.Time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, limit.Token);
                result = await d.Updater.InstallAsync(r, linked.Token, active, () => Post(() =>
                {
                    if (updateBusy && update is { State: UpdateState.Downloading } u && u.AvailableVersion == r.Version)
                        update = new UpdateInfo(UpdateState.Installing, r.Version);
                    return Task.CompletedTask;
                })).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cts.IsCancellationRequested)
            {
                log.LogWarning(e, "zapret {Version} install failed", r.Version);
                result = (UpdateState.Failed, null);
            }
            Post(() => OnInstalledAsync(r, result.State, result.InstalledVersion));
        });
    }

    private async Task OnInstalledAsync(ReleaseInfo r, UpdateState state, string? installed)
    {
        updateBusy = false;
        if (installed is null)
        {
            // A failed download stays offered (the panel may retry); NotApproved / NeedsNewerTunnel are final for this release.
            var retry = state is UpdateState.Failed or UpdateState.Idle;
            update = new UpdateInfo(retry ? UpdateState.Available : state, r.Version);
            release = retry ? r : null;
            log.LogWarning("zapret {Version} not installed: {State}", r.Version, state);
            return;
        }

        preUpdateProbe = st.LastProbe;
        preUpdateWorking = st.LastWorkingStrategy;
        var previous = cfg.ActiveVersion;
        cfg = cfg with { PreviousVersion = previous, ActiveVersion = installed };
        SaveConfig();
        try
        {
            d.Updater.PruneVersions(installed, previous);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Pruning old zapret versions failed");
        }
        update = new UpdateInfo(UpdateState.Idle, null);
        release = null;
        catalog = TryLoadCatalog(installed) ?? [];
        log.LogInformation("zapret {Version} active (previous {Previous})", installed, previous ?? "-");
        pendingUpdateProbe = true;
        await RunDeferredAsync();
    }

    /// <summary>Work that waits for the end of a call: the auto-mode install and the probe of a freshly installed version.</summary>
    private async Task RunDeferredAsync()
    {
        if (calls.CallActive || probing || updateBusy)
            return;
        if (pendingAutoInstall && update.State == UpdateState.Available && release is not null)
        {
            StartInstall();
            return;
        }
        if (pendingUpdateProbe)
        {
            pendingUpdateProbe = false;
            ClearFailureFlags();
            noWorking = false;
            if (Prepare())
            {
                sessionProbeDone = true;
                StartProbe(ProbePurpose.UpdateVerify, catalog);
            }
            else
            {
                await ApplyShouldRunAsync();
            }
        }
    }

    /// <summary>The new version found nothing: check the previous version's best strategy once (spec 7.1 rollback rule).</summary>
    private void StartRollbackCheck()
    {
        var previousVersion = cfg.PreviousVersion!;
        var previousBest = preUpdateWorking ?? (preUpdateProbe is { } p ? ProbeScorer.Best(p.Results) : null);
        var previousCatalog = TryLoadCatalog(previousVersion);
        var strategy = previousCatalog?.FirstOrDefault(s => s.Id == previousBest && s.Supported);
        if (strategy is null)
        {
            log.LogWarning("No strategy of zapret {Version} to compare with; keeping the new version", previousVersion);
            Post(ApplyShouldRunAsync);
            return;
        }
        probing = true;
        driverMayBeLoaded = true;
        purpose = ProbePurpose.RollbackCheck;
        progress = new ProbeProgress(true, 0, 1, strategy.Id);
        var checker = ProbeChecker;
        Track(async () =>
        {
            var previousPasses = false;
            try
            {
                try
                {
                    var r = await prober.CheckOneAsync(strategy, checker, cts.Token).ConfigureAwait(false);
                    previousPasses = r.Outcome == ProbeOutcome.Ok;
                }
                catch (ProbeCheckerUnavailableException)
                {
                    var r = await prober.CheckOneAsync(strategy, d.ServiceChecker, cts.Token).ConfigureAwait(false);
                    previousPasses = r.Outcome == ProbeOutcome.Ok;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !cts.IsCancellationRequested)
            {
                // Like StartProbe: whatever goes wrong, the end is posted, or "probing" would stay set for good.
                log.LogError(e, "Checking the previous zapret version failed");
            }
            Post(() => OnRollbackCheckedAsync(previousPasses, strategy.Id));
        });
    }

    private async Task OnRollbackCheckedAsync(bool previousPasses, string previousBest)
    {
        probing = false;
        progress = null;
        if (RollbackPolicy.Decide(newPasses: false, previousPasses) == RollbackDecision.RollBack)
        {
            var bad = cfg.ActiveVersion;
            (cfg, st) = RollbackPolicy.Apply(cfg, st);
            cfg = cfg with { SelectedStrategy = previousBest };
            st = st with { LastProbe = preUpdateProbe, LastWorkingStrategy = previousBest };
            SaveConfig();
            SaveState();
            catalog = TryLoadCatalog(cfg.ActiveVersion) ?? [];
            ResetFailover(previousBest, previousBest);
            noWorking = false;
            log.LogWarning("zapret {Bad} found no working strategy while {Good} still works: rolled back", bad, cfg.ActiveVersion);
        }
        else
        {
            log.LogWarning("Neither the new nor the previous zapret version passes (network?); keeping {Version}", cfg.ActiveVersion);
        }
        if (lifecycle.ShouldRun)
            await EnsureRunningAsync();
        else
            await StopBypassAsync(cleanup: true);
    }

    // =====================================================================================================================
    // Helpers
    // =====================================================================================================================

    private void RegisterMod(string connectionId)
    {
        modConnections.Remove(connectionId);
        modConnections.Add(connectionId);
        modTarget = connectionId;
    }

    private Task SendToModAsync(ProbeRequestDto dto)
    {
        var target = modTarget ?? throw new ProbeCheckerUnavailableException("No mod is connected");
        return d.SendToMod(dto, target);
    }

    private bool IsSupported(string? id) =>
        id is not null && catalog.Any(s => s.Id == id && s.Supported && s.Launch is not null);

    private IReadOnlyList<StrategyInfo>? TryLoadCatalog(string? version)
    {
        if (version is null || !TunnelPaths.IsSafeVersion(version))
            return null;
        try
        {
            return d.Catalog.Load(d.Paths.VersionDir(version), new HostlistOptions(cfg.IncludeCloudflareEch));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "Cannot read the strategies of zapret {Version}", version);
            return null;
        }
    }

    private T LoadOr<T>(Func<T> load, T fallback, string what)
    {
        try
        {
            return load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogError(e, "Cannot read {What}; using defaults", what);
            return fallback;
        }
    }

    private void SaveConfig()
    {
        Volatile.Write(ref cfgSnapshot, cfg);
        try
        {
            d.ConfigStore.Save(cfg);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogError(e, "Saving config.json failed");
        }
    }

    private void SaveState()
    {
        try
        {
            d.StateStore.Save(st);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogError(e, "Saving state.json failed");
        }
    }

    private sealed class PostingProgress(Action<ProbeProgress> report) : IProgress<ProbeProgress>
    {
        public void Report(ProbeProgress value) => report(value);
    }
}
