using System.IO;
using System.Collections.ObjectModel;
using Tunnel.App.Install;
using Tunnel.App.SystemActions;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Injection;
using Tunnel.Platform.Users;

namespace Tunnel.App.ViewModels;

public enum InstallPhase { Landing, Options, Running, Paused, Done, Failed }

public enum StepState { Pending, Active, Done, Skipped }

public sealed class VariantItem(DiscordVariant variant, string label, string detail) : ObservableObject
{
    private bool isChecked = true;

    public DiscordVariant Variant { get; } = variant;
    public string Label { get; } = label;
    public string Detail { get; } = detail;

    public bool IsChecked
    {
        get => isChecked;
        set
        {
            if (Set(ref isChecked, value))
                CheckedChanged?.Invoke();
        }
    }

    internal event Action? CheckedChanged;

    public static string Name(DiscordVariant v) => v switch
    {
        DiscordVariant.Ptb => "Discord PTB",
        DiscordVariant.Canary => "Discord Canary",
        _ => "Discord",
    };
}

public sealed class StepItem(InstallStep step, string label) : ObservableObject
{
    private StepState state;

    public InstallStep Step { get; } = step;
    public string Label { get; } = label;

    public StepState State
    {
        get => state;
        set => Set(ref state, value);
    }
}

/// <summary>
/// Install / Repair page. Unelevated it is a landing page whose one button relaunches Tunnel.exe elevated with
/// <c>--install</c>; elevated it shows the target user, the Discord variants, the Defender option, progress, conflicts and result.
/// </summary>
public sealed class InstallViewModel : ObservableObject
{
    private readonly IInstaller installer;
    private readonly Func<string, bool> confirm;
    private readonly IElevator elevator;
    private readonly bool repair;
    private readonly Action close;
    private readonly Action<Action> ui;
    private readonly InteractiveUserInfo? user;

    private InstallPhase phase;
    private bool addDefender = true;
    private string? errorText;
    private string? errorDetail;
    private string? resultText;
    private string? probeText;
    private double progressValue;

    public InstallViewModel(IInstaller installer, Func<InteractiveUserInfo?> detectUser, Func<string, IReadOnlyList<DiscordInstall>> locate,
        Func<string, bool> confirm, Strings strings, bool isElevated, IElevator elevator, bool repair = false, Action? close = null,
        Action<Action>? ui = null)
    {
        this.installer = installer;
        this.confirm = confirm;
        this.elevator = elevator;
        this.repair = repair;
        this.close = close ?? (() => { });
        this.ui = ui ?? (a => a());
        S = strings;
        IsElevated = isElevated;

        InstallCommand = new AsyncRelayCommand(_ => InstallAsync(), _ => CanInstall);
        StopConflictCommand = new AsyncRelayCommand(id => StopConflictAsync((string)id!), id => id is string && Phase == InstallPhase.Paused);
        ContinueCommand = new AsyncRelayCommand(_ => ContinueAsync(), _ => Phase == InstallPhase.Paused);
        CloseCommand = new RelayCommand(_ => this.close());
        BackCommand = new RelayCommand(_ => { ErrorText = null; ErrorDetail = null; Phase = InstallPhase.Options; });

        foreach (var step in Enum.GetValues<InstallStep>().Where(s => s != InstallStep.Done))
            Steps.Add(new StepItem(step, S["Step_" + step]));

        if (!isElevated)
        {
            phase = InstallPhase.Landing;
            return;
        }

        phase = InstallPhase.Options;
        user = detectUser();
        if (user is null)
        {
            errorText = S["NoUser"];
            return;
        }
        foreach (var d in locate(user.LocalAppData))
        {
            var item = new VariantItem(d.Variant, VariantItem.Name(d.Variant),
                d.LatestAppVersion is null ? S["VariantNoVersion"] : S.Format("VariantVersion", ("version", d.LatestAppVersion)));
            item.CheckedChanged += () => InstallCommand.RaiseCanExecuteChanged();
            Variants.Add(item);
        }
    }

    public Strings S { get; }
    public bool IsElevated { get; }
    public string Title => S[repair ? "RepairTitle" : "InstallTitle"];
    public string ActionLabel => S[repair ? "Repair" : "Install"];
    public string? TargetUserName => user?.UserName;
    public string ForUserText => user is null ? "" : S.Format("ForUser", ("user", user.UserName));
    public bool NoDiscordFound => user is not null && Variants.Count == 0;

