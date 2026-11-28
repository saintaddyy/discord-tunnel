using System.Globalization;
using Tunnel.App;
using Tunnel.App.Install;
using Tunnel.App.SystemActions;
using Tunnel.App.Tests.Fakes;
using Tunnel.App.ViewModels;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Injection;
using Tunnel.Platform.Users;

namespace Tunnel.App.Tests.ViewModels;

public class InstallViewModelTests
{
    private static readonly Strings En = Strings.For(CultureInfo.GetCultureInfo("en-US"));
    private static readonly InteractiveUserInfo Anna = new("S-1-5-21-1", @"PC\anna", @"C:\fake\Local", @"C:\fake\Desktop", @"C:\fake\Roaming");

    private static IReadOnlyList<DiscordInstall> TwoVariants(string _) =>
    [
        new(DiscordVariant.Stable, @"C:\fake\Local\Discord", "1.0.9200", [], false),
        new(DiscordVariant.Canary, @"C:\fake\Local\DiscordCanary", "1.0.700", [], false),
    ];

    private sealed class Rig
    {
        public FakeInstaller Installer { get; } = new();
        public FakeElevator Elevator { get; } = new();
        public List<string> Asked { get; } = [];
        public bool Answer { get; set; } = true;
        public int Closed { get; private set; }
        public InstallViewModel Vm { get; }

        public Rig(bool elevated = true, InteractiveUserInfo? user = null, bool noUser = false, Func<string, IReadOnlyList<DiscordInstall>>? locate = null,
            Func<string?>? pickZip = null)
        {
            Vm = new InstallViewModel(Installer, () => noUser ? null : user ?? Anna, locate ?? TwoVariants,
                q => { Asked.Add(q); return Answer; }, En, elevated, Elevator, repair: false, close: () => Closed++, pickZip: pickZip);
        }
    }

    [Fact]
    public void Install_DefaultsDefenderOn_AllVariantsChecked()
    {
        var rig = new Rig();
        Assert.True(rig.Vm.AddDefenderExclusion);
        Assert.False(string.IsNullOrWhiteSpace(rig.Vm.S["DefenderHint"]));
        Assert.Equal([DiscordVariant.Stable, DiscordVariant.Canary], rig.Vm.Variants.Select(v => v.Variant));
        Assert.All(rig.Vm.Variants, v => Assert.True(v.IsChecked));
        Assert.Equal(@"PC\anna", rig.Vm.TargetUserName);
        Assert.True(rig.Vm.InstallCommand.CanExecute(null));
    }

    [Fact]
    public async Task Install_UnexpectedException_ShownAsFailure_NotThrown()
    {
        var installer = new ThrowingInstaller();
        var vm = new InstallViewModel(installer, () => Anna, TwoVariants, _ => true, En, true, new FakeElevator(), repair: false, close: () => { });
        await vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal(InstallPhase.Failed, vm.Phase);
        Assert.Contains("NotSupportedException: boom", vm.ErrorText, StringComparison.Ordinal);
        Assert.StartsWith(En["InstallError_unexpected"][..17], vm.ErrorText, StringComparison.Ordinal);
    }

    private sealed class ThrowingInstaller : IInstaller
    {
        public Task<InstallResult> InstallAsync(InstallOptions o, IProgress<InstallProgress> progress, CancellationToken ct) =>
            throw new NotSupportedException("boom");

        public Task<InstallResult> ContinueAsync(IProgress<InstallProgress> progress, CancellationToken ct) =>
            throw new NotSupportedException("boom");

        public Task<IReadOnlyList<ConflictInfo>> StopConflictAsync(string conflictId, CancellationToken ct) =>
            throw new NotSupportedException("boom");
    }

    [Fact]
    public void Install_NoInteractiveUser_Disabled()
    {
        var rig = new Rig(noUser: true);
        Assert.False(rig.Vm.InstallCommand.CanExecute(null));
        Assert.Equal(En["NoUser"], rig.Vm.ErrorText);
    }

    [Fact]
    public void Install_NoDiscord_Disabled()
    {
        var rig = new Rig(locate: _ => []);
        Assert.True(rig.Vm.NoDiscordFound);
        Assert.False(rig.Vm.InstallCommand.CanExecute(null));
    }

    [Fact]
    public void Install_NoVariantChecked_Disabled()
    {
        var rig = new Rig();
        foreach (var v in rig.Vm.Variants)
            v.IsChecked = false;
        Assert.False(rig.Vm.InstallCommand.CanExecute(null));
    }

