using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Tunnel.Contracts;
using Tunnel.Core.Diagnostics;
using Tunnel.Core.Logging;

namespace Tunnel.Core.Tests.Diagnostics;

public sealed class DiagnosticsBuilderTests : IDisposable
{
    private static readonly string[] FixedEntries =
        ["config.json", "state.json", "winws-output.txt", "conflicts.txt", "dns.txt", "windivert.txt", "discord.txt", "system.txt"];

    private readonly string root = Directory.CreateTempSubdirectory("tunnel-diag-").FullName;
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 27, 12, 34, 56, TimeSpan.Zero));
    private readonly TunnelPaths paths;
    private readonly DiagnosticsBuilder builder;

    public DiagnosticsBuilderTests()
    {
        paths = new TunnelPaths(root);
        Directory.CreateDirectory(paths.LogsDir);
        File.WriteAllText(paths.ConfigFile, """{"enabled":true}""");
        File.WriteAllText(paths.StateFile, """{"probe":"ok"}""");
        WriteLog("service-20261127.log", "today line", time.GetUtcNow().AddHours(-1));
        builder = new DiagnosticsBuilder(paths, new FakeSource(), time);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    private void WriteLog(string name, string text, DateTimeOffset modified)
    {
        var p = Path.Combine(paths.LogsDir, name);
        File.WriteAllText(p, text);
        File.SetLastWriteTimeUtc(p, modified.UtcDateTime);
    }

    private static string Read(ZipArchive z, string entry)
    {
        var e = z.GetEntry(entry) ?? throw new Xunit.Sdk.XunitException($"missing entry {entry}");
        using var r = new StreamReader(e.Open());
        return r.ReadToEnd();
    }

    [Fact]
    public async Task Zip_HasAllEntries()
    {
        var zip = await builder.BuildAsync(default);

        Assert.Matches(@"\\Tunnel-diagnostics-\d{8}T\d{6}\.zip$", zip);
        Assert.Equal(Path.Combine(paths.DiagnosticsDir, "Tunnel-diagnostics-20261127T123456.zip"), zip);
        using var z = ZipFile.OpenRead(zip);
        foreach (var e in FixedEntries)
            Assert.NotNull(z.GetEntry(e));
        Assert.Contains(z.Entries, e => e.FullName.StartsWith("logs/"));

        Assert.Equal("""{"enabled":true}""", Read(z, "config.json"));
        Assert.Equal("""{"probe":"ok"}""", Read(z, "state.json"));
        Assert.Equal("today line", Read(z, "logs/service-20261127.log"));
        Assert.Equal("winws out", Read(z, "winws-output.txt"));
        Assert.Equal("none", Read(z, "conflicts.txt"));
        Assert.Equal("discord.com 1.2.3.4", Read(z, "dns.txt"));
        Assert.Equal("windivert stopped", Read(z, "windivert.txt"));
        Assert.Equal("stable 1.0.9", Read(z, "discord.txt"));
        Assert.Equal("Windows 11", Read(z, "system.txt"));
    }

    [Fact]
    public async Task ThrowingSource_StillProducesZip()
    {
        File.Delete(paths.ConfigFile);
        var b = new DiagnosticsBuilder(paths, new ThrowingSource(), time);

        var zip = await b.BuildAsync(default);

        using var z = ZipFile.OpenRead(zip);
        foreach (var e in new[] { "winws-output.txt", "conflicts.txt", "dns.txt", "windivert.txt", "discord.txt", "system.txt" })
            Assert.Equal("error: InvalidOperationException", Read(z, e));
        Assert.StartsWith("error: ", Read(z, "config.json"));
        Assert.Equal("""{"probe":"ok"}""", Read(z, "state.json"));
    }

    [Fact]
    public async Task MissingLogsDir_StillProducesZip()
    {
        Directory.Delete(paths.LogsDir, recursive: true);

        var zip = await builder.BuildAsync(default);

        using var z = ZipFile.OpenRead(zip);
        Assert.DoesNotContain(z.Entries, e => e.FullName.StartsWith("logs/"));
        Assert.NotNull(z.GetEntry("system.txt"));
    }

    [Fact]
    public async Task OldLogsExcluded()
    {
        WriteLog("service-20261119.log", "old", time.GetUtcNow().AddDays(-8));
        WriteLog("service-20261121.log", "six days", time.GetUtcNow().AddDays(-6));
        WriteLog("notes.txt", "not a log", time.GetUtcNow());

        var zip = await builder.BuildAsync(default);

        using var z = ZipFile.OpenRead(zip);
        var logs = z.Entries.Where(e => e.FullName.StartsWith("logs/")).Select(e => e.FullName).Order().ToArray();
        Assert.Equal(["logs/service-20261121.log", "logs/service-20261127.log"], logs);
    }

    [Fact]
    public async Task KeepsNewestFive()
    {
        Directory.CreateDirectory(paths.DiagnosticsDir);
        var unrelated = Path.Combine(paths.DiagnosticsDir, "readme.txt");
        File.WriteAllText(unrelated, "x");

        var built = new List<string>();
        for (var i = 0; i < 7; i++)
        {
            built.Add(await builder.BuildAsync(default));
            time.Advance(TimeSpan.FromSeconds(1));
        }

        var left = Directory.GetFiles(paths.DiagnosticsDir, "*.zip").Order().ToArray();
        Assert.Equal(built.Skip(2).Order().ToArray(), left);
        Assert.True(File.Exists(unrelated));
        Assert.Empty(Directory.GetFiles(paths.DiagnosticsDir, "*.tmp"));
    }

    [Fact]
    public async Task WritesNothingOutsideDiagnosticsDir()
    {
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(paths.DiagnosticsDir + Path.DirectorySeparatorChar)).Order().ToArray();

        await builder.BuildAsync(default);

        var after = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(paths.DiagnosticsDir + Path.DirectorySeparatorChar)).Order().ToArray();
        Assert.Equal(before, after);
        Assert.Single(Directory.GetFiles(paths.DiagnosticsDir));
    }

    [Fact]
    public async Task OpenLogFile_IsCopied()
    {
        var realTime = new FakeTimeProvider(time.GetUtcNow());
        using var provider = new RollingFileLoggerProvider(paths.LogsDir, realTime, prefix: "held");
        provider.CreateLogger("Cat").LogInformation("still open");

        var zip = await builder.BuildAsync(default);

        using var z = ZipFile.OpenRead(zip);
        Assert.Contains("INFO Cat: still open", Read(z, "logs/held-20261127.log"));
        provider.CreateLogger("Cat").LogInformation("after build");   // the builder did not break the writer
    }

    [Fact]
    public async Task StateFile_CanBeReplacedRightAfterBuild()
    {
        await builder.BuildAsync(default);

        var tmp = paths.StateFile + ".tmp";
        File.WriteAllText(tmp, "{}");
        File.Move(tmp, paths.StateFile, overwrite: true);   // no handle left open on state.json
        Assert.Equal("{}", File.ReadAllText(paths.StateFile));
    }

    [Fact]
    public async Task Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => builder.BuildAsync(cts.Token));
    }

    /// <summary>A resolver that never answers must not hang the Diagnostics button, whether or not it honours its token.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HangingDnsCheck_TimesOut_ZipStillProduced(bool honoursToken)
    {
        var b = new DiagnosticsBuilder(paths, new HangingDnsSource(honoursToken), time);

        var build = b.BuildAsync(default);
        var deadline = System.Diagnostics.Stopwatch.StartNew();   // real time, not a count of tries: a busy CI runner is slow
        while (!build.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            time.Advance(DiagnosticsBuilder.DnsTimeout);   // repeated: the timers may not exist yet at the first call
            await Task.Delay(10);
        }
        Assert.True(build.IsCompleted, "BuildAsync is still waiting for the DNS check");

        using var z = ZipFile.OpenRead(await build);
        Assert.Equal("error: timeout", Read(z, "dns.txt"));
        Assert.Equal("winws out", Read(z, "winws-output.txt"));
        Assert.Equal("Windows 11", Read(z, "system.txt"));
    }

    private sealed class HangingDnsSource(bool honoursToken) : IDiagnosticsSource
    {
        public string WinwsOutput() => "winws out";
        public string ConflictScan() => "none";
        public Task<string> DnsCheckAsync(CancellationToken ct) =>
            honoursToken ? Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => "never", ct, TaskContinuationOptions.None, TaskScheduler.Default)
                         : new TaskCompletionSource<string>().Task;
        public string WinDivertState() => "windivert stopped";
        public string DiscordInstalls() => "stable 1.0.9";
        public string SystemInfo() => "Windows 11";
    }

    private sealed class FakeSource : IDiagnosticsSource
    {
        public string WinwsOutput() => "winws out";
        public string ConflictScan() => "none";
        public Task<string> DnsCheckAsync(CancellationToken ct) => Task.FromResult("discord.com 1.2.3.4");
        public string WinDivertState() => "windivert stopped";
        public string DiscordInstalls() => "stable 1.0.9";
        public string SystemInfo() => "Windows 11";
    }

    private sealed class ThrowingSource : IDiagnosticsSource
    {
        public string WinwsOutput() => throw new InvalidOperationException("a");
        public string ConflictScan() => throw new InvalidOperationException("b");
        public Task<string> DnsCheckAsync(CancellationToken ct) => throw new InvalidOperationException("c");
        public string WinDivertState() => throw new InvalidOperationException("d");
        public string DiscordInstalls() => throw new InvalidOperationException("e");
        public string SystemInfo() => throw new InvalidOperationException("f");
    }
}
