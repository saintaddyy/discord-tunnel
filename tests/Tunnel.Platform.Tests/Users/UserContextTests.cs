using System.Security.Principal;
using Tunnel.Core.Abstractions;
using Tunnel.Platform.Users;

namespace Tunnel.Platform.Tests.Users;

/// <summary>Needs an interactive desktop session (explorer.exe running); part of the default run on the dev PC.</summary>
[Trait("Category", "Desktop")]
public sealed class UserContextTests
{
    private static string CurrentSid => WindowsIdentity.GetCurrent().User!.Value;

    [Fact]
    public void ActiveConsoleUser_IsCurrentUser()
    {
        var u = InteractiveUser.GetActiveConsoleUser();
        Assert.NotNull(u);
        Assert.Equal(CurrentSid, u.Sid);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), u.LocalAppData);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), u.Desktop);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), u.RoamingAppData);
        Assert.Equal(WindowsIdentity.GetCurrent().Name, u.UserName, ignoreCase: true);
    }

    /// <summary>What the installer uses: the user of the caller's own session (also right over Remote Desktop).</summary>
    [Fact]
    public void SessionUser_IsCurrentUser()
    {
        var u = InteractiveUser.GetSessionUser();
        Assert.NotNull(u);
        Assert.Equal(CurrentSid, u.Sid);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), u.LocalAppData);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), u.Desktop);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), u.RoamingAppData);
    }

    [Fact]
    public void RunAs_CurrentUser_ImpersonatesThatSid()
    {
        var impersonated = new UserContext().RunAs(CurrentSid, () => WindowsIdentity.GetCurrent(true)?.User?.Value);
        Assert.Equal(CurrentSid, impersonated);   // non-null: the action really ran under an impersonation token
        Assert.Null(WindowsIdentity.GetCurrent(true));   // impersonation ended
    }

    [Fact]
    public void RunAs_UnknownSid_Throws() =>
        Assert.Throws<UserNotLoggedOnException>(() => new UserContext().RunAs("S-1-5-21-1-2-3-99999", () => 0));

    [Fact]
    public void RunAs_ActionException_Propagates() =>
        Assert.Throws<InvalidOperationException>(() => new UserContext().RunAs<int>(CurrentSid, () => throw new InvalidOperationException()));
}
