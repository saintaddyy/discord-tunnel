using Tunnel.App.Install;
using Tunnel.App.SystemActions;
using Tunnel.Contracts.Protocol;

namespace Tunnel.App.Tests.Fakes;

public sealed class FakeElevator : IElevator
{
    public bool Accept { get; set; } = true;
    public List<string> Verbs { get; } = [];

    public bool Relaunch(string verb)
    {
        Verbs.Add(verb);
        return Accept;
    }
}

/// <summary>Scripted install results; records the options of every call.</summary>
public sealed class FakeInstaller : IInstaller
{
    public Queue<InstallResult> Results { get; } = new();
    public List<InstallOptions> Calls { get; } = [];
    public List<string> Stopped { get; } = [];
    public int Continues { get; private set; }
    public IReadOnlyList<ConflictInfo> LeftAfterStop { get; set; } = [];

    public static InstallResult Success(string? best = "general (ALT2)", params string[] warnings) => new(true, [], best, warnings, null);

    public Task<InstallResult> InstallAsync(InstallOptions o, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        Calls.Add(o);
        progress.Report(new InstallProgress(InstallStep.CreateFolder, null, null));
        progress.Report(new InstallProgress(InstallStep.Probe, new ProbeProgress(true, 4, 21, "general"), null));
        return Task.FromResult(Results.Count > 0 ? Results.Dequeue() : Success());
    }

    public Task<InstallResult> ContinueAsync(IProgress<InstallProgress> progress, CancellationToken ct)
    {
        Continues++;
        return Task.FromResult(Results.Count > 0 ? Results.Dequeue() : Success());
    }

    public Task<IReadOnlyList<ConflictInfo>> StopConflictAsync(string conflictId, CancellationToken ct)
    {
        Stopped.Add(conflictId);
        return Task.FromResult(LeftAfterStop);
    }
}

public sealed class FakeUninstaller : IUninstaller
{
    public int Calls { get; private set; }
    public UninstallResult Result { get; set; } = new([new UninstallStepResult("rm:root", true, null)], false);

    public Task<UninstallResult> UninstallAsync(CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(Result);
    }
}
