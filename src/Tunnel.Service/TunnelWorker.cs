using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;
using Tunnel.Core.Diagnostics;
using Tunnel.Core.Injection;
using Tunnel.Core.Probing;
using Tunnel.Core.Storage;
using Tunnel.Core.Strategies;
using Tunnel.Core.Updates;
using Tunnel.Platform.Injection;
using Tunnel.Platform.Pipes;
using Tunnel.Platform.Processes;
using Tunnel.Platform.Security;
using Tunnel.Platform.Services;
using Tunnel.Platform.Signing;
using Tunnel.Platform.Users;
using Tunnel.Platform.Zapret;
using Tunnel.Service.Adapters;

namespace Tunnel.Service;

/// <summary>
/// Builds the real collaborators from <see cref="TunnelPaths.Default"/> and runs controller + control pipe (spec 7.1, 7.2).
/// Order: code-location check, ACL warning, controller start (kills leftover winws first), Discord monitor, pipe. A taken pipe
/// name or a service exe outside the locked bin folder stops the host with exit code 1.
/// </summary>
public sealed class TunnelWorker(ILoggerFactory loggers, IHostApplicationLifetime lifetime) : BackgroundService
{
    /// <summary>The two small JSON requests of the updater (GitHub API, approved list); the zip body is not bounded by it.</summary>
    public static readonly TimeSpan UpdaterHttpTimeout = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var log = loggers.CreateLogger<TunnelWorker>();
        var paths = TunnelPaths.Default;

        if (WindowsServiceHelpers.IsWindowsService() && !SameDirectory(AppContext.BaseDirectory, paths.BinDir))
        {
            // Spec 7.2: the SYSTEM service runs only from the admin-only folder.
            log.LogCritical("TunnelService runs from {Dir}, not from {BinDir}; refusing to start", AppContext.BaseDirectory, paths.BinDir);
            Fail();
            return;
        }
        if (!FolderAcl.IsLocked(paths.Root))
            log.LogWarning("{Root} is not locked down (owner or ACL); run Repair in Tunnel", paths.Root);

        var time = TimeProvider.System;
        var serviceStart = time.GetUtcNow();
        TunnelController? controller = null;
        ControlPipeServer? server = null;
        TunnelConfig Cfg() => controller?.Config ?? TunnelConfig.Default;

        var probing = new ProbingOptions();
        var procs = new ProcessQuery();
        var services = new ServiceControl();
        var scanner = new ConflictScanner(services, procs, paths.ZapretDir);
        var catalog = new StrategyCatalog();
        var users = new UserContext();
        using var runner = new WinwsRunner(loggers.CreateLogger<WinwsRunner>());
        using var monitor = new DiscordProcessMonitor(procs, () => AllDiscordRoots(Cfg()), time, useWmi: true,
            loggers.CreateLogger<DiscordProcessMonitor>());
        using var watchdog = new InjectionWatchdog(users, () => Cfg().Users.Where(u => u is not null).ToList(),
            loggers.CreateLogger<InjectionWatchdog>());
        using var http = new HttpClient { Timeout = UpdaterHttpTimeout };
        var updater = new UpdateManagerUpdater(new UpdateManager(http, paths, catalog, new AuthenticodeVerifier(),
            dir =>
            {
                UserLists.Ensure(dir);
                HostlistGenerator.Write(dir, new(Cfg().IncludeCloudflareEch));
            },
            loggers.CreateLogger<UpdateManager>(), UpdateSource.Configured));
        if (!updater.Configured)
            log.LogInformation("zapret updates are not configured in this build (no approved-versions address): no update requests are made");

