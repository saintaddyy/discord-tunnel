using System.Globalization;
using Tunnel.App.Install;
using Tunnel.App.Tests.Fakes;
using Tunnel.App.ViewModels;

namespace Tunnel.App.Tests.ViewModels;

public class UninstallViewModelTests
{
    private static readonly Strings En = Strings.For(CultureInfo.GetCultureInfo("en-US"));

    [Fact]
    public async Task NothingHappens_UntilConfirmed()
    {
        var u = new FakeUninstaller();
        var vm = new UninstallViewModel(u, En, () => { });
        Assert.Equal(UninstallPhase.Confirm, vm.Phase);
        Assert.Equal(0, u.Calls);
        await vm.UninstallCommand.ExecuteAsync(null);
        Assert.Equal(1, u.Calls);
        Assert.Equal(UninstallPhase.Done, vm.Phase);
        Assert.Equal(En["UninstallDone"], vm.ResultText);
    }

    [Fact]
    public async Task Cancel_ClosesWithoutUninstalling()
    {
        var u = new FakeUninstaller();
        var closed = 0;
        var vm = new UninstallViewModel(u, En, () => closed++);
        vm.CancelCommand.Execute(null);
        Assert.Equal(1, closed);
        Assert.Equal(0, u.Calls);
    }

    [Fact]
    public async Task UnexpectedException_IsShown_NotThrown()
    {
        var vm = new UninstallViewModel(new ThrowingUninstaller(), En, () => { });
        await vm.UninstallCommand.ExecuteAsync(null);
        Assert.Equal(UninstallPhase.Done, vm.Phase);
        Assert.Equal(En["UninstallStopped"], vm.ResultText);
        Assert.Contains(vm.Problems, p => p.Contains("boom", StringComparison.Ordinal));
        Assert.True(vm.HasProblems);
    }

    private sealed class ThrowingUninstaller : IUninstaller
    {
        public Task<UninstallResult> UninstallAsync(CancellationToken ct) => Task.FromException<UninstallResult>(new NotSupportedException("boom"));
    }

    [Fact]
    public async Task FailedSteps_AndReboot_AreShown()
    {
        var u = new FakeUninstaller
        {
            Result = new UninstallResult([new UninstallStepResult("defender:remove", false, "no Defender"), new UninstallStepResult("rm:root", true, null)], true),
        };
        var vm = new UninstallViewModel(u, En, () => { });
        await vm.UninstallCommand.ExecuteAsync(null);
        Assert.Equal(En["UninstallDoneReboot"], vm.ResultText);
        Assert.Contains(vm.Problems, p => p.Contains("no Defender", StringComparison.Ordinal));
    }
}
