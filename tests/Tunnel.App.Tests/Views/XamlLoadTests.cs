using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tunnel.App.Install;
using Tunnel.App.Tests.Fakes;
using Tunnel.App.ViewModels;
using Tunnel.App.Views;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Injection;
using Tunnel.Platform.Users;

namespace Tunnel.App.Tests.Views;

/// <summary>Views are built and laid out off-screen on an STA thread with fake view models: no window is shown, nothing is elevated.</summary>
public class XamlLoadTests
{
    internal static void OnSta(Action action)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { action(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null)
            ExceptionDispatchInfo.Capture(error).Throw();
    }

    internal static Strings Lang(string culture) => Strings.For(CultureInfo.GetCultureInfo(culture));

    internal static readonly InteractiveUserInfo Anna = new("S-1-5-21-1", @"DESKTOP\Anna", @"C:\fake\Local", @"C:\fake\Desktop", @"C:\fake\Roaming");

    internal static InstallViewModel InstallVm(Strings s, bool elevated = true, IInstaller? installer = null) =>
        new(installer ?? new FakeInstaller(), () => Anna, _ =>
        [
            new DiscordInstall(DiscordVariant.Stable, @"C:\fake\Local\Discord", "1.0.9214", [], false),
            new DiscordInstall(DiscordVariant.Ptb, @"C:\fake\Local\DiscordPTB", "1.0.1150", [], false),
            new DiscordInstall(DiscordVariant.Canary, @"C:\fake\Local\DiscordCanary", "1.0.725", [], false),
        ], _ => true, s, elevated, new FakeElevator());

    internal static async Task<ControlViewModel> ControlVm(Strings s, StatusDto status, bool down = false)
    {
        var client = new FakeControlClient(new Journal()) { Current = status, FailConnect = down };
        var vm = new ControlViewModel(() => client, z => Task.FromResult(z), new FakeElevator(), s);
        await vm.StartAsync();
        return vm;
    }

    internal static FrameworkElement Layout(object vm, double width = 480, double height = 628)
    {
        var shell = new ShellView { DataContext = vm };
        shell.Measure(new Size(width, height));
        shell.Arrange(new Rect(0, 0, width, height));
        shell.UpdateLayout();
        return shell;
    }

    internal static T? Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t && match(t))
                return t;
            if (Find(child, match) is { } found)
                return found;
        }
        return null;
    }

    [Fact]
    public void InstallView_AllPhases_Load() => OnSta(() =>
    {
        foreach (var lang in new[] { "en-US", "ru-RU" })
        {
            var landing = Layout(InstallVm(Lang(lang), elevated: false));
            Assert.True(landing.ActualHeight > 0);
            var options = InstallVm(Lang(lang));
            var root = Layout(options);
            Assert.NotNull(Find<CheckBox>(root, c => c.DataContext is VariantItem));
        }
    });

    [Fact]
    public void ControlView_Loads_SwitchBoundToEnabled() => OnSta(() =>
    {
        var vm = ControlVm(Lang("en-US"), Status.Make()).GetAwaiter().GetResult();
        var root = Layout(vm);
        var sw = Find<CheckBox>(root, _ => true);
        Assert.NotNull(sw);
        Assert.True(sw!.IsChecked);
        Assert.True(sw.IsEnabled);

        var off = ControlVm(Lang("en-US"), Status.Make(BypassState.Off, reason: StatusReason.DiscordNotRunning, enabled: false, discordRunning: false))
            .GetAwaiter().GetResult();
        var root2 = Layout(off);
        var sw2 = Find<CheckBox>(root2, _ => true);
        Assert.False(sw2!.IsEnabled);
    });

    [Fact]
    public void UninstallView_Loads() => OnSta(() =>
    {
        var root = Layout(new UninstallViewModel(new FakeUninstaller(), Lang("ru-RU"), () => { }));
        Assert.True(root.ActualHeight > 0);
    });

    [Fact]
    public void InstallView_Failed_DetailIsASelectableReadOnlyBox() => OnSta(() =>
    {
        const string detail = "Win32Exception: CreateService failed: The name is already in use. (Win32 error 1078)";
        var installer = new FakeInstaller();
        installer.Results.Enqueue(new InstallResult(false, [], null, [], InstallErrors.Service, detail));
        var vm = InstallVm(Lang("ru-RU"), installer: installer);
        vm.InstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Assert.Equal(InstallPhase.Failed, vm.Phase);

        var root = Layout(vm);
        var box = Find<TextBox>(root, t => t.Text == detail);
        Assert.NotNull(box);
        Assert.True(box!.IsReadOnly);
        Assert.True(box.ActualHeight > 0);
    });

    [Fact]
    public void UninstallView_Problems_AreSelectableReadOnlyBoxes() => OnSta(() =>
    {
        var uninstaller = new FakeUninstaller
        {
            Result = new([new UninstallStepResult("svc:delete", false, "Win32Exception: DeleteService failed: Access is denied. (Win32 error 5)")], false),
        };
        var vm = new UninstallViewModel(uninstaller, Lang("en-US"), () => { });
        vm.UninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        var root = Layout(vm);
        var box = Find<TextBox>(root, t => t.Text.StartsWith("svc:delete: Win32Exception", StringComparison.Ordinal));
        Assert.NotNull(box);
        Assert.True(box!.IsReadOnly);
    });

    [Fact]
    public void ConfirmDialog_Constructs() => OnSta(() =>
    {
        var d = new ConfirmDialog(Lang("en-US"), "Close Discord?");
        Assert.Equal("Tunnel", d.Title);
    });
}

