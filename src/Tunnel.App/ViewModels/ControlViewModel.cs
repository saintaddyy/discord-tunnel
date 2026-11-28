using System.Globalization;
using System.IO;
using System.Text.Json;
using Tunnel.App.Install;
using Tunnel.App.SystemActions;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Control;

namespace Tunnel.App.ViewModels;

/// <summary>
/// The unelevated Tunnel window (owner decision 1): status, on/off, Diagnostics — the only things <see cref="Commands.AppAllowed"/>
/// lets it send — plus Repair / Uninstall, which relaunch Tunnel.exe elevated. The switch works only while Discord runs.
/// </summary>
public sealed class ControlViewModel : ObservableObject, IAsyncDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    private readonly Func<IControlClient> clientFactory;
    private readonly Func<string, Task<string>> copyToDesktop;
    private readonly IElevator elevator;
    private readonly Action close;
    private readonly Action<Action> ui;

    private IControlClient? client;
    private StatusDto? status;
    private bool connecting = true;
    private bool enabled;
    private string? errorText;
    private string? diagnosticsText;
    private bool togglePending;

    public ControlViewModel(Func<IControlClient> clientFactory, Func<string, Task<string>> copyDiagnosticsToUserDesktop, IElevator elevator,
        Strings strings, Action? close = null, Action<Action>? ui = null)
    {
        this.clientFactory = clientFactory;
        copyToDesktop = copyDiagnosticsToUserDesktop;
        this.elevator = elevator;
        this.close = close ?? (() => { });
        this.ui = ui ?? (a => a());
        S = strings;
        DiagnosticsCommand = new AsyncRelayCommand(_ => DiagnosticsAsync(), _ => Connected);
        RepairCommand = new RelayCommand(_ => Relaunch(StartupPlan.RepairVerb));
        UninstallCommand = new RelayCommand(_ => Relaunch(StartupPlan.UninstallVerb));
    }

    public Strings S { get; }

    public AsyncRelayCommand DiagnosticsCommand { get; }
    public RelayCommand RepairCommand { get; }
    public RelayCommand UninstallCommand { get; }

    /// <summary>The last toggle request (tests await it).</summary>
    public Task PendingToggle { get; private set; } = Task.CompletedTask;

    public bool Connected => client is not null && status is not null;
    public bool ServiceDown => !connecting && !Connected;
    public bool CanToggle => Connected && status!.DiscordRunning && !togglePending;

    public bool Enabled
    {
        get => enabled;
        set
        {
            if (value == enabled)
                return;
            if (!CanToggle)
            {
                OnPropertyChanged();   // snap the switch back
                return;
            }
            enabled = value;
            OnPropertyChanged();
            PendingToggle = ToggleAsync(value);
        }
    }

    public string Dot
    {
        get
        {
            if (!Connected)
                return "grey";
            var s = status!;
            if (s.State == BypassState.Off && s.Reason is StatusReason.DiscordNotRunning or StatusReason.ManualOff or StatusReason.Ok)
                return "grey";
            return s.Health switch
            {
                Health.Green => "green",
                Health.Yellow => "yellow",
                _ => "red",
            };
        }
    }

    public string StatusText
    {
        get
        {
            if (connecting && !Connected)
                return S["StatusConnecting"];
            if (!Connected)
                return S["StatusServiceDown"];
            var s = status!;
            switch (s.State)
            {
                case BypassState.Probing when s.Probe is { } p:
                    return S.Format("StatusProbing", ("done", Num(p.Done)), ("total", Num(p.Total)));
                case BypassState.Starting:
                    return S["StatusStarting"];
                case BypassState.On:
                    var name = s.Strategy ?? "—";
                    return s.PingMs is { } ping
                        ? S.Format("StatusOnPing", ("strategy", name), ("ping", Num(ping)))
                        : S.Format("StatusOn", ("strategy", name));
                case BypassState.Off when s.Reason == StatusReason.Ok:
                    return S["StatusOff"];
                default:
                    return ReasonText(s);
            }
        }
    }

    public string? StatusHint => ServiceDown ? S["StatusServiceDownHint"] : null;

    /// <summary>One line under the switch that says what the status line does not; null when there is nothing to add.</summary>
    public string? ToggleHint
    {
        get
        {
            if (!Connected)
                return null;
            var s = status!;
            if (!s.DiscordRunning)
                return S[s.Settings.AutoOn ? "ToggleDiscordNotRunning" : "ToggleNeedsDiscord"];
            if (!enabled)
                return S["ToggleOffHint"];
            return s.State == BypassState.On ? S["ToggleOnHint"] : null;
        }
    }

    public string? StrategyName => status?.Strategy;

    public string FooterText => S.Format("Footer", ("app", status?.ServiceVersion ?? AppVersion), ("zapret", status?.ZapretVersion ?? "—"));

    public string? ErrorText
    {
        get => errorText;
        private set => Set(ref errorText, value);
    }

    public string? DiagnosticsText
    {
        get => diagnosticsText;
        private set => Set(ref diagnosticsText, value);
    }

    private static string AppVersion => typeof(ControlViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public async Task StartAsync() => await RefreshAsync();

    /// <summary>Connects (again) when there is no connection; the view calls it on a timer.</summary>
    public async Task RefreshAsync()
    {
        if (client is not null)
        {
            try
            {
                Apply(await client.GetStatusAsync(CancellationToken.None));
            }
            catch (Exception e) when (IsPipeFailure(e))
            {
                await DropAsync();
            }
            return;
        }

        var c = clientFactory();
        try
        {
            await c.ConnectAsync(ConnectTimeout, CancellationToken.None);
            c.StatusReceived += OnStatus;
            c.Disconnected += OnDisconnected;
            client = c;
            Apply(await c.GetStatusAsync(CancellationToken.None));
        }
        catch (Exception e) when (IsPipeFailure(e))
        {
            c.StatusReceived -= OnStatus;
            c.Disconnected -= OnDisconnected;
            client = null;
            await c.DisposeAsync();
            ui(() =>
            {
                connecting = false;
                status = null;
                NotifyAll();
            });
        }
    }

    private void OnStatus(StatusDto s) => Apply(s);

    private void OnDisconnected() => _ = DropAsync();

    private async Task DropAsync()
    {
        var c = client;
        client = null;
        ui(() =>
        {
            status = null;
            connecting = false;
            NotifyAll();
        });
        if (c is not null)
        {
            c.StatusReceived -= OnStatus;
            c.Disconnected -= OnDisconnected;
            await c.DisposeAsync();
        }
    }

    private void Apply(StatusDto s) => ui(() =>
    {
        status = s;
        connecting = false;
        if (!togglePending)
            enabled = s.Enabled;
        NotifyAll();
    });

    private async Task ToggleAsync(bool value)
    {
        var c = client;
        if (c is null)
            return;
        togglePending = true;
        ErrorText = null;
        OnPropertyChanged(nameof(CanToggle));
        try
        {
            var s = await c.SendAsync(Commands.SetEnabled, new SetEnabledArgs(value), CancellationToken.None);
            togglePending = false;
            Apply(s);
        }
        catch (CommandException e)
        {
            togglePending = false;
            ui(() =>
            {
                ErrorText = ErrorFor(e.Code);
                enabled = status?.Enabled ?? !value;
                NotifyAll();
            });
        }
        catch (Exception e) when (IsPipeFailure(e))
        {
            togglePending = false;
            await DropAsync();
        }
    }

    private async Task DiagnosticsAsync()
    {
        var c = client;
        if (c is null)
            return;
        ErrorText = null;
        DiagnosticsText = S["DiagnosticsBusy"];
        try
        {
            var zip = await c.BuildDiagnosticsAsync(CancellationToken.None);
            var saved = await copyToDesktop(zip);
            DiagnosticsText = S.Format("DiagnosticsSaved", ("file", Path.GetFileName(saved)));
        }
        catch (CommandException e)
        {
            DiagnosticsText = null;
            ErrorText = ErrorFor(e.Code);
        }
        catch (Exception e) when (IsPipeFailure(e) || e is UnauthorizedAccessException)
        {
            DiagnosticsText = null;
            ErrorText = S["Err_notConnected"];
        }
    }

    private void Relaunch(string verb)
    {
        ErrorText = null;
        if (elevator.Relaunch(verb))
            close();
    }

    private string ReasonText(StatusDto s)
    {
        var key = "Reason_" + JsonNamingPolicy.CamelCase.ConvertName(s.Reason.ToString());
        return s.Reason == StatusReason.Conflict
            ? S.Format(key, ("names", string.Join(", ", s.Conflicts.Select(c => c.Name))))
            : S[key];
    }

    private string ErrorFor(string code) => S.Has("Err_" + code) ? S["Err_" + code] : S["Err_internal"];

    private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static bool IsPipeFailure(Exception e) =>
        e is IOException or TimeoutException or InvalidOperationException or InvalidDataException or JsonException or OperationCanceledException;

    private void NotifyAll()
    {
        foreach (var n in new[] { nameof(Connected), nameof(ServiceDown), nameof(CanToggle), nameof(Enabled), nameof(Dot), nameof(StatusText),
                     nameof(StatusHint), nameof(ToggleHint), nameof(StrategyName), nameof(FooterText) })
            OnPropertyChanged(n);
        DiagnosticsCommand.RaiseCanExecuteChanged();
    }

    public async ValueTask DisposeAsync()
    {
        var c = client;
        client = null;
        if (c is not null)
            await c.DisposeAsync();
    }
}
