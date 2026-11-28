using System.Runtime.InteropServices;
using System.Text;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Diagnostics;
using Tunnel.Core.Injection;
using Tunnel.Core.Probing;
using Tunnel.Platform.Services;

namespace Tunnel.Service.Adapters;

/// <summary>
/// Live facts for the diagnostics zip (spec 7.1). Quick and local only (no network except the bounded DNS lookup); never throws.
/// Discord installs are read while impersonating each registered user (spec 7.2); paths are not written, only variants, versions
/// and patch states.
/// </summary>
public sealed class DiagnosticsSource(
    Func<IReadOnlyList<string>> winwsOutput,
    IConflictScanner conflicts,
    IDnsCheck dns,
    IServiceControl services,
    IUserContext users,
    Func<TunnelConfig> config,
    TimeProvider time,
    DateTimeOffset serviceStart) : IDiagnosticsSource
{
    public string WinwsOutput() => Guard(() =>
    {
        var lines = winwsOutput();
        return lines.Count == 0 ? "(no output)" : string.Join(Environment.NewLine, lines);
    });

    public string ConflictScan() => Guard(() =>
    {
        var found = conflicts.Scan();
        return found.Count == 0 ? "none" : string.Join(Environment.NewLine, found.Select(c => $"{c.Kind} {c.Name} ({c.Id})"));
    });

    public async Task<string> DnsCheckAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        foreach (var host in Prober.DnsHosts)
        {
            try
            {
                var addrs = await dns.ResolveAsync(host, ct).ConfigureAwait(false);
                sb.Append(host).Append(": ").Append(addrs.Count == 0 ? "(no answer)" : string.Join(", ", addrs))
                  .Append(DnsSanity.LooksPoisoned(addrs) ? " [poisoned]" : "").AppendLine();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                sb.Append(host).Append(": error: ").Append(e.GetType().Name).AppendLine();
            }
        }
        return sb.ToString();
    }

    public string WinDivertState() => Guard(() =>
        services.Query(TunnelConstants.WinDivertServiceName) is { } s ? $"{s.Status}, start {s.StartType}" : "not installed");

    public string DiscordInstalls() => Guard(() =>
    {
        var sb = new StringBuilder();
        var cfg = config();
        if (cfg.Users.Count == 0)
            return "no registered users";
        for (var i = 0; i < cfg.Users.Count; i++)
        {
            var u = cfg.Users[i];
            if (u is null)
                continue;
            sb.Append("user ").Append(i + 1).Append(" (registered: ").Append(string.Join(", ", u.Variants)).Append(')').AppendLine();
            try
            {
                sb.Append(users.RunAs(u.Sid, () => Describe(u.LocalAppData)));
            }
            catch (UserNotLoggedOnException)
            {
                sb.AppendLine("  not logged on");
            }
            catch (Exception e)
            {
                sb.Append("  error: ").Append(e.GetType().Name).AppendLine();
            }
        }
        return sb.ToString();
    });

    public string SystemInfo() => Guard(() =>
    {
        var cfg = config();
        var now = time.GetUtcNow();
        return string.Join(Environment.NewLine,
            $"windows: {RuntimeInformation.OSDescription} ({Environment.OSVersion.Version})",
            $"arch: {RuntimeInformation.OSArchitecture}",
            $"tunnel: {typeof(DiagnosticsSource).Assembly.GetName().Version?.ToString(3)}",
            $"runtime: {RuntimeInformation.FrameworkDescription}",
            $"zapret active: {cfg.ActiveVersion ?? "-"}, previous: {cfg.PreviousVersion ?? "-"}",
            $"service uptime: {now - serviceStart:d\\.hh\\:mm\\:ss}",
            $"utc now: {now:O}");
    });

    /// <summary>Per variant: latest app version, patch state of each core-module index.js, Vencord.</summary>
    internal static string Describe(string localAppData)
    {
        var sb = new StringBuilder();
        var installs = DiscordLocator.Find(localAppData);
        if (installs.Count == 0)
            sb.AppendLine("  no Discord found");
        var loader = TunnelPaths.User.LoaderPath(localAppData);
        foreach (var install in installs)
        {
            sb.Append("  ").Append(install.Variant).Append(" app-").Append(install.LatestAppVersion ?? "?");
            if (install.VencordDetected)
                sb.Append(" [vencord]");
            sb.AppendLine();
            foreach (var file in install.IndexFiles)
            {
                string state;
                try
                {
                    state = IndexJsPatcher.Classify(File.ReadAllBytes(file), loader).ToString();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    state = "unreadable";
                }
                var core = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file)));
                var app = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(file)))));
                sb.Append("    ").Append(app).Append('/').Append(core).Append(": ").Append(state).AppendLine();
            }
        }
        return sb.ToString();
    }

    private static string Guard(Func<string> part)
    {
        try
        {
            return part();
        }
        catch (Exception e)
        {
            return $"error: {e.GetType().Name}";
        }
    }
}
