using System.Globalization;
using Tunnel.App.Install;
using Tunnel.App.Tests.Fakes;
using Tunnel.App.ViewModels;
using Tunnel.Contracts.Protocol;

namespace Tunnel.App.Tests.ViewModels;

public class ControlViewModelTests
{
    private static readonly Strings En = Strings.For(CultureInfo.GetCultureInfo("en-US"));

    private sealed class Rig
    {
        public Journal J { get; } = new();
        public FakeControlClient Client { get; }
        public FakeElevator Elevator { get; } = new();
        public List<string> Copied { get; } = [];
        public int Closed { get; private set; }
        public ControlViewModel Vm { get; }

        public Rig(Action<FakeControlClient>? arrange = null)
        {
            Client = new FakeControlClient(J);
            arrange?.Invoke(Client);
            Vm = new ControlViewModel(() => Client, zip => { Copied.Add(zip); return Task.FromResult(@"C:\Users\anna\Desktop\" + System.IO.Path.GetFileName(zip)); },
                Elevator, En, () => Closed++);
        }
    }

    private static async Task<Rig> Started(Action<FakeControlClient>? arrange = null)
    {
        var rig = new Rig(arrange);
        await rig.Vm.StartAsync();
        return rig;
    }

    [Fact]
    public async Task Toggle_SendsSetEnabled()
    {
        var rig = await Started();
        Assert.True(rig.Vm.Enabled);
        rig.Vm.Enabled = false;
        await rig.Vm.PendingToggle;
        Assert.Equal(Commands.SetEnabled, rig.Client.Sent[^1]);
        Assert.False(rig.Vm.Enabled);
        Assert.Equal("grey", rig.Vm.Dot);
        Assert.Equal(En["Reason_manualOff"], rig.Vm.StatusText);
    }

    [Fact]
    public async Task Toggle_DisabledWhenDiscordNotRunning()
    {
        var rig = await Started(c => c.Current = Status.Make(BypassState.Off, reason: StatusReason.DiscordNotRunning, enabled: false, discordRunning: false));
        Assert.False(rig.Vm.CanToggle);
        Assert.Equal(En["ToggleDiscordNotRunning"], rig.Vm.ToggleHint);
        var sent = rig.Client.Sent.Count;
        rig.Vm.Enabled = true;
        await rig.Vm.PendingToggle;
        Assert.Equal(sent, rig.Client.Sent.Count);
        Assert.False(rig.Vm.Enabled);
    }

    [Fact]
    public async Task Toggle_Refused_RevertsAndShowsError()
    {
        var rig = await Started();
        rig.Client.FailCommandCode = ErrorCodes.Conflict;
        rig.Vm.Enabled = false;
        await rig.Vm.PendingToggle;
        Assert.True(rig.Vm.Enabled);
        Assert.Equal(En["Err_conflict"], rig.Vm.ErrorText);
    }

    [Fact]
    public async Task StatusEvent_UpdatesDotAndText()
    {
        var rig = await Started();
        Assert.Equal("green", rig.Vm.Dot);
        Assert.Contains("general (ALT2)", rig.Vm.StatusText);
        rig.Client.Raise(Status.Make(BypassState.Error, Health.Red, StatusReason.FilesMissing));
        Assert.Equal("red", rig.Vm.Dot);
        Assert.Equal(En["Reason_filesMissing"], rig.Vm.StatusText);
        rig.Client.Raise(Status.Make(BypassState.Probing, Health.Yellow, probe: new ProbeProgress(true, 3, 21, "x")));
        Assert.Equal("yellow", rig.Vm.Dot);
        Assert.Equal(En.Format("StatusProbing", ("done", "3"), ("total", "21")), rig.Vm.StatusText);
    }

    [Fact]
    public async Task Diagnostics_CopiesToUserDesktop()
    {
        var rig = await Started();
        await rig.Vm.DiagnosticsCommand.ExecuteAsync(null);
        Assert.Equal([rig.Client.DiagnosticsZip], rig.Copied);
        Assert.Contains("tunnel-diagnostics.zip", rig.Vm.DiagnosticsText);
    }

    [Fact]
    public async Task ToggleHint_NeverRepeatsTheStatusLine()
    {
        var on = await Started();
        Assert.Equal(En["ToggleOnHint"], on.Vm.ToggleHint);

        var manualOff = await Started(c => c.Current = Status.Make(BypassState.Off, Health.Yellow, StatusReason.ManualOff, enabled: false));
        Assert.Equal(En["ToggleOffHint"], manualOff.Vm.ToggleHint);

        var autoOff = await Started(c => c.Current = Status.Make(BypassState.Off, reason: StatusReason.DiscordNotRunning, enabled: false, discordRunning: false)
            with { Settings = new SettingsDto(false, true, UpdateMode.Offer) });
        Assert.Equal(En["ToggleNeedsDiscord"], autoOff.Vm.ToggleHint);

        var conflict = await Started(c => c.Current = Status.Make(BypassState.Error, Health.Red, StatusReason.Conflict,
            conflicts: [new ConflictInfo("service:GoodbyeDPI", "service", "GoodbyeDPI")]));
        Assert.Null(conflict.Vm.ToggleHint);   // "on while Discord runs" would be wrong here; the status line names the conflict

        var down = await Started(c => c.FailConnect = true);
        Assert.Null(down.Vm.ToggleHint);
    }

    [Fact]
    public async Task ServiceDown_ShowsRepair()
    {
        var rig = await Started(c => c.FailConnect = true);
        Assert.True(rig.Vm.ServiceDown);
        Assert.False(rig.Vm.CanToggle);
        Assert.Equal("grey", rig.Vm.Dot);
        Assert.Equal(En["StatusServiceDown"], rig.Vm.StatusText);
        Assert.True(rig.Vm.RepairCommand.CanExecute(null));
    }

    [Fact]
    public async Task Disconnect_ThenReconnects()
    {
        var rig = await Started();
        rig.Client.Drop();
        Assert.True(rig.Vm.ServiceDown);
        await rig.Vm.RefreshAsync();
        Assert.False(rig.Vm.ServiceDown);
    }

    [Fact]
    public async Task Repair_RelaunchesElevated()
    {
        var rig = await Started();
        rig.Vm.RepairCommand.Execute(null);
        Assert.Equal(["--repair"], rig.Elevator.Verbs);
        Assert.Equal(1, rig.Closed);
    }

    [Fact]
    public async Task Uninstall_RelaunchesElevated()
    {
        var rig = await Started();
        rig.Vm.UninstallCommand.Execute(null);
        Assert.Equal(["--uninstall"], rig.Elevator.Verbs);
        Assert.Equal(1, rig.Closed);
    }

    [Fact]
    public async Task ElevationCancelled_StaysWithoutError()
    {
        var rig = await Started();
        rig.Elevator.Accept = false;
        rig.Vm.RepairCommand.Execute(null);
        Assert.Equal(0, rig.Closed);
        Assert.Null(rig.Vm.ErrorText);
    }

    [Fact]
    public async Task Control_SendsOnlyAppAllowedCommands()
    {
        var rig = await Started();
        rig.Vm.Enabled = false;
        await rig.Vm.PendingToggle;
        rig.Vm.Enabled = true;
        await rig.Vm.PendingToggle;
        await rig.Vm.DiagnosticsCommand.ExecuteAsync(null);
        await rig.Vm.RefreshAsync();
        rig.Vm.RepairCommand.Execute(null);
        Assert.NotEmpty(rig.Client.Sent);
        Assert.All(rig.Client.Sent, c => Assert.Contains(c, Commands.AppAllowed));
    }
}
