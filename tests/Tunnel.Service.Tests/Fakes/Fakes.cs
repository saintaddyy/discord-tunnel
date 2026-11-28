using System.Collections.Concurrent;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Probing;
using Tunnel.Core.Updates;
using Tunnel.Core.Zapret;
using Tunnel.Platform.Services;

namespace Tunnel.Service.Tests.Fakes;

/// <summary>Records "start &lt;id&gt;" / "stop"; the strategy id is <c>launch.Arguments[0]</c>. Results scripted per id.</summary>
public sealed class FakeRunner : IWinwsRunner
{
    private readonly Lock gate = new();
    private readonly List<string> log = [];

    public ConcurrentDictionary<string, StartFailure> Script { get; } = new();

    public string? Running { get; private set; }

    public bool IsRunning => Running is not null;

    public event Action<int>? Exited;

    public IReadOnlyList<string> Log { get { lock (gate) return [.. log]; } }

    public int Starts => Log.Count(l => l.StartsWith("start ", StringComparison.Ordinal));

    public int StartsOf(string id) => Log.Count(l => l == "start " + id);

    /// <summary>When set, every start waits here first (a slow start that holds the controller's loop).</summary>
    public TaskCompletionSource? StartGate { get; set; }

    public async Task<WinwsStartResult> StartAsync(WinwsLaunch launch, CancellationToken ct)
    {
        var id = launch.Arguments[0];
        lock (gate)
            log.Add("start " + id);
        if (StartGate is { } wait)
            await wait.Task.ConfigureAwait(false);
        var failure = Script.GetValueOrDefault(id, StartFailure.None);
        if (failure != StartFailure.None)
        {
            Running = null;
            return new WinwsStartResult(false, failure, failure.ToString());
        }
        Running = id;
        return new WinwsStartResult(true, StartFailure.None, null);
    }

    public Task StopAsync()
    {
        lock (gate)
            log.Add("stop");
        Running = null;
        return Task.CompletedTask;
    }

    public void Crash(int code = 1)
    {
        Running = null;
        Exited?.Invoke(code);
    }
}

/// <summary>Strategies "s1".."sN" (+ unsupported "bad"); throws like the real catalog when the folder is gone.</summary>
public sealed class FakeCatalog(params string[] ids) : IStrategyCatalog
{
    public Dictionary<string, string[]> PerVersion { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<StrategyInfo> Load(string versionDir, HostlistOptions options)
    {
        if (!Directory.Exists(versionDir))
            throw new DirectoryNotFoundException(versionDir);
        var list = PerVersion.TryGetValue(Path.GetFileName(versionDir), out var v) ? v : ids;
        return
        [
            .. list.Select(id => new StrategyInfo(id, id + ".bat", true, null,
                new WinwsLaunch(Path.Combine(versionDir, "bin", "winws.exe"), [id], Path.Combine(versionDir, "bin")))),
            new StrategyInfo("bad", "bad.bat", false, "unknown variable", null),
        ];
    }
}

/// <summary>Answers checks from the strategy that runs now (<see cref="FakeRunner.Running"/>, null = no winws).</summary>
public sealed class Network(FakeRunner runner)
{
    /// <summary>(running strategy, target id) → ok. Default: control always, Discord only with a strategy from <see cref="Working"/>.</summary>
    public Func<string?, string, bool> Ok { get; set; } = null!;

    public HashSet<string> Working { get; } = [];

    public bool Internet { get; set; } = true;

    public string? Running => runner.Running;

    public bool Check(string targetId)
    {
        if (Ok is { } f)
            return f(runner.Running, targetId);
        if (!Internet)
            return false;
        if (targetId.StartsWith("control", StringComparison.Ordinal))
            return true;
        return runner.Running is { } r && Working.Contains(r);
    }

    public IReadOnlyList<CheckResult> Run(IReadOnlyList<string> ids) =>
        [.. ids.Select(id => Check(id) ? new CheckResult(id, true, 100, 70000, null) : new CheckResult(id, false, null, 0, "timeout"))];
}

public sealed class FakeServiceChecker(Network net) : IProbeChecker
{
    public int Calls;

    public string ClientKind => "service";

    public Task<IReadOnlyList<CheckResult>> RunAsync(IReadOnlyList<string> targetIds, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        return Task.FromResult(net.Run(targetIds));
    }
}

/// <summary>The mod side of probe requests: answers through <see cref="Reply"/> (set to <c>controller.OnProbeResult</c>).</summary>
public sealed class FakeMod(Network net)
{
    public ConcurrentQueue<(ProbeRequestDto Dto, string ConnectionId)> Requests { get; } = new();

    public Action<ProbeResultArgs>? Reply { get; set; }

    public bool Silent { get; set; }