    [Fact]
    public async Task Install_PassesOptions_AndShowsDone()
    {
        var rig = new Rig();
        rig.Vm.Variants[1].IsChecked = false;
        rig.Vm.AddDefenderExclusion = false;
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        var o = Assert.Single(rig.Installer.Calls);
        Assert.Equal([DiscordVariant.Stable], o.Variants);
        Assert.False(o.AddDefenderExclusion);
        Assert.False(o.CloseDiscordConfirmed);
        Assert.Equal(InstallPhase.Done, rig.Vm.Phase);
        Assert.Contains("general (ALT2)", rig.Vm.ResultText);
        Assert.True(rig.Vm.Steps.Single(s => s.Step == InstallStep.CreateFolder).State == StepState.Done);
    }

    [Fact]
    public async Task DiscordRunning_AsksThenRetriesConfirmed()
    {
        var rig = new Rig();
        rig.Installer.Results.Enqueue(new InstallResult(false, [], null, [], InstallErrors.DiscordRunning));
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal([En["ConfirmCloseDiscord"]], rig.Asked);
        Assert.Equal(2, rig.Installer.Calls.Count);
        Assert.True(rig.Installer.Calls[1].CloseDiscordConfirmed);
        Assert.Equal(InstallPhase.Done, rig.Vm.Phase);
    }

    [Fact]
    public async Task DiscordRunning_Declined_BackToOptions()
    {
        var rig = new Rig { Answer = false };
        rig.Installer.Results.Enqueue(new InstallResult(false, [], null, [], InstallErrors.DiscordRunning));
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        Assert.Single(rig.Installer.Calls);
        Assert.Equal(InstallPhase.Options, rig.Vm.Phase);
    }

    [Fact]
    public async Task Conflicts_StopThenContinue()
    {
        var rig = new Rig();
        var c = new ConflictInfo("service:GoodbyeDPI", "service", "GoodbyeDPI");
        rig.Installer.Results.Enqueue(new InstallResult(false, [c], null, [], InstallErrors.Conflicts));
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal(InstallPhase.Paused, rig.Vm.Phase);
        Assert.Equal([c], rig.Vm.Conflicts);

        await rig.Vm.StopConflictCommand.ExecuteAsync(c.Id);
        Assert.Equal([c.Id], rig.Installer.Stopped);
        Assert.Empty(rig.Vm.Conflicts);
        await rig.Vm.ContinueCommand.ExecuteAsync(null);
        Assert.Equal(1, rig.Installer.Continues);
        Assert.Equal(InstallPhase.Done, rig.Vm.Phase);
    }

