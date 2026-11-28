using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Tunnel.Core.Logging;

namespace Tunnel.Core.Tests.Logging;

public sealed class RollingFileLoggerTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("tunnel-logs-").FullName;
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 27, 10, 30, 0, TimeSpan.Zero));

    public RollingFileLoggerTests() => time.SetLocalTimeZone(TimeZoneInfo.Utc);

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private static string ReadShared(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    [Fact]
    public void WritesLineWithLevelAndCategory()
    {
        using (var provider = new RollingFileLoggerProvider(dir, time))
        {
            var log = provider.CreateLogger("Tunnel.Test");
            log.LogInformation("hello {Name}", "world");
            log.LogError(new InvalidOperationException("boom"), "failed");
        }

        var text = File.ReadAllText(Path.Combine(dir, "service-20261127.log"));
        var lines = text.Split(Environment.NewLine);
        Assert.Equal("2026-11-27T10:30:00.000+00:00 INFO Tunnel.Test: hello world", lines[0]);
        Assert.StartsWith("2026-11-27T10:30:00.000+00:00 ERROR Tunnel.Test: failed", lines[1]);
        Assert.Contains("System.InvalidOperationException: boom", lines[2]);
    }

    [Fact]
    public void RollsOverAtMidnight()
    {
        time.SetUtcNow(new DateTimeOffset(2026, 11, 27, 23, 59, 59, TimeSpan.Zero));
        using (var provider = new RollingFileLoggerProvider(dir, time, prefix: "app"))
        {
            var log = provider.CreateLogger("C");
            log.LogWarning("before");
            time.Advance(TimeSpan.FromSeconds(2));
            log.LogWarning("after");
        }

        Assert.Contains("WARN C: before", File.ReadAllText(Path.Combine(dir, "app-20261127.log")));
        var second = File.ReadAllText(Path.Combine(dir, "app-20261128.log"));
        Assert.Contains("WARN C: after", second);
        Assert.DoesNotContain("before", second);
    }

    [Fact]
    public void DeletesFilesOlderThan7Days()
    {
        File.WriteAllText(Path.Combine(dir, "service-20261101.log"), "old");
        File.WriteAllText(Path.Combine(dir, "service-20261125.log"), "recent");
        File.WriteAllText(Path.Combine(dir, "other-20261101.log"), "foreign prefix");

        using (var provider = new RollingFileLoggerProvider(dir, time))
            provider.CreateLogger("C").LogInformation("x");

        Assert.False(File.Exists(Path.Combine(dir, "service-20261101.log")));
        Assert.True(File.Exists(Path.Combine(dir, "service-20261125.log")));
        Assert.True(File.Exists(Path.Combine(dir, "other-20261101.log")));
    }

    [Fact]
    public void DeletesOldFiles_AtDayChange()
    {
        File.WriteAllText(Path.Combine(dir, "service-20261120.log"), "kept at start");
        using var provider = new RollingFileLoggerProvider(dir, time);
        var log = provider.CreateLogger("C");
        log.LogInformation("day 1");
        Assert.True(File.Exists(Path.Combine(dir, "service-20261120.log")));

        time.Advance(TimeSpan.FromDays(1));
        log.LogInformation("day 2");

        Assert.False(File.Exists(Path.Combine(dir, "service-20261120.log")));
    }

    [Fact]
    public void FileReadableWhileOpen()
    {
        using var provider = new RollingFileLoggerProvider(dir, time);
        var log = provider.CreateLogger("C");
        log.LogInformation("first");

        Assert.Contains("INFO C: first", ReadShared(Path.Combine(dir, "service-20261127.log")));

        log.LogInformation("second");
        Assert.Contains("INFO C: second", ReadShared(Path.Combine(dir, "service-20261127.log")));
    }

    [Fact]
    public void ConcurrentWrites_AreNotInterleaved()
    {
        using (var provider = new RollingFileLoggerProvider(dir, time))
        {
            Parallel.For(0, 200, i => provider.CreateLogger("C" + (i % 4)).LogInformation("message {I}", i));
        }

        var lines = File.ReadAllLines(Path.Combine(dir, "service-20261127.log"));
        Assert.Equal(200, lines.Length);
        Assert.All(lines, l => Assert.Matches(@"^2026-11-27T10:30:00\.000\+00:00 INFO C\d: message \d+$", l));
    }

    [Fact]
    public void SizeLimit_StopsGrowth_NoticeOnce_ResumesNextDay()
    {
        var today = Path.Combine(dir, "service-20261127.log");
        using (var provider = new RollingFileLoggerProvider(dir, time, maxBytesPerFile: 2000))
        {
            var log = provider.CreateLogger("C");
            for (var i = 0; i < 500; i++)
                log.LogWarning("Pipe client refused: pid {Pid}", i);

            var text = ReadShared(today);
            Assert.InRange(text.Length, 2000, 2400);   // one line and the notice past the limit at most
            Assert.Single(text.Split(Environment.NewLine), l => l.Contains("log size limit reached"));
            Assert.EndsWith("dropped until the next day ---" + Environment.NewLine, text);

            time.Advance(TimeSpan.FromDays(1));
            log.LogWarning("next day");
        }

        Assert.Contains("WARN C: next day", File.ReadAllText(Path.Combine(dir, "service-20261128.log")));
        var size = new FileInfo(today).Length;

        // A restart on the same day finds the file full and adds nothing, not even a second notice.
        var sameDay = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 18, 0, 0, TimeSpan.Zero));
        sameDay.SetLocalTimeZone(TimeZoneInfo.Utc);
        using (var again = new RollingFileLoggerProvider(dir, sameDay, maxBytesPerFile: 2000))
            again.CreateLogger("C").LogWarning("after restart");
        Assert.Equal(size, new FileInfo(today).Length);
    }

    [Fact]
    public void NoneLevel_IsDisabled()
    {
        using var provider = new RollingFileLoggerProvider(dir, time);
        var log = provider.CreateLogger("C");
        Assert.False(log.IsEnabled(LogLevel.None));
        Assert.True(log.IsEnabled(LogLevel.Trace));
    }
}
