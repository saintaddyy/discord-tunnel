using Tunnel.Core.Strategies;

namespace Tunnel.Core.Tests.Strategies;

public class BatLexingTests
{
    [Fact] public void Join_CaretContinuation() =>
        Assert.Equal(["a b c", "d"], BatLineJoiner.Join("a ^\r\nb ^\r\nc\r\nd"));

    [Fact] public void Join_SkipsOneEmptyLineAfterCaret_Zapret2Layout() =>
        Assert.Equal(["a b c d", "e"], BatLineJoiner.Join("a ^\n\nb ^\nc ^\n\nd\ne"));

    [Fact] public void Join_TwoEmptyLinesAfterCaret_EndCommand() =>
        Assert.Equal("a", BatLineJoiner.Join("a ^\n\n\nb")[0]);

    [Fact] public void Join_WhitespaceLineAfterCaret_EndsCommand() =>
        Assert.Equal("a", BatLineJoiner.Join("a ^\n  \nb")[0]);

    [Fact] public void Join_CaretOnLastLine_Dropped() =>
        Assert.Equal(["a"], BatLineJoiner.Join("a ^"));

    [Fact] public void Tokenize_CaretEscapesNextChar() =>
        Assert.Equal(["--dpi-desync-fake-tls=!", "--x"], BatTokenizer.Tokenize("--dpi-desync-fake-tls=^! --x").Select(t => t.Text));

    [Fact] public void Tokenize_CaretInsideQuotes_IsLiteral() =>
        Assert.Equal(["a^b"], BatTokenizer.Tokenize("\"a^b\"").Select(t => t.Text));

    [Fact] public void Tokenize_EscapedOperator_IsLiteral() =>
        Assert.Equal(["a&b"], BatTokenizer.Tokenize("a^&b").Select(t => t.Text));

    [Fact] public void Tokenize_QuoteInMiddle_LuaInit() =>
        Assert.Equal(["--lua-init=@%LUA%blobs.lua", "--name=Discord Voice"], BatTokenizer.Tokenize("--lua-init=@\"%LUA%blobs.lua\" --name=\"Discord Voice\"").Select(t => t.Text));

    [Fact] public void Tokenize_StartedQuoted_Flag()
    {
        var t = BatTokenizer.Tokenize("start \"zapret: x\" /min");
        Assert.Equal([false, true, false], t.Select(x => x.StartedQuoted));
        Assert.Equal("zapret: x", t[1].Text);
    }

    [Theory, InlineData("--a & calc.exe"), InlineData("--a | b"), InlineData("--a > x"), InlineData("--a < x")]
    public void Tokenize_ShellOperator_Throws(string line) => Assert.Throws<StrategyParseException>(() => BatTokenizer.Tokenize(line));

    [Fact] public void Tokenize_QuotedOperator_IsLiteral() =>
        Assert.Equal(["a & b"], BatTokenizer.Tokenize("\"a & b\"").Select(t => t.Text));

    [Fact] public void Read_DelayedExpansion_Throws() =>
        Assert.Contains("delayed", Assert.Throws<StrategyParseException>(() => StrategyCommandReader.Read("setlocal EnableDelayedExpansion\r\nstart \"z\" /min \"%BIN%winws.exe\" --a")).Message);

    [Fact] public void Tokenize_QuotesInsideToken() =>
        Assert.Equal(["--hostlist=%LISTS%list general.txt", "--new"],
            BatTokenizer.Tokenize("--hostlist=\"%LISTS%list general.txt\"  --new").Select(t => t.Text));

    [Fact] public void Tokenize_Unbalanced_Throws() => Assert.Throws<StrategyParseException>(() => BatTokenizer.Tokenize("\"abc"));

    [Fact] public void Find_SecondStart_Throws() =>
        Assert.Contains("second start", Assert.Throws<StrategyParseException>(() =>
            StartLineLocator.Find(["start \"z\" /min \"%BIN%winws.exe\" --a", "start \"\" notepad.exe"])).Message);

    [Fact] public void Find_NoStart_Throws() =>
        Assert.Contains("no start line", Assert.Throws<StrategyParseException>(() =>
            StartLineLocator.Find(["@echo off", "start \"\" notepad.exe"])).Message);

    [Fact] public void Find_AtPrefixAndCase() =>
        Assert.Equal("  @START \"z\" winws.exe",StartLineLocator.Find(["echo start winws", "  @START \"z\" winws.exe"]));

    [Fact] public void Read_SkipsTitleAndSwitches()
    {
        var c = StrategyCommandReader.Read("set \"BIN=%~dp0bin\\\"\r\nstart \"zapret: %~n0\" /min \"%BIN%winws.exe\" --wf-tcp=80,443 ^\r\n--new\r\n");
        Assert.Equal("%BIN%winws.exe", c.ExeToken);
        Assert.Equal(["--wf-tcp=80,443", "--new"], c.Args);
        Assert.Equal("%~dp0bin\\", c.SetVariables["BIN"]);
    }

    [Fact] public void Read_UnquotedTitle_Throws() =>
        Assert.Throws<StrategyParseException>(() => StrategyCommandReader.Read("start /min \"%BIN%winws.exe\" --a"));
}
