using System.Diagnostics;
using System.Text;
using Tunnel.Core.Injection;

namespace Tunnel.Core.Tests.Injection;

public sealed class IndexJsPatcherTests
{
    private const string Stock = "module.exports = require('./core.asar');";
    private const string CyrLoader = @"C:\Users\Андрей\L\Tunnel\mod\loader.js";

    private static byte[] U(string s) => new UTF8Encoding(false).GetBytes(s);

    [Fact]
    public void PatchLine_Format() =>
        Assert.Equal("try { require(\"C:\\\\U\\\\loader.js\"); } catch (e) {} // tunnel", IndexJsPatcher.PatchLine(@"C:\U\loader.js"));

    [Fact]
    public void PatchLine_EscapesCyrillicPath()
    {
        var line = IndexJsPatcher.PatchLine(@"C:\Users\Андрей\AppData\Local\Tunnel\mod\loader.js");
        Assert.True(line.All(c => c < 128));
        Assert.Contains(@"\u0410", line);   // 'А'
    }

    [Theory]
    [InlineData(Stock)]
    [InlineData(Stock + "\n")]
    [InlineData(Stock + "\r\n")]
    [InlineData("\uFEFF" + Stock)]
    [InlineData("\uFEFF" + Stock + "\r\n")]
    public void Patch_UnpatchIsByteIdentical(string original)
    {
        var bytes = U(original);
        Assert.Equal(PatchState.Stock, IndexJsPatcher.Classify(bytes, CyrLoader));
        var patched = IndexJsPatcher.Patch(bytes, CyrLoader);
        Assert.Equal(PatchState.PatchedCurrent, IndexJsPatcher.Classify(patched, CyrLoader));
        Assert.Equal(bytes, IndexJsPatcher.Unpatch(patched));
    }

    [Fact]
    public void Patch_KeepsBomFirst()
    {
        var patched = IndexJsPatcher.Patch(U("\uFEFF" + Stock), "x");
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, patched.Take(3).ToArray());
        Assert.Equal("try { require(\"x\"); } catch (e) {} // tunnel\n" + Stock, Encoding.UTF8.GetString(patched, 3, patched.Length - 3));
    }

    [Fact]
    public void Patch_Twice_Idempotent()
    {
        var once = IndexJsPatcher.Patch(U(Stock + "\n"), CyrLoader);
        var twice = IndexJsPatcher.Patch(once, CyrLoader);
        Assert.Equal(once, twice);
    }

    [Fact]
    public void OtherPath_ClassifiedAndReplaced()
    {
        const string a = @"C:\Users\A\AppData\Local\Tunnel\mod\loader.js";
        const string b = @"C:\Users\B\AppData\Local\Tunnel\mod\loader.js";
        var patchedA = IndexJsPatcher.Patch(U(Stock), a);
        Assert.Equal(PatchState.PatchedOther, IndexJsPatcher.Classify(patchedA, b));
        var patchedB = IndexJsPatcher.Patch(patchedA, b);
        var text = Encoding.UTF8.GetString(patchedB);
        Assert.DoesNotContain(@"Users\\A", text);
        Assert.Equal(2, text.Split(@"Users\\B").Length);
        Assert.Equal(PatchState.PatchedCurrent, IndexJsPatcher.Classify(patchedB, b));
        Assert.Equal(U(Stock), IndexJsPatcher.Unpatch(patchedB));
    }

    [Theory]
    [InlineData("require('C:/bd/betterdiscord.asar');\nmodule.exports = require('./core.asar');")]
    [InlineData("module.exports = require('./core2.asar');")]
    [InlineData("")]
    [InlineData("try { require(\"x\"); } catch (e) {} // tunnel\nrequire('bd');\nmodule.exports = require('./core.asar');")]
    [InlineData("try { require(\"x\"); } catch (e) {} // tunnel")]
    public void Foreign_NotPatched(string text)
    {
        Assert.Equal(PatchState.Foreign, IndexJsPatcher.Classify(U(text), "x"));
        Assert.Throws<InvalidOperationException>(() => IndexJsPatcher.Patch(U(text), "x"));
    }

    [Fact]
    public void Foreign_InvalidUtf8() =>
        Assert.Equal(PatchState.Foreign, IndexJsPatcher.Classify([0xFF, 0xFE, 0x41], "x"));

    [Fact]
    public void Unpatch_Foreign_Unchanged()
    {
        var foreign = U("require('C:/bd/betterdiscord.asar');\nmodule.exports = require('./core.asar');");
        Assert.Equal(foreign, IndexJsPatcher.Unpatch(foreign));
        var stock = U(Stock);
        Assert.Equal(stock, IndexJsPatcher.Unpatch(stock));
    }

    [NodeFact]
    public void PatchLine_RunsInNode_WhenLoaderMissing()
    {
        var dir = Directory.CreateTempSubdirectory("tunnel-node-").FullName;
        try
        {
            var missing = Path.Combine(dir, "Андрей", "Tunnel", "mod", "loader.js");
            var (code, stderr) = RunNode(dir, IndexJsPatcher.PatchLine(missing));
            Assert.Equal("", stderr);
            Assert.Equal(0, code);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [NodeFact]
    public void PatchLine_RunsInNode_WhenLoaderThrows()
    {
        var dir = Directory.CreateTempSubdirectory("tunnel-node-").FullName;
        try
        {
            var loaderDir = Directory.CreateDirectory(Path.Combine(dir, "Андрей", "mod")).FullName;
            var loader = Path.Combine(loaderDir, "loader.js");
            File.WriteAllText(loader, "throw new Error(\"x\");\n");
            var (code, stderr) = RunNode(dir, IndexJsPatcher.PatchLine(loader));
            Assert.Equal("", stderr);
            Assert.Equal(0, code);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [NodeFact]
    public void PatchLine_RunsInNode_LoadsExistingLoader()
    {
        var dir = Directory.CreateTempSubdirectory("tunnel-node-").FullName;
        try
        {
            var loaderDir = Directory.CreateDirectory(Path.Combine(dir, "Андрей", "mod")).FullName;
            var loader = Path.Combine(loaderDir, "loader.js");
            File.WriteAllText(loader, "process.stderr.write(\"loaded\");\n");
            var (code, stderr) = RunNode(dir, IndexJsPatcher.PatchLine(loader));
            Assert.Equal("loaded", stderr);
            Assert.Equal(0, code);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static (int Code, string Stderr) RunNode(string dir, string line)
    {
        var file = Path.Combine(dir, "index.js");
        File.WriteAllText(file, line + "\nmodule.exports = 1;\n", new UTF8Encoding(false));
        var psi = new ProcessStartInfo(NodeFactAttribute.NodePath!, [file])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        var stderrTask = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(30_000), "node did not exit");
        return (p.ExitCode, stderrTask.Result);
    }
}

/// <summary>Skips the test with a clear message when <c>node</c> is not on PATH.</summary>
public sealed class NodeFactAttribute : FactAttribute
{
    public static readonly string? NodePath = FindNode();

    public NodeFactAttribute()
    {
        if (NodePath is null)
            Skip = "node is not on PATH; the Node-side patch-line check cannot run";
    }

    private static string? FindNode()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), OperatingSystem.IsWindows() ? "node.exe" : "node");
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}