    public ObservableCollection<VariantItem> Variants { get; } = [];
    public ObservableCollection<StepItem> Steps { get; } = [];
    public ObservableCollection<ConflictInfo> Conflicts { get; } = [];
    public ObservableCollection<string> Warnings { get; } = [];

    public AsyncRelayCommand InstallCommand { get; }
    public AsyncRelayCommand StopConflictCommand { get; }
    public AsyncRelayCommand ContinueCommand { get; }
    public RelayCommand CloseCommand { get; }
    public RelayCommand BackCommand { get; }

    public InstallPhase Phase
    {
        get => phase;
        private set
        {
            if (!Set(ref phase, value))
                return;
            foreach (var n in new[] { nameof(IsLanding), nameof(IsOptions), nameof(IsRunning), nameof(IsPaused), nameof(IsDone), nameof(IsFailed), nameof(IsFinished), nameof(RunningTitle) })
                OnPropertyChanged(n);
            InstallCommand.RaiseCanExecuteChanged();
            StopConflictCommand.RaiseCanExecuteChanged();
            ContinueCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsLanding => Phase == InstallPhase.Landing;
    public bool IsOptions => Phase == InstallPhase.Options;
    public bool IsRunning => Phase is InstallPhase.Running or InstallPhase.Paused;
    public bool IsPaused => Phase == InstallPhase.Paused;
    public bool IsDone => Phase == InstallPhase.Done;
    public bool IsFailed => Phase == InstallPhase.Failed;
    public bool IsFinished => Phase is InstallPhase.Done or InstallPhase.Failed;
    public string RunningTitle => S[repair ? "Repairing" : "Installing"];
    public string DoneTitle => S[repair ? "RepairDone" : "InstallDone"];

    public bool AddDefenderExclusion
    {
        get => addDefender;
        set => Set(ref addDefender, value);
    }

    public string? ErrorText
    {
        get => errorText;
        private set => Set(ref errorText, value);
    }

    /// <summary>The technical reason behind <see cref="ErrorText"/> (selectable, so the user can copy it to the owner).</summary>
    public string? ErrorDetail
    {
        get => errorDetail;
        private set => Set(ref errorDetail, value);
    }

    public string? ResultText
    {
        get => resultText;
        private set => Set(ref resultText, value);
    }

    public string? ProbeText
    {
        get => probeText;
        private set => Set(ref probeText, value);
    }

    /// <summary>0–100 over the install steps.</summary>
    public double ProgressValue
    {
        get => progressValue;
        private set => Set(ref progressValue, value);
    }

    private bool CanInstall =>
        Phase == InstallPhase.Landing || (Phase == InstallPhase.Options && user is not null && Variants.Any(v => v.IsChecked));

    private async Task InstallAsync()
    {
        if (Phase == InstallPhase.Landing)
        {
            if (elevator.Relaunch(repair ? StartupPlan.RepairVerb : StartupPlan.InstallVerb))
                close();
            return;
        }

        var options = new InstallOptions(user!, Variants.Where(v => v.IsChecked).Select(v => v.Variant).ToList(), AddDefenderExclusion, false);
        ResetProgress();
        Phase = InstallPhase.Running;
        var result = await Run(p => installer.InstallAsync(options, p, CancellationToken.None));
        if (result.Error == InstallErrors.DiscordRunning)
        {
            if (!confirm(S["ConfirmCloseDiscord"]))
            {
                Phase = InstallPhase.Options;
                return;
            }
            ResetProgress();
            result = await Run(p => installer.InstallAsync(options with { CloseDiscordConfirmed = true }, p, CancellationToken.None));
        }
        Apply(result);
    }

    private async Task StopConflictAsync(string id)
    {
        try
        {
            var left = await installer.StopConflictAsync(id, CancellationToken.None);
            ui(() =>
            {
                Conflicts.Clear();
                foreach (var c in left)
                    Conflicts.Add(c);
            });
        }
        catch (Exception e) when (e is Tunnel.Core.Control.CommandException or IOException or TimeoutException or InvalidOperationException)
        {
            ErrorText = e is Tunnel.Core.Control.CommandException ce ? S["Err_" + ce.Code] : S["Err_notConnected"];
        }
    }

    private async Task ContinueAsync()
    {
        ErrorText = null;
        Phase = InstallPhase.Running;
        Apply(await Run(p => installer.ContinueAsync(p, CancellationToken.None)));
    }

    private Task<InstallResult> Run(Func<IProgress<InstallProgress>, Task<InstallResult>> action)
    {
        var progress = new UiProgress(this);
        return Task.Run(async () =>
        {
            try
            {
                return await action(progress).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Something no step foresaw. Without this the elevated window would just vanish in the middle of an install
                // (there is no handler above an async command); shown as a failure, the user can read it and run Tunnel again.
                return new InstallResult(false, [], null, [], InstallErrors.Unexpected + e.GetType().Name + ": " + e.Message);
            }
        });
    }

    private void Apply(InstallResult r)
    {
        ui(() =>
        {
            foreach (var w in r.Warnings)
                Warnings.Add(WarningText(w));
            Conflicts.Clear();
            foreach (var c in r.Conflicts)
                Conflicts.Add(c);
            if (r.Ok)
            {
                foreach (var s in Steps)
                    s.State = s.State == StepState.Pending ? StepState.Skipped : StepState.Done;
                ProgressValue = 100;
                ResultText = r.BestStrategy is null ? S["NoBestStrategy"] : S.Format("BestStrategy", ("strategy", r.BestStrategy));
                Phase = InstallPhase.Done;
            }
            else if (r.Paused)
            {
                Phase = InstallPhase.Paused;
            }
            else
            {
                ErrorText = r.Error is { } error && error.StartsWith(InstallErrors.Unexpected, StringComparison.Ordinal)
                    ? S.Format("InstallError_unexpected", ("detail", error[InstallErrors.Unexpected.Length..]))
                    : S.Has("InstallError_" + r.Error) ? S["InstallError_" + r.Error] : r.Error;
                ErrorDetail = r.Detail;
                Phase = InstallPhase.Failed;
            }
        });
    }

    private void ResetProgress()
    {
        ErrorText = null;
        ErrorDetail = null;
        ProbeText = null;
        ProgressValue = 0;
        Warnings.Clear();
        foreach (var s in Steps)
            s.State = StepState.Pending;
    }

    private void OnProgress(InstallProgress p)
    {
        if (p.Step == InstallStep.Done)
            return;
        var index = Steps.ToList().FindIndex(s => s.Step == p.Step);
        for (var i = 0; i < Steps.Count; i++)
        {
            if (i < index)
                Steps[i].State = Steps[i].State is StepState.Active or StepState.Done ? StepState.Done : StepState.Skipped;
            else if (i == index)
                Steps[i].State = StepState.Active;
        }
        var share = 100.0 / Steps.Count;
        var within = p.Probe is { Total: > 0 } probe ? share * probe.Done / probe.Total : 0;
        ProgressValue = Math.Min(100, index * share + within);
        if (p.Step == InstallStep.Probe && p.Probe is { Total: > 0 })
            ProbeText = S.Format("ProbeProgress", ("done", p.Probe.Done.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("total", p.Probe.Total.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>Localizes an installer warning code (<see cref="InstallWarnings"/>).</summary>
    public string WarningText(string code)
    {
        if (S.Has("Warn_" + code))
            return S["Warn_" + code];
        var colon = code.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
            return code;
        var prefix = code[..colon];
        var rest = code[(colon + 1)..];
        return prefix switch
        {
            "probeFailed" => S.Format("Warn_probeFailed", ("code", S.Has("Err_" + rest) ? S["Err_" + rest] : rest)),
            "launchFailed" or "vencord" => S.Format("Warn_" + prefix, ("variant", VariantLabel(rest))),
            "patchError" or "foreign" => S.Format("Warn_" + prefix, ("path", rest)),
            _ => code,
        };
    }

    private static string VariantLabel(string camel) =>
        Enum.TryParse<DiscordVariant>(camel, ignoreCase: true, out var v) ? VariantItem.Name(v) : camel;

    private sealed class UiProgress(InstallViewModel vm) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => vm.ui(() => vm.OnProgress(value));
    }
}