    public Task SendAsync(ProbeRequestDto dto, string connectionId)
    {
        Requests.Enqueue((dto, connectionId));
        if (!Silent)
            Reply?.Invoke(new ProbeResultArgs(dto.ProbeId, net.Run(dto.TargetIds)));
        return Task.CompletedTask;
    }

    public int StrategyChecks => Requests.Count(r => !r.Dto.ReuseSession);
}

public sealed class FakeScanner : IConflictScanner
{
    public List<ConflictInfo> Current { get; } = [];

    public List<string> Stopped { get; } = [];

    public int Scans;

    public IReadOnlyList<ConflictInfo> Scan()
    {
        Interlocked.Increment(ref Scans);
        lock (Current)
            return [.. Current];
    }

    public Task<bool> StopAsync(string conflictId)
    {
        lock (Current)
        {
            Stopped.Add(conflictId);
            return Task.FromResult(Current.RemoveAll(c => c.Id == conflictId) > 0);
        }
    }
}

public sealed class FakeServices : IServiceControl
{
    public Dictionary<string, SvcStatus> Status { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Stops { get; } = [];

    public ServiceStatusInfo? Query(string name) =>
        Status.TryGetValue(name, out var s) ? new ServiceStatusInfo(name, s, "demand") : null;

    public void Stop(string name, TimeSpan timeout)
    {
        Stops.Add(name);
        Status[name] = SvcStatus.Stopped;
    }

    public void SetStartTypeManual(string name) { }

    public void Start(string name, TimeSpan timeout) => throw new InvalidOperationException("never start in tests");
}

public sealed class FakeTcp : ITcpTimestamps
{
    public TcpTimestampsMode? Value { get; set; } = TcpTimestampsMode.Allowed;

    public List<TcpTimestampsMode> Sets { get; } = [];

    public bool Throw { get; set; }

    public TcpTimestampsMode? Get() => Value;

    public int SetCalls;

    public void Set(TcpTimestampsMode mode)
    {
        Interlocked.Increment(ref SetCalls);
        if (Throw)
            throw new InvalidOperationException("netsh failed");
        Sets.Add(mode);
        Value = mode;
    }
}

public sealed class FakeMonitor : IDiscordProcessMonitor
{
    public int Count { get; private set; }

    public event Action<int>? CountChanged;

    public void Set(int n)
    {
        if (n == Count)
            return;
        Count = n;
        CountChanged?.Invoke(n);
    }
}

public sealed class FakeDns : IDnsCheck
{
    public Task<IReadOnlyList<System.Net.IPAddress>> ResolveAsync(string host, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<System.Net.IPAddress>>([System.Net.IPAddress.Parse("162.159.135.232")]);
}

public sealed class FakeUpdater(string root) : IUpdater
{
    public bool Configured { get; set; } = true;

    public CheckOutcome Outcome { get; set; } = new(UpdateState.Idle, null);

    public int Checks;

    public List<string> Installs { get; } = [];

    public UpdateState InstallResult { get; set; } = UpdateState.Idle;

    /// <summary>When set, a check or an install never answers by itself (a connection frozen in the middle of a body): it ends
    /// only when its token is cancelled.</summary>
    public bool Stall { get; set; }

    public async Task<CheckOutcome> CheckAsync(TunnelConfig cfg, TunnelState st, CancellationToken ct)
    {
        Interlocked.Increment(ref Checks);
        if (Stall)
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        return Outcome;
    }

    /// <summary>When set, the install waits here after "downloaded" (lets a test look at the Installing state).</summary>
    public TaskCompletionSource? UnpackGate { get; set; }

    public async Task<(UpdateState State, string? InstalledVersion)> InstallAsync(ReleaseInfo release, CancellationToken ct, string? activeVersion,
        Action? onDownloaded = null)
    {
        lock (Installs)
            Installs.Add(release.Version);
        if (Stall)
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        if (InstallResult != UpdateState.Idle)
            return (InstallResult, null);
        onDownloaded?.Invoke();
        if (UnpackGate is { } gate)
            await gate.Task.ConfigureAwait(false);
        TestRoot.CreateVersion(root, release.Version);
        return (UpdateState.Idle, release.Version);
    }

    public List<(string Active, string? Previous)> Prunes { get; } = [];

    public void PruneVersions(string active, string? previous) => Prunes.Add((active, previous));
}

public static class TestRoot
{
    public static void CreateVersion(string root, string version)
    {
        var dir = Path.Combine(root, "zapret", version);
        Directory.CreateDirectory(Path.Combine(dir, "bin"));
        Directory.CreateDirectory(Path.Combine(dir, "lists"));
        File.WriteAllText(Path.Combine(dir, "lists", "list-general.txt"), "discord.com\ncloudflare-ech.com\n");
    }
}