        var deps = new ControllerDeps(time, paths,
            new JsonFileStore<TunnelConfig>(paths.ConfigFile, TunnelConfig.Default),
            new JsonFileStore<TunnelState>(paths.StateFile, TunnelState.Default),
            catalog, runner, scanner, services, new TcpTimestamps(), monitor, new SystemDnsCheck(),
            new ServiceProbeChecker(ProbeTargets.All, probing.CheckTimeout), updater,
            KillLeftovers: () =>
            {
                var killed = LeftoverKiller.KillUnder(paths.ZapretDir);
                if (killed > 0)
                    log.LogWarning("Killed {Count} leftover winws process(es)", killed);
            },
            StartWatchdog: watchdog.Start,
            WatchdogCheckAll: watchdog.CheckAll,
            SendToMod: (dto, connectionId) => server?.SendAsync(connectionId, Events.ProbeRequest, dto) ?? Task.CompletedTask,
            Log: loggers.CreateLogger<TunnelController>())
        {
            Probing = probing,
        };

        controller = new TunnelController(deps);
        try
        {
            var diag = new DiagnosticsBuilder(paths,
                new DiagnosticsSource(() => runner.RecentOutput, scanner, new SystemDnsCheck(), services, users, Cfg, time, serviceStart), time);
            var handler = new CommandHandler(controller, diag);
            server = new ControlPipeServer(TunnelConstants.PipeName,
                () => PipeAcl.Create(UserSids(Cfg().Users, log)),
                new ClientAuthorizer(() => RegisteredDiscordRoots(Cfg()), paths.AppExe),
                handler, new RestartRateLimiter(time), loggers.CreateLogger<ControlPipeServer>());
            WireStatus(controller, server, log);

            await controller.StartAsync(stoppingToken);
            monitor.Start();
            try
            {
                await server.StartAsync(stoppingToken);
            }
            catch (PipeNameTakenException e)
            {
                log.LogCritical(e, "The control pipe name is taken by another process; stopping");
                Fail();
                return;
            }

            log.LogInformation("TunnelService {Version} running", deps.ServiceVersion);
            try
            {
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException)
            {
            }
        }
        finally
        {
            if (server is not null)
                await server.DisposeAsync();
            await controller.DisposeAsync();
            log.LogInformation("TunnelService stopped");
        }
    }

    /// <summary>Status changes go to every client, fire and forget: a slow client must never hold the actor loop.</summary>
    public static void WireStatus(TunnelController controller, ControlPipeServer server, ILogger log) =>
        controller.StatusChanged += dto =>
        {
            try
            {
                _ = server.BroadcastAsync(Events.Status, dto).ContinueWith(
                    t => log.LogDebug(t.Exception, "Status broadcast failed"), TaskContinuationOptions.OnlyOnFaulted);
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Status broadcast failed");
            }
        };

    /// <summary>SIDs of the registered users; an entry whose SID does not parse is skipped (a throwing ACL factory would fail the pipe).</summary>
    public static IReadOnlyList<SecurityIdentifier> UserSids(IEnumerable<UserRegistration?> users, ILogger log)
    {
        var result = new List<SecurityIdentifier>();
        foreach (var u in users)
        {
            if (u is null)
                continue;
            try
            {
                result.Add(new SecurityIdentifier(u.Sid));
            }
            catch (Exception e) when (e is ArgumentException or NullReferenceException)
            {
                log.LogWarning("Skipping a registered user with an invalid SID");
            }
        }
        return result;
    }

    /// <summary>Roots of the variants each user registered (the pipe's Discord client check).</summary>
    public static IReadOnlyList<string> RegisteredDiscordRoots(TunnelConfig cfg) =>
        [.. cfg.Users.Where(u => u is not null && !string.IsNullOrEmpty(u.LocalAppData))
            .SelectMany(u => u.Variants.Distinct().Select(v => DiscordLocator.Root(u.LocalAppData, v)))];

    /// <summary>All three variant roots of every registered user (process monitor: any Discord of theirs counts).</summary>
    public static IReadOnlyList<string> AllDiscordRoots(TunnelConfig cfg) =>
        [.. cfg.Users.Where(u => u is not null && !string.IsNullOrEmpty(u.LocalAppData))
            .SelectMany(u => Enum.GetValues<DiscordVariant>().Select(v => DiscordLocator.Root(u.LocalAppData, v)))];

    private static bool SameDirectory(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private void Fail()
    {
        Environment.ExitCode = 1;
        lifetime.StopApplication();
    }
}
