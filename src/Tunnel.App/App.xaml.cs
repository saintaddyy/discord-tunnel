using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Tunnel.App.Install;
using Tunnel.App.SystemActions;
using Tunnel.App.ViewModels;
using Tunnel.App.Views;
using Tunnel.Contracts;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Injection;
using Tunnel.Core.Strategies;
using Tunnel.Platform.Security;
using Tunnel.Platform.Signing;
using Tunnel.Platform.Services;
using Tunnel.Platform.Users;
using Tunnel.Platform.Zapret;

namespace Tunnel.App;

/// <summary>
/// Entry: <see cref="StartupPlan.Decide"/> picks the page. Unelevated (asInvoker, owner decision 1) the window shows Control or
/// the Install landing page; Install / Repair / Uninstall relaunch Tunnel.exe elevated with one fixed verb.
/// </summary>
public partial class App : Application
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var strings = Strings.For(CultureInfo.CurrentUICulture);
        var paths = TunnelPaths.Default;
        var service = new ServiceInstaller();
        var elevator = new Elevator();
        var elevated = Elevator.IsElevated();
        var exists = ServiceExists(service);

        var decision = StartupPlan.Decide(e.Args, elevated, exists);
        if (decision.Page == StartupPage.RelaunchElevated)
        {
            if (elevator.Relaunch(decision.Verb!))
            {
                Shutdown();
                return;
            }
            decision = StartupPlan.Decide([], elevated, exists);   // UAC cancelled: stay, as if started without arguments
        }

        var window = new MainWindow();
        MainWindow = window;
        Action<Action> ui = a =>
        {
            if (Dispatcher.CheckAccess())
                a();
            else
                Dispatcher.BeginInvoke(a);
        };
        Action close = () => ui(window.Close);

        object vm = decision.Page switch
        {
            StartupPage.Control => new ControlViewModel(() => new PipeControlClient(paths), zip => CopyDiagnostics(paths, zip), elevator, strings, close, ui),
            StartupPage.Uninstall => new UninstallViewModel(CreateUninstaller(paths, service), strings, close),
            _ => CreateInstallViewModel(paths, service, elevator, strings, elevated, decision.Page == StartupPage.Repair, window, close, ui),
        };
        window.DataContext = vm;
        window.Show();

        if (vm is ControlViewModel control)
        {
            window.Closed += async (_, _) => await control.DisposeAsync();
            await control.StartAsync();
            var timer = new DispatcherTimer { Interval = RefreshInterval };
            timer.Tick += async (_, _) => await control.RefreshAsync();
            timer.Start();
        }
    }

    private static bool ServiceExists(IServiceInstaller service)
    {
        try
        {
            return service.Exists();
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static Task<string> CopyDiagnostics(TunnelPaths paths, string zip) =>
        Task.Run(() => DiagnosticsCopier.CopyToDesktop(zip, paths.DiagnosticsDir, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)));

    private static InstallViewModel CreateInstallViewModel(TunnelPaths paths, IServiceInstaller service, IElevator elevator, Strings strings,
        bool elevated, bool repair, Window window, Action close, Action<Action> ui)
    {
        IUserContext users = new UserContext();
        var zapret = new ZapretSetup(paths, new ZapretDownloader(), new AuthenticodeVerifier(), new StrategyCatalog());
        var installer = new Installer(paths, new EmbeddedPayload(), zapret, new Defender(), service, new DiscordCloser(), new DiscordLauncher(),
            new Shortcuts(), users, () => new PipeControlClient(paths), FolderAcl.ApplyLocked, FolderAcl.IsLocked, TimeProvider.System);

        InteractiveUserInfo? user = null;
        // The user of this window's own session (the one who started Tunnel.exe), not "the console": the same on a normal PC,
        // and the right one over Remote Desktop or in a Hyper-V enhanced session.
        Func<InteractiveUserInfo?> detect = () => user = elevated ? InteractiveUser.GetSessionUser() : null;
        Func<string, IReadOnlyList<DiscordInstall>> locate = lad =>
        {
            // The user's profile is read with the user's own token (spec 7.2), like every other profile access.
            try
            {
                return user is null ? [] : users.RunAs(user.Sid, () => DiscordLocator.Find(lad));
            }
            catch (UserNotLoggedOnException)
            {
                return [];
            }
        };
        return new InstallViewModel(installer, detect, locate, message => ConfirmDialog.Ask(window, strings, message), strings, elevated,
            elevator, repair, close, ui, pickZip: () => PickZip(window, strings));
    }

    /// <summary>"Choose a downloaded archive": a zapret release zip the user got by other means (checked by SHA-256 afterwards).</summary>
    private static string? PickZip(Window owner, Strings strings)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = strings["PickZapretZipTitle"],
            Filter = "zapret-discord-youtube (*.zip)|*.zip",
            CheckFileExists = true,
            Multiselect = false,
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    private static Uninstaller CreateUninstaller(TunnelPaths paths, IServiceInstaller service)
    {
        var control = new ServiceControl();
        return new Uninstaller(paths, service, control, new ConflictScanner(control, new ProcessQuery(), paths.ZapretDir), new Defender(),
            new TcpTimestamps(), new Shortcuts(), new UserContext(), LeftoverKiller.KillUnder,
            sessionUser: () => InteractiveUser.GetSessionUser() is { } u ? (u.Sid, u.LocalAppData) : null, isFolderLocked: FolderAcl.IsLocked);
    }
}
