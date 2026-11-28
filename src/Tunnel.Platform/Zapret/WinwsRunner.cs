using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Tunnel.Core.Abstractions;

namespace Tunnel.Platform.Zapret;

/// <summary>
/// Runs one winws process, always inside a kill-on-close <see cref="JobObject"/> (spec 4, 7.1). Never starts the
/// flowseal <c>.bat</c> files: the exe is started directly with <see cref="ProcessStartInfo.ArgumentList"/>.
/// </summary>
public sealed class WinwsRunner : IWinwsRunner, IDisposable
{
    private const int RecentLimit = 50;
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(5);

    private readonly ILogger<WinwsRunner> _log;
    private readonly TimeSpan _earlyExitWindow;
    private readonly object _gate = new();
    private readonly Queue<string> _recent = new();
    private Run? _current;
    private bool _disposed;

    public WinwsRunner(ILogger<WinwsRunner> log, TimeSpan? earlyExitWindow = null)
    {
        _log = log;
        _earlyExitWindow = earlyExitWindow ?? TimeSpan.FromSeconds(2);
    }

    public event Action<int>? Exited;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _current is { } run && !run.HasExited;
            }
        }
    }

    /// <summary>Last 50 stdout/stderr lines of the most recent start.</summary>
    public IReadOnlyList<string> RecentOutput
    {
        get
        {
            lock (_recent)
            {
                return [.. _recent];
            }
        }
    }

    public async Task<WinwsStartResult> StartAsync(WinwsLaunch launch, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await StopAsync().ConfigureAwait(false);

        var missing = FindMissingFiles(launch);
        if (missing.Count > 0)
        {
            var detail = string.Join(", ", missing);
            _log.LogWarning("winws files missing: {Missing}", detail);
            return new WinwsStartResult(false, StartFailure.FilesMissing, detail);
        }

        lock (_recent) _recent.Clear();

        var psi = new ProcessStartInfo
        {
            FileName = launch.ExePath,
            WorkingDirectory = launch.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in launch.Arguments) psi.ArgumentList.Add(a);

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var run = new Run(process);
        process.OutputDataReceived += (_, e) => OnLine(e.Data, isError: false, run);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data, isError: true, run);
        process.Exited += (_, _) => OnExited(run);

        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            process.Dispose();
            var kind = ex.NativeErrorCode is 2 or 3 or 225 or 1260 ? StartFailure.FilesMissing : StartFailure.LaunchError;
            _log.LogError(ex, "winws launch failed ({Kind})", kind);
            return new WinwsStartResult(false, kind, $"{ex.NativeErrorCode}: {ex.Message}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            process.Dispose();
            _log.LogError(ex, "winws launch failed");
            return new WinwsStartResult(false, StartFailure.LaunchError, ex.Message);
        }

        // winws must never run outside a kill-on-close job (spec 4).
        try
        {
            run.Job = new JobObject();
            run.Job.Assign(process);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            _log.LogError(ex, "Could not put winws into a job object; killing it");
            KillQuietly(process);
            run.Job?.Dispose();
            process.Dispose();
            return new WinwsStartResult(false, StartFailure.LaunchError, "job object: " + ex.Message);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        lock (_gate) _current = run;
        _log.LogInformation("winws started, pid {Pid}", process.Id);

        try
        {
            using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
            window.CancelAfter(_earlyExitWindow);
            try
            {
                await process.WaitForExitAsync(window.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // window elapsed, still running
            }
        }
        catch (OperationCanceledException)
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }

        lock (_gate)
        {
            if (!process.HasExited)
            {
                run.Reported = true;
                return new WinwsStartResult(true, StartFailure.None, null);
            }
            if (_current == run) _current = null;
        }

        // Exited inside the window: drain the redirected output, then report.
        process.WaitForExit();
        var code = process.ExitCode;
        var detail2 = $"exit code {code}: {run.LastStderr ?? run.LastStdout ?? ""}".TrimEnd(' ', ':');
        _log.LogWarning("winws exited early: {Detail}", detail2);
        run.Job.Dispose();
        process.Dispose();
        return new WinwsStartResult(false, StartFailure.ExitedEarly, detail2);
    }

    public async Task StopAsync()
    {
        Run? run;
        lock (_gate)
        {
            run = _current;
            _current = null;
            if (run is not null) run.Stopping = true;
        }
        if (run is null) return;

        run.Job?.Dispose();   // kill-on-close kills winws and anything it started
        using var timeout = new CancellationTokenSource(StopWait);
        try
        {
            await run.Process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillQuietly(run.Process);
        }
        _log.LogInformation("winws stopped");
        run.Process.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Run? run;
        lock (_gate)
        {
            run = _current;
            _current = null;
            if (run is not null) run.Stopping = true;
        }
        if (run is null) return;
        run.Job?.Dispose();
        try
        {
            if (!run.Process.WaitForExit(StopWait)) KillQuietly(run.Process);
        }
        catch (InvalidOperationException)
        {
        }
        run.Process.Dispose();
    }

    /// <summary>
    /// Exe, WinDivert files next to it, and every rooted file path inside the version folder that an argument
    /// references (text after the last <c>@</c>, else after the first <c>=</c>). Returns file names, in order, unique.
    /// </summary>
    internal static List<string> FindMissingFiles(WinwsLaunch launch)
    {
        var bin = Path.GetDirectoryName(launch.ExePath) ?? "";
        var versionDir = Path.GetDirectoryName(bin);
        var required = new List<string> { launch.ExePath, Path.Combine(bin, "WinDivert.dll"), Path.Combine(bin, "WinDivert64.sys") };

        foreach (var arg in launch.Arguments)
        {
            string candidate;
            var at = arg.LastIndexOf('@');
            var eq = arg.IndexOf('=');
            if (at >= 0) candidate = arg[(at + 1)..];
            else if (eq >= 0) candidate = arg[(eq + 1)..];
            else candidate = arg;
            if (versionDir is null || !Path.IsPathFullyQualified(candidate)) continue;
            string full;
            try { full = Path.GetFullPath(candidate); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (IsUnder(full, versionDir)) required.Add(full);
        }

        var missing = new List<string>();
        foreach (var path in required)
        {
            if (File.Exists(path)) continue;
            var name = Path.GetFileName(path);
            if (!missing.Contains(name, StringComparer.OrdinalIgnoreCase)) missing.Add(name);
        }
        return missing;
    }

    internal static bool IsUnder(string path, string dir)
    {
        var d = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }

    private void OnLine(string? line, bool isError, Run run)
    {
        if (line is null) return;
        if (isError)
        {
            run.LastStderr = line;
            _log.LogWarning("winws: {Line}", line);
        }
        else
        {
            run.LastStdout = line;
            _log.LogInformation("winws: {Line}", line);
        }
        lock (_recent)
        {
            _recent.Enqueue(line);
            while (_recent.Count > RecentLimit) _recent.Dequeue();
        }
    }

    private void OnExited(Run run)
    {
        bool raise;
        lock (_gate)
        {
            raise = run.Reported && !run.Stopping && _current == run;
            if (raise) _current = null;
        }
        if (!raise) return;

        int code;
        try
        {
            run.Process.WaitForExit();   // flush redirected output
            code = run.Process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            code = -1;
        }
        _log.LogWarning("winws exited unexpectedly with code {Code}", code);
        run.Job?.Dispose();
        run.Process.Dispose();
        Exited?.Invoke(code);
    }

    private static void KillQuietly(Process p)
    {
        try { p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }

    private sealed class Run(Process process)
    {
        public Process Process { get; } = process;
        public JobObject? Job { get; set; }
        public volatile bool Reported;
        public volatile bool Stopping;
        public volatile string? LastStderr;
        public volatile string? LastStdout;

        public bool HasExited
        {
            get
            {
                try { return Process.HasExited; }
                catch (InvalidOperationException) { return true; }
            }
        }
    }
}
