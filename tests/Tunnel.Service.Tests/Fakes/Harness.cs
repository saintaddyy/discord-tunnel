using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Core.Probing;
using Tunnel.Core.Storage;

namespace Tunnel.Service.Tests.Fakes;

/// <summary>A <see cref="TunnelController"/> over fakes in a temp root, with fake time.</summary>
public sealed class Harness : IAsyncDisposable
{
    public const string Version = "1.10.4";

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "tunnel-m10-" + Guid.NewGuid().ToString("N"));
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
    public FakeRunner Runner { get; } = new();
    public FakeScanner Scanner { get; } = new();
    public FakeServices Services { get; } = new();
    public FakeTcp Tcp { get; } = new();
    public FakeMonitor Monitor { get; } = new();
    public FakeCatalog Catalog { get; } = new("s1", "s2", "s3");
    public Network Net { get; }
    public FakeServiceChecker ServiceChecker { get; }
    public FakeMod Mod { get; }
    public FakeUpdater Updater { get; }
    public TunnelPaths Paths { get; }
    public JsonFileStore<TunnelConfig> ConfigStore { get; }
    public JsonFileStore<TunnelState> StateStore { get; }
    public int Kills;
    public int WatchdogStarts;
    public int WatchdogChecks;
    public readonly TaskCompletionSource WatchdogChecked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private TunnelController? controller;

    public Harness()
    {
        Net = new Network(Runner);
        ServiceChecker = new FakeServiceChecker(Net);
        Mod = new FakeMod(Net);
        Updater = new FakeUpdater(Root);
        Paths = new TunnelPaths(Root);
        ConfigStore = new JsonFileStore<TunnelConfig>(Paths.ConfigFile, TunnelConfig.Default);
        StateStore = new JsonFileStore<TunnelState>(Paths.StateFile, TunnelState.Default);
        TestRoot.CreateVersion(Root, Version);
        Config = TunnelConfig.Default with { ActiveVersion = Version };
    }

    /// <summary>Written before <see cref="StartAsync"/>.</summary>
    public TunnelConfig Config { get; set; }

    public TunnelState State { get; set; } = TunnelState.Default;

    public TunnelController C => controller ?? throw new InvalidOperationException("not started");

    public ProbingOptions Probing { get; set; } = new() { SettleAfterStart = TimeSpan.Zero };

    /// <summary>A finished probe of the active version that picked <paramref name="best"/> with the given client.</summary>
    public static ProbeReport Probe(string best, string client = "mod", string version = Version) =>
        new(DateTimeOffset.UnixEpoch, version, client, new BaselineResult(true, true, false),
            [new StrategyProbeResult(best, Contracts.Protocol.ProbeOutcome.Ok, 4, 4, 100)]);

    public async Task<TunnelController> StartAsync()
    {
        ConfigStore.Save(Config);
        StateStore.Save(State);
        var deps = new ControllerDeps(Time, Paths, ConfigStore, StateStore, Catalog, Runner, Scanner, Services, Tcp, Monitor,
            new FakeDns(), ServiceChecker, Updater,
            KillLeftovers: () => Interlocked.Increment(ref Kills),
            StartWatchdog: () => Interlocked.Increment(ref WatchdogStarts),
            WatchdogCheckAll: () =>
            {
                Interlocked.Increment(ref WatchdogChecks);
                WatchdogChecked.TrySetResult();
            },
            SendToMod: (dto, id) => Mod.SendAsync(dto, id),
            Log: NullLogger.Instance)
        {
            Probing = Probing,
        };
        controller = new TunnelController(deps);
        Mod.Reply = controller.OnProbeResult;
        await controller.StartAsync(CancellationToken.None);
        await controller.SettleAsync();
        return controller;
    }

    /// <summary>Advances fake time in 1 s steps, letting the actor loop settle after each.</summary>
    public async Task AdvanceAsync(TimeSpan by)
    {
        var step = TimeSpan.FromSeconds(1);
        for (var t = TimeSpan.Zero; t < by; t += step)
        {
            Time.Advance(by - t < step ? by - t : step);
            await C.SettleAsync();
        }
    }

    public async Task DiscordAsync(int count)
    {
        Monitor.Set(count);
        await C.SettleAsync();
    }

    public TunnelConfig SavedConfig => ConfigStore.Load();

    public TunnelState SavedState => StateStore.Load();

    public async ValueTask DisposeAsync()
    {
        if (controller is not null)
            await controller.DisposeAsync();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
