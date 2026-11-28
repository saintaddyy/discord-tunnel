using Tunnel.Core.Strategies;

namespace Tunnel.Core.Tests.Strategies;

public class VariableExpanderTests
{
    const string Dir = @"C:\ProgramData\Tunnel\zapret\1.10.4";

    static StrategyCommand Cmd(params string[] args) => new("%BIN%winws.exe", args,
        new Dictionary<string, string> { ["BIN"] = @"%~dp0bin\", ["LISTS"] = @"%~dp0lists\" });

    static string Reason(Action a) => Assert.Throws<StrategyParseException>(a).Message;

    [Fact] public void Expands_BinAndLists()
    {
        var l = VariableExpander.ToLaunch(Cmd(), ["--hostlist=%LISTS%tunnel-discord.txt", "--dpi-desync-fake-tls=%BIN%tls.bin"], Dir);
        Assert.Equal(Dir + @"\bin\winws.exe", l.ExePath);
        Assert.Equal(Dir + @"\bin", l.WorkingDirectory);
        Assert.Equal([@"--hostlist=" + Dir + @"\lists\tunnel-discord.txt", "--dpi-desync-fake-tls=" + Dir + @"\bin\tls.bin"], l.Arguments);
    }

    [Fact] public void UnknownVariable_Throws() =>
        Assert.Contains("FOO", Reason(() => VariableExpander.ToLaunch(Cmd(), ["--x=%FOO%"], Dir)));

    [Fact] public void Traversal_Throws() =>
        Assert.Contains("outside", Reason(() => VariableExpander.ToLaunch(Cmd(), [@"--hostlist=%LISTS%..\..\..\Windows\x.txt"], Dir)));

    [Fact] public void AbsolutePath_Throws() =>
        Assert.Contains("absolute path", Reason(() => VariableExpander.ToLaunch(Cmd(), [@"--hostlist=C:\evil.txt"], Dir)));

    [Fact] public void RelativePathWithoutVariable_Throws() =>
        Assert.Throws<StrategyParseException>(() => VariableExpander.ToLaunch(Cmd(), [@"--hostlist=..\..\evil.txt"], Dir));

    [Fact] public void BlobAtPath_Checked() =>
        Assert.Equal("--blob=tls:@" + Dir + @"\bin\tls.bin", VariableExpander.ToLaunch(Cmd(), ["--blob=tls:@%BIN%tls.bin"], Dir).Arguments[0]);

    [Fact] public void LuaUnset_Throws() =>
        Assert.Contains("LUA", Reason(() => VariableExpander.ToLaunch(Cmd(), ["--lua-init=@%LUA%a.lua"], Dir)));

    [Fact] public void LuaSet_Expanded()
    {
        var cmd = new StrategyCommand("%BIN%winws2.exe", [], new Dictionary<string, string> { ["BIN"] = @"%~dp0bin\", ["LUA"] = @"%~dp0lua\" });
        var l = VariableExpander.ToLaunch(cmd, ["--lua-init=@%LUA%zapret-lib.lua", "--lua-init=zero256=string.rep(string.char(0),256)"], Dir);
        Assert.Equal(["--lua-init=@" + Dir + @"\lua\zapret-lib.lua", "--lua-init=zero256=string.rep(string.char(0),256)"], l.Arguments);
        Assert.Equal(Dir + @"\bin\winws2.exe", l.ExePath);
    }

    [Fact] public void GameFilter_ExpandsToDummyPort() =>
        Assert.Equal("--filter-tcp=443,12", VariableExpander.ToLaunch(Cmd(), ["--filter-tcp=443,%GameFilterTCP%"], Dir).Arguments[0]);

    [Fact] public void BangIsOrdinary() =>
        Assert.Equal("--dpi-desync-fake-tls=!", VariableExpander.ToLaunch(Cmd(), ["--dpi-desync-fake-tls=!"], Dir).Arguments[0]);

    [Fact] public void VariableValueOutsideVersionDir_Throws()
    {
        var cmd = new StrategyCommand("%BIN%winws.exe", [], new Dictionary<string, string> { ["BIN"] = @"%~dp0bin\", ["LISTS"] = @"%~dp0..\lists\" });
        Assert.Contains("outside", Reason(() => VariableExpander.ToLaunch(cmd, ["--hostlist=%LISTS%a.txt"], Dir)));
    }

    [Fact] public void VariableValueNotFromDp0_Throws()
    {
        var cmd = new StrategyCommand("%BIN%winws.exe", [], new Dictionary<string, string> { ["BIN"] = @"%~dp0bin\", ["LISTS"] = @"C:\lists\" });
        Assert.Throws<StrategyParseException>(() => VariableExpander.ToLaunch(cmd, ["--hostlist=%LISTS%a.txt"], Dir));
    }

    [Theory, InlineData("%BIN%..\\winws.exe"), InlineData("%BIN%sub\\winws.exe"), InlineData("%BIN%win ws.exe"), InlineData("winws.exe"), InlineData("%LISTS%winws.exe"), InlineData("%BIN%winws.bat")]
    public void BadExe_Throws(string exe) =>
        Assert.Throws<StrategyParseException>(() => VariableExpander.ToLaunch(Cmd() with { ExeToken = exe }, [], Dir));

    [Fact] public void FolderVariableInMiddle_Throws() =>
        Assert.Contains("unrecognised path argument", Reason(() => VariableExpander.ToLaunch(Cmd(), ["--x=a%LISTS%b.txt"], Dir)));

    [Fact] public void FolderVariableWithoutEquals_Throws() =>
        Assert.Contains("unrecognised path argument", Reason(() => VariableExpander.ToLaunch(Cmd(), ["%LISTS%b.txt"], Dir)));

    [Fact] public void PathGuard_PrefixSibling_Throws() =>
        Assert.Throws<StrategyParseException>(() => PathGuard.EnsureInside(Dir + @"-evil\x.txt", Dir));

    [Fact] public void PathGuard_Inside_Ok() => PathGuard.EnsureInside(Dir + @"\lists\x.txt", Dir + "\\");
}
