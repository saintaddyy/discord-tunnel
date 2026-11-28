using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Tunnel.Core.Logging;

/// <summary>
/// Writes one log file per local day, <c>&lt;prefix&gt;-yyyyMMdd.log</c> in <c>logsDir</c>.
/// Line format: <c>yyyy-MM-ddTHH:mm:ss.fffzzz LEVEL Category: message</c>, the exception (if any) on the following lines.
/// Writes are serialized and flushed per line. The file is opened with <c>FileShare.ReadWrite | FileShare.Delete</c> so the
/// diagnostics builder can copy it while it is open. At creation and at each day change, <c>&lt;prefix&gt;-yyyyMMdd.log</c> files whose
/// date is more than <c>keepDays</c> days before today are deleted (best effort). Logging never throws.
/// A file stops growing at <c>maxBytesPerFile</c> (one notice line, then lines are dropped until the next day): whatever makes
/// the service log in a loop (a program hammering the pipe, a chatty winws) cannot fill the disk through a SYSTEM service.
/// </summary>
public sealed class RollingFileLoggerProvider : ILoggerProvider
{
    private readonly string logsDir;
    private readonly TimeProvider time;
    private readonly int keepDays;
    private readonly string prefix;
    private readonly long maxBytesPerFile;
    private readonly Lock gate = new();

    private DateOnly? currentDay;
    private StreamWriter? writer;
    private bool disposed;

    public const long DefaultMaxBytesPerFile = 10 * 1024 * 1024;

    public RollingFileLoggerProvider(string logsDir, TimeProvider time, int keepDays = 7, string prefix = "service",
        long maxBytesPerFile = DefaultMaxBytesPerFile)
    {
        ArgumentException.ThrowIfNullOrEmpty(logsDir);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(keepDays);
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytesPerFile);
        this.maxBytesPerFile = maxBytesPerFile;
        this.logsDir = logsDir;
        this.time = time;
        this.keepDays = keepDays;
        this.prefix = prefix;

        lock (gate)
        {
            Directory.CreateDirectory(logsDir);
            DeleteOldFiles(DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        }
    }

    public ILogger CreateLogger(string categoryName) => new RollingFileLogger(this, categoryName);

    internal void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var now = time.GetLocalNow();
        var sb = new StringBuilder(64 + message.Length);
        sb.Append(now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture))
          .Append(' ').Append(LevelName(level))
          .Append(' ').Append(category)
          .Append(": ").Append(message);
        if (exception is not null)
            sb.AppendLine().Append(exception);
        var line = sb.ToString();

        lock (gate)
        {
            if (disposed)
                return;
            try
            {
                var w = WriterFor(DateOnly.FromDateTime(now.DateTime));
                if (w.BaseStream.Length >= maxBytesPerFile)
                    return;   // full for today (the notice below is already in the file)
                w.WriteLine(line);
                w.Flush();
                if (w.BaseStream.Length >= maxBytesPerFile)
                {
                    w.WriteLine("--- log size limit reached; further lines are dropped until the next day ---");
                    w.Flush();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A logger must never take the service down; drop the file so the next line tries to reopen it.
                CloseWriter();
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            CloseWriter();
        }
    }

    private StreamWriter WriterFor(DateOnly day)
    {
        if (writer is not null && currentDay == day)
            return writer;

        var dayChanged = currentDay is not null && currentDay != day;
        CloseWriter();
        currentDay = day;
        if (dayChanged)
            DeleteOldFiles(day);

        Directory.CreateDirectory(logsDir);
        var path = Path.Combine(logsDir, FileName(day));
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return writer;
    }

    private void CloseWriter()
    {
        try
        {
            writer?.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        writer = null;
    }

    private string FileName(DateOnly day) =>
        $"{prefix}-{day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log";

    private void DeleteOldFiles(DateOnly today)
    {
        var cutoff = today.AddDays(-keepDays);
        string[] files;
        try
        {
            files = Directory.GetFiles(logsDir, prefix + "-*.log");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var datePart = name[(prefix.Length + 1)..];
            if (!DateOnly.TryParseExact(datePart, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                continue;
            if (date >= cutoff)
                continue;
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Best effort; retried at the next day change.
            }
        }
    }

    private static string LevelName(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRIT",
        _ => level.ToString().ToUpperInvariant(),
    };
}