    [Fact]
    public async Task Warnings_AreLocalized()
    {
        var rig = new Rig();
        rig.Installer.Results.Enqueue(FakeInstaller.Success("x", InstallWarnings.DefenderUnavailable, "foreign:C:\\a\\index.js", "vencord:stable"));
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal(3, rig.Vm.Warnings.Count);
        Assert.Contains(rig.Vm.Warnings, w => w.Contains(@"C:\ProgramData\Tunnel\zapret", StringComparison.OrdinalIgnoreCase) || w == En["Warn_defenderUnavailable"]);
        Assert.Contains(rig.Vm.Warnings, w => w.Contains(@"C:\a\index.js", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Vm.Warnings, w => w.StartsWith("vencord:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Error_IsLocalized()
    {
        var rig = new Rig();
        rig.Installer.Results.Enqueue(new InstallResult(false, [], null, [], InstallErrors.FolderAcl));
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal(InstallPhase.Failed, rig.Vm.Phase);
        Assert.Equal(En["InstallError_folderAcl"], rig.Vm.ErrorText);
        Assert.Null(rig.Vm.ErrorDetail);
    }

    [Fact]
    public async Task Error_DetailShownUnderTheMessage_ClearedOnBack()
    {
        var rig = new Rig();
        rig.Installer.Results.Enqueue(new InstallResult(false, [], null, [], InstallErrors.Service, "Win32Exception: CreateService failed: Access is denied."));
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal(En["InstallError_service"], rig.Vm.ErrorText);
        Assert.Equal("Win32Exception: CreateService failed: Access is denied.", rig.Vm.ErrorDetail);
        rig.Vm.BackCommand.Execute(null);
        Assert.Null(rig.Vm.ErrorDetail);
    }

    [Fact]
    public async Task ZapretDownloadError_TryAgainRetriesAtOnce()
    {
        var rig = new Rig(pickZip: () => null);
        rig.Installer.Results.Enqueue(new InstallResult(false, [], null, [], InstallErrors.ZapretDownload, "IOException: GET https://github.com/... failed"));
        await rig.Vm.InstallCommand.ExecuteAsync(null);

        Assert.Equal(InstallPhase.Failed, rig.Vm.Phase);
        Assert.Equal(En["InstallError_zapretDownload"], rig.Vm.ErrorText);
        Assert.True(rig.Vm.ShowZapretActions);
        Assert.False(rig.Vm.ShowBack);
        Assert.True(rig.Vm.RetryCommand.CanExecute(null));
        Assert.True(rig.Vm.PickZipCommand.CanExecute(null));

        await rig.Vm.RetryCommand.ExecuteAsync(null);

        Assert.Equal(2, rig.Installer.Calls.Count);
        Assert.Null(rig.Installer.Calls[1].ZapretZipPath);
        Assert.Equal(rig.Installer.Calls[0].Variants, rig.Installer.Calls[1].Variants);
        Assert.Equal(InstallPhase.Done, rig.Vm.Phase);
        Assert.False(rig.Vm.ShowZapretActions);
    }

    [Fact]
    public async Task ZapretHashError_PickZip_InstallsWithThatFile_CancelDoesNothing()
    {
        string? answer = null;
        var rig = new Rig(pickZip: () => answer);
        rig.Installer.Results.Enqueue(new InstallResult(false, [], null, [], InstallErrors.ZapretHash));
        await rig.Vm.InstallCommand.ExecuteAsync(null);

        await rig.Vm.PickZipCommand.ExecuteAsync(null);   // dialog cancelled
        Assert.Single(rig.Installer.Calls);
        Assert.Equal(InstallPhase.Failed, rig.Vm.Phase);

        answer = @"C:\Users\anna\Downloads\zapret-discord-youtube-1.10.4.zip";
        await rig.Vm.PickZipCommand.ExecuteAsync(null);
        Assert.Equal(answer, rig.Installer.Calls[1].ZapretZipPath);
        Assert.Equal(InstallPhase.Done, rig.Vm.Phase);
    }

    [Fact]
    public async Task OtherErrors_KeepTheBackButton_NoZapretActions()
    {
        var rig = new Rig(pickZip: () => "x.zip");
        rig.Installer.Results.Enqueue(new InstallResult(false, [], null, [], InstallErrors.Service));
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        Assert.True(rig.Vm.ShowBack);
        Assert.False(rig.Vm.ShowZapretActions);
        Assert.False(rig.Vm.RetryCommand.CanExecute(null));
        Assert.False(rig.Vm.PickZipCommand.CanExecute(null));
    }

    [Fact]
    public async Task DownloadProgress_ShownInMegabytes()
    {
        var installer = new DownloadingInstaller();
        var vm = new InstallViewModel(installer, () => Anna, TwoVariants, _ => true, En, true, new FakeElevator(), repair: false, close: () => { });
        await vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal(En.Format("DownloadProgress", ("done", (5.0).ToString("0.0", CultureInfo.CurrentCulture)),
            ("total", (10.0).ToString("0.0", CultureInfo.CurrentCulture))), vm.DownloadText);
        Assert.Equal(StepState.Done, vm.Steps.Single(s => s.Step == InstallStep.DownloadZapret).State);
    }

    private sealed class DownloadingInstaller : IInstaller
    {
        public Task<InstallResult> InstallAsync(InstallOptions o, IProgress<InstallProgress> progress, CancellationToken ct)
        {
            progress.Report(new InstallProgress(InstallStep.DownloadZapret, null, null));
            progress.Report(new InstallProgress(InstallStep.DownloadZapret, null, null, new Tunnel.Core.Updates.DownloadProgress(5_000_000, 10_000_000)));
            return Task.FromResult(FakeInstaller.Success());
        }

        public Task<InstallResult> ContinueAsync(IProgress<InstallProgress> progress, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<ConflictInfo>> StopConflictAsync(string conflictId, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Unelevated_Landing_RelaunchesWithInstall()
    {
        var rig = new Rig(elevated: false);
        Assert.Equal(InstallPhase.Landing, rig.Vm.Phase);
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal(["--install"], rig.Elevator.Verbs);
        Assert.Empty(rig.Installer.Calls);
        Assert.Equal(1, rig.Closed);
    }

    [Fact]
    public async Task Unelevated_Cancelled_StaysWithoutError()
    {
        var rig = new Rig(elevated: false);
        rig.Elevator.Accept = false;
        await rig.Vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal(0, rig.Closed);
        Assert.Null(rig.Vm.ErrorText);
        Assert.Equal(InstallPhase.Landing, rig.Vm.Phase);
    }

    [Fact]
    public void Strings_SameKeys()
    {
        var ru = Strings.For(CultureInfo.GetCultureInfo("ru-RU"));
        Assert.Equal(En.Keys.Order(), ru.Keys.Order());
        Assert.All(ru.Keys, k => Assert.False(string.IsNullOrWhiteSpace(ru[k]), k));
        Assert.Equal("ru", ru.Language);
        Assert.Equal("en", Strings.For(CultureInfo.GetCultureInfo("de-DE")).Language);
        Assert.Equal("ru", Strings.For(CultureInfo.GetCultureInfo("ru")).Language);
    }

    [Fact]
    public void Strings_EveryErrorAndWarningCodeHasText()
    {
        foreach (var code in typeof(InstallErrors).GetFields().Select(f => (string)f.GetValue(null)!))
            Assert.True(En.Has("InstallError_" + code.TrimEnd(':')), code);   // "unexpected:" is a prefix, its text takes the detail
        foreach (var code in ErrorCodes.All)
            Assert.True(En.Has("Err_" + code), code);
        foreach (var reason in Enum.GetValues<StatusReason>())
            Assert.True(En.Has("Reason_" + System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(reason.ToString())), reason.ToString());
        foreach (var step in Enum.GetValues<InstallStep>())
            Assert.True(En.Has("Step_" + step), step.ToString());
    }

    [Theory]
    [InlineData(new string[0], false, false, StartupPage.Install, null)]
    [InlineData(new string[0], false, true, StartupPage.Control, null)]
    [InlineData(new[] { "--install" }, false, false, StartupPage.RelaunchElevated, "--install")]
    [InlineData(new[] { "--repair" }, false, true, StartupPage.RelaunchElevated, "--repair")]
    [InlineData(new[] { "--uninstall" }, false, true, StartupPage.RelaunchElevated, "--uninstall")]
    [InlineData(new[] { "--install" }, true, false, StartupPage.Install, null)]
    [InlineData(new[] { "--repair" }, true, true, StartupPage.Repair, null)]
    [InlineData(new[] { "--uninstall" }, true, true, StartupPage.Uninstall, null)]
    [InlineData(new string[0], true, true, StartupPage.Control, null)]
    [InlineData(new string[0], true, false, StartupPage.Install, null)]
    [InlineData(new[] { "--bogus" }, false, true, StartupPage.Control, null)]
    [InlineData(new[] { "--uninstall", "--install" }, true, true, StartupPage.Control, null)]
    [InlineData(new[] { "--UNINSTALL" }, true, true, StartupPage.Control, null)]
    public void StartupPlan_Decide(string[] args, bool elevated, bool exists, StartupPage page, string? verb)
    {
        var d = StartupPlan.Decide(args, elevated, exists);
        Assert.Equal(page, d.Page);
        Assert.Equal(verb, d.Verb);
    }

    [Fact]
    public void Elevator_RejectsUnknownVerb()
    {
        var e = new Elevator(_ => throw new InvalidOperationException("must not start"));
        Assert.Throws<ArgumentException>(() => e.Relaunch("--something"));
        Assert.Throws<ArgumentException>(() => e.Relaunch("--install --uninstall"));
    }

    [Fact]
    public void Elevator_RunasWithSingleVerb_CancelIsFalse()
    {
        System.Diagnostics.ProcessStartInfo? seen = null;
        var ok = new Elevator(psi => { seen = psi; return true; }, @"C:\x\Tunnel.exe").Relaunch("--repair");
        Assert.True(ok);
        Assert.Equal("runas", seen!.Verb);
        Assert.True(seen.UseShellExecute);
        Assert.Equal(@"C:\x\Tunnel.exe", seen.FileName);
        Assert.Equal("--repair", seen.Arguments);

        var cancelled = new Elevator(_ => throw new System.ComponentModel.Win32Exception(1223), @"C:\x\Tunnel.exe").Relaunch("--install");
        Assert.False(cancelled);
    }
}
