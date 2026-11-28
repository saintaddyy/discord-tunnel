using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Tunnel.Platform.Pipes;

namespace Tunnel.Platform.Tests.Pipes;

public class PipeAclTests
{
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;

    private static List<PipeAccessRule> Rules() =>
        PipeAcl.Create([Me]).GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();

    [Fact]
    public void Acl_DeniesNetwork_NoEveryone()
    {
        var rules = Rules();
        Assert.Contains(rules, r => r.IdentityReference.Value == "S-1-5-2" && r.AccessControlType == AccessControlType.Deny
            && r.PipeAccessRights.HasFlag(PipeAccessRights.FullControl));
        Assert.DoesNotContain(rules, r => r.IdentityReference.Value is "S-1-1-0" or "S-1-5-32-545" or "S-1-5-11");
        Assert.Contains(rules, r => r.IdentityReference.Value == "S-1-5-18" && r.AccessControlType == AccessControlType.Allow);
    }

    [Fact]
    public void SystemAndAdmins_FullControl()
    {
        var rules = Rules();
        foreach (var sid in new[] { "S-1-5-18", "S-1-5-32-544" })
            Assert.Contains(rules, r => r.IdentityReference.Value == sid && r.AccessControlType == AccessControlType.Allow
                && r.PipeAccessRights.HasFlag(PipeAccessRights.FullControl));
    }

    [Fact]
    public void User_ReadWriteWithoutCreateInstance()
    {
        var mine = Assert.Single(Rules(), r => r.IdentityReference.Value == Me.Value);
        Assert.Equal(AccessControlType.Allow, mine.AccessControlType);
        Assert.True(mine.PipeAccessRights.HasFlag(PipeAccessRights.ReadWrite));
        Assert.False(mine.PipeAccessRights.HasFlag(PipeAccessRights.CreateNewInstance));
        Assert.False(mine.PipeAccessRights.HasFlag(PipeAccessRights.ChangePermissions));
        Assert.False(mine.PipeAccessRights.HasFlag(PipeAccessRights.TakeOwnership));
    }

    [Fact]
    public void OnlyTheExpectedSids()
    {
        var sids = Rules().Select(r => r.IdentityReference.Value).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "S-1-5-18", "S-1-5-2", "S-1-5-32-544", Me.Value }.Order(StringComparer.Ordinal), sids);
    }

    [Fact]
    public void NoUsers_StillSystemAdminsAndDeny()
    {
        var sids = PipeAcl.Create([]).GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>()
            .Select(r => r.IdentityReference.Value).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(["S-1-5-18", "S-1-5-2", "S-1-5-32-544"], sids);
    }
}
