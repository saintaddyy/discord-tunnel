using System.Collections.ObjectModel;
using Tunnel.App.Install;

namespace Tunnel.App.ViewModels;

public enum UninstallPhase { Confirm, Running, Done }

/// <summary>Elevated <c>--uninstall</c>: asks first, in this elevated instance (a stray command line never uninstalls silently).</summary>
public sealed class UninstallViewModel : ObservableObject
{
    private readonly IUninstaller uninstaller;
    private UninstallPhase phase = UninstallPhase.Confirm;
    private string? resultText;

    public UninstallViewModel(IUninstaller uninstaller, Strings strings, Action close)
    {
        this.uninstaller = uninstaller;
        S = strings;
        UninstallCommand = new AsyncRelayCommand(_ => RunAsync(), _ => Phase == UninstallPhase.Confirm);
        CancelCommand = new RelayCommand(_ => close(), _ => Phase != UninstallPhase.Running);
        CloseCommand = new RelayCommand(_ => close());
    }

    public Strings S { get; }
    public AsyncRelayCommand UninstallCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand CloseCommand { get; }
    public ObservableCollection<string> Problems { get; } = [];

    public UninstallPhase Phase
    {
        get => phase;
        private set
        {
            if (!Set(ref phase, value))
                return;
            OnPropertyChanged(nameof(IsConfirm));
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsDone));
            UninstallCommand.RaiseCanExecuteChanged();
            CancelCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsConfirm => Phase == UninstallPhase.Confirm;
    public bool IsRunning => Phase == UninstallPhase.Running;
    public bool IsDone => Phase == UninstallPhase.Done;
    public bool HasProblems => Problems.Count > 0;

    public string? ResultText
    {
        get => resultText;
        private set => Set(ref resultText, value);
    }

    private async Task RunAsync()
    {
        Phase = UninstallPhase.Running;
        try
        {
            var r = await uninstaller.UninstallAsync(CancellationToken.None);
            foreach (var s in r.Steps.Where(s => !s.Ok))
                Problems.Add($"{s.Name}: {s.Detail}");
            ResultText = S[r.RebootNeeded ? "UninstallDoneReboot" : "UninstallDone"];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Not one of the recorded steps: say so instead of letting the elevated window vanish half-way.
            Problems.Add($"{e.GetType().Name}: {e.Message}");
            ResultText = S["UninstallStopped"];
        }
        OnPropertyChanged(nameof(HasProblems));
        Phase = UninstallPhase.Done;
    }
}