/// <summary>
/// Renders every page to PNG for the owner (no window, no elevation, fakes only). Manual: set TUNNEL_SCREENSHOT_DIR and run
/// <c>dotnet test tests/Tunnel.App.Tests --filter "FullyQualifiedName~ScreenshotTests"</c>.
/// </summary>
[Trait("Category", "Manual")]
public class ScreenshotTests
{
    [Fact]
    public void RenderAllPages() => XamlLoadTests.OnSta(() =>
    {
        var dir = Environment.GetEnvironmentVariable("TUNNEL_SCREENSHOT_DIR") ?? Path.Combine(Path.GetTempPath(), "tunnel-screens");
        Directory.CreateDirectory(dir);
        foreach (var lang in new[] { "ru-RU", "en-US" })
        {
            var s = XamlLoadTests.Lang(lang);
            var tag = lang[..2];

            Save(XamlLoadTests.InstallVm(s, elevated: false), dir, $"{tag}-1-landing.png");
            Save(XamlLoadTests.InstallVm(s), dir, $"{tag}-2-install-options.png");

            var running = new GatedInstaller();
            var vmRun = XamlLoadTests.InstallVm(s, installer: running);
            _ = vmRun.InstallCommand.ExecuteAsync(null);
            SpinUntil(() => running.Reported);
            Save(vmRun, dir, $"{tag}-3-install-progress.png");

            var doneInstaller = new FakeInstaller();
            doneInstaller.Results.Enqueue(FakeInstaller.Success("general (ALT3)", InstallWarnings.DefenderUnavailable));
            var vmDone = XamlLoadTests.InstallVm(s, installer: doneInstaller);
            vmDone.InstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Save(vmDone, dir, $"{tag}-4-install-done.png");

            Save(XamlLoadTests.ControlVm(s, Status.Make(ping: 38)).GetAwaiter().GetResult(), dir, $"{tag}-5-control-on.png");
            Save(XamlLoadTests.ControlVm(s, Status.Make(BypassState.Off, reason: StatusReason.DiscordNotRunning, enabled: false, discordRunning: false))
                .GetAwaiter().GetResult(), dir, $"{tag}-6-control-discord-closed.png");
            Save(XamlLoadTests.ControlVm(s, Status.Make(), down: true).GetAwaiter().GetResult(), dir, $"{tag}-7-control-service-down.png");
            Save(new UninstallViewModel(new FakeUninstaller(), s, () => { }), dir, $"{tag}-8-uninstall.png");
        }
    });

    private static void SpinUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until)
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private static void Save(object vm, string dir, string name)
    {
        const double scale = 1.5;
        var root = XamlLoadTests.Layout(vm);
        var bmp = new RenderTargetBitmap((int)(480 * scale), (int)(628 * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(Path.Combine(dir, name));
        png.Save(f);
    }

    /// <summary>Reports progress up to the probe step and never finishes (for the "installing" screenshot).</summary>
    private sealed class GatedInstaller : IInstaller
    {
        public volatile bool Reported;

        public Task<InstallResult> InstallAsync(InstallOptions o, IProgress<InstallProgress> progress, CancellationToken ct)
        {
            foreach (var step in new[] { InstallStep.CloseDiscord, InstallStep.DefenderExclusion, InstallStep.CreateFolder, InstallStep.CopyFiles,
                         InstallStep.InstallMod, InstallStep.WriteConfig, InstallStep.RegisterService, InstallStep.ConflictCheck })
                progress.Report(new InstallProgress(step, null, null));
            progress.Report(new InstallProgress(InstallStep.Probe, new ProbeProgress(true, 9, 21, "general (ALT4)"), null));
            Reported = true;
            return new TaskCompletionSource<InstallResult>().Task;
        }

        public Task<InstallResult> ContinueAsync(IProgress<InstallProgress> progress, CancellationToken ct) => new TaskCompletionSource<InstallResult>().Task;

        public Task<IReadOnlyList<ConflictInfo>> StopConflictAsync(string conflictId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ConflictInfo>>([]);
    }
}
