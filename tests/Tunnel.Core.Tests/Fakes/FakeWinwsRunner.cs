using Tunnel.Core.Abstractions;

namespace Tunnel.Core.Tests.Fakes;

/// <summary>
/// Records "start &lt;id&gt;" / "stop" in <see cref="Log"/>. The strategy id is <c>launch.Arguments[0]</c> (see <see cref="Strategy"/>).
/// Results are scripted per id in <see cref="Script"/> (default: Ok).
/// </summary>
public sealed class FakeWinwsRunner : IWinwsRunner
{
    public List<string> Log { get; } = [];

    public Dictionary<string, StartFailure> Script { get; } = [];

    /// <summary>Id of the strategy whose winws is running, null when stopped.</summary>
    public string? Running { get; private set; }

    public bool IsRunning => Running is not null;

    public event Action<int>? Exited;

    public static StrategyInfo Strategy(string id, bool supported = true) =>
        supported
            ? new StrategyInfo(id, id + ".bat", true, null, new WinwsLaunch(@"C:\zapret\bin\winws.exe", [id], @"C:\zapret\bin"))
            : new StrategyInfo(id, id + ".bat", false, "unknown variable", null);

    public Task<WinwsStartResult> StartAsync(WinwsLaunch launch, CancellationToken ct)
    {
        var id = launch.Arguments[0];
        Log.Add("start " + id);
        var failure = Script.GetValueOrDefault(id, StartFailure.None);
        if (failure != StartFailure.None)
            return Task.FromResult(new WinwsStartResult(false, failure, failure.ToString()));
        Running = id;
        return Task.FromResult(new WinwsStartResult(true, StartFailure.None, null));
    }

    public Task StopAsync()
    {
        Log.Add("stop");
        Running = null;
        return Task.CompletedTask;
    }

    public void RaiseExited(int code)
    {
        Running = null;
        Exited?.Invoke(code);
    }
}
