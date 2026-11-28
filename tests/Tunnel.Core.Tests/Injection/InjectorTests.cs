using System.Text;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Injection;

namespace Tunnel.Core.Tests.Injection;

public sealed class InjectorTests : IDisposable
{
    private readonly FakeDiscordTree tree = new();

    public void Dispose() => tree.Dispose();

    private PatchState State(string file) => IndexJsPatcher.Classify(File.ReadAllBytes(file), tree.LoaderPath);

    [Fact]
    public void FolderName_PerVariant()
    {
        Assert.Equal("Discord", DiscordLocator.FolderName(DiscordVariant.Stable));
        Assert.Equal("DiscordPTB", DiscordLocator.FolderName(DiscordVariant.Ptb));
        Assert.Equal("DiscordCanary", DiscordLocator.FolderName(DiscordVariant.Canary));
    }

    [Fact]
    public void Find_Empty_WhenNoDiscord() => Assert.Empty(DiscordLocator.Find(tree.LocalAppData));

    [Fact]
    public void Find_ThreeVariants_LatestVersion()
    {
        tree.AddCore("Discord", "1.0.9270", 1);
        tree.AddCore("Discord", "1.0.928", 1);
        tree.AddCore("DiscordPTB", "1.0.1100", 2);
        tree.AddCore("DiscordCanary", "1.0.500", 3);
        Directory.CreateDirectory(Path.Combine(tree.LocalAppData, "Discord", "app-notaversion"));
        Directory.CreateDirectory(Path.Combine(tree.LocalAppData, "Discord", "packages"));

        var found = DiscordLocator.Find(tree.LocalAppData);

        Assert.Equal([DiscordVariant.Stable, DiscordVariant.Ptb, DiscordVariant.Canary], found.Select(i => i.Variant));
        var stable = found[0];
        Assert.Equal(Path.Combine(tree.LocalAppData, "Discord"), stable.Root);
        Assert.Equal("1.0.9270", stable.LatestAppVersion);
        Assert.Equal(2, stable.IndexFiles.Count);
        Assert.False(stable.VencordDetected);
        Assert.Equal("1.0.1100", found[1].LatestAppVersion);
    }

    [Fact]
    public void Find_RootWithoutAppFolders_HasNoVersion()
    {
        Directory.CreateDirectory(Path.Combine(tree.LocalAppData, "DiscordPTB"));
        var only = Assert.Single(DiscordLocator.Find(tree.LocalAppData));
        Assert.Null(only.LatestAppVersion);
        Assert.Empty(only.IndexFiles);
    }

    [Fact]
    public void PatchAll_OnlyRegisteredVariants()
    {
        var stable = tree.AddCore("Discord", "1.0.9270", 1);
        var ptb = tree.AddCore("DiscordPTB", "1.0.1100", 1);

        var report = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable]);

        Assert.Equal(PatchState.PatchedCurrent, State(stable));
        Assert.Equal(FakeDiscordTree.StockBytes, File.ReadAllBytes(ptb));
        var r = Assert.Single(report.Files);
        Assert.Equal(stable, r.Path);
        Assert.Equal(FileOutcome.Patched, r.Outcome);
        Assert.Empty(report.Warnings);
    }

    [Fact]
    public void PatchAll_AllCoreModules()
    {
        var c1 = tree.AddCore("Discord", "1.0.9270", 1);
        var c2 = tree.AddCore("Discord", "1.0.9270", 2);
        var old = tree.AddCore("Discord", "1.0.9269", 1);

        var report = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable]);

        Assert.All(new[] { c1, c2, old }, f => Assert.Equal(PatchState.PatchedCurrent, State(f)));
        Assert.Equal(3, report.Files.Count(f => f.Outcome == FileOutcome.Patched));

        var again = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable]);
        Assert.All(again.Files, f => Assert.Equal(FileOutcome.AlreadyPatched, f.Outcome));
    }

    [Fact]
    public void PatchAll_LeftoverTempFile_IsReplaced_NothingLeft()
    {
        var file = tree.AddCore("Discord", "1.0.9270", 1);
        var tmp = file + Injector.TempSuffix;
        File.WriteAllText(tmp, "left over by an interrupted run");

        var report = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable]);

        Assert.Equal(FileOutcome.Patched, Assert.Single(report.Files).Outcome);
        Assert.Equal(PatchState.PatchedCurrent, State(file));
        Assert.False(File.Exists(tmp));
    }

    /// <summary>The temp name is never opened as an existing object: something that cannot be removed there → error, index.js untouched.</summary>
    [Fact]
    public void PatchAll_TempNameTaken_ErrorAndIndexUntouched()
    {
        var file = tree.AddCore("Discord", "1.0.9270", 1);
        Directory.CreateDirectory(file + Injector.TempSuffix);

        var report = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable]);

        Assert.Equal(FileOutcome.Error, Assert.Single(report.Files).Outcome);
        Assert.Equal(FakeDiscordTree.StockBytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void PatchAll_OtherLoaderPath_Replaced()
    {
        var file = tree.AddCore("Discord", "1.0.9270", 1);
        File.WriteAllBytes(file, IndexJsPatcher.Patch(FakeDiscordTree.StockBytes, @"C:\Users\Other\AppData\Local\Tunnel\mod\loader.js"));

        var report = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable]);

        Assert.Equal(FileOutcome.Patched, Assert.Single(report.Files).Outcome);
        Assert.Equal(PatchState.PatchedCurrent, State(file));
        Assert.DoesNotContain("Other", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public void PatchAll_Foreign_SkippedWithWarning()
    {
        var bd = new UTF8Encoding(false).GetBytes("require('C:/bd/betterdiscord.asar');\nmodule.exports = require('./core.asar');");
        var foreign = tree.AddCore("Discord", "1.0.9270", 1, bd);
        var stock = tree.AddCore("Discord", "1.0.9270", 2);

        var report = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable]);

        Assert.Equal(bd, File.ReadAllBytes(foreign));
        Assert.Equal(PatchState.PatchedCurrent, State(stock));
        Assert.Equal(FileOutcome.SkippedForeign, report.Files.Single(f => f.Path == foreign).Outcome);
        Assert.Contains("foreign:" + foreign, report.Warnings);
    }

    [Fact]
    public void PatchAll_Vencord_WarnsButPatches()
    {
        var file = tree.AddCore("DiscordCanary", "1.0.500", 1);
        tree.AddResources("DiscordCanary", "1.0.500", appAsar: true, underscoreAppAsar: true);

        Assert.True(Assert.Single(DiscordLocator.Find(tree.LocalAppData)).VencordDetected);
        var report = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Canary]);

        Assert.Equal(PatchState.PatchedCurrent, State(file));
        Assert.Contains("vencord:canary", report.Warnings);
    }

    [Fact]
    public void UnpatchAll_RestoresBytes()
    {
        var crlf = new UTF8Encoding(false).GetBytes("\uFEFF" + "module.exports = require('./core.asar');\r\n");
        var a = tree.AddCore("Discord", "1.0.9270", 1, crlf);
        var b = tree.AddCore("DiscordPTB", "1.0.1100", 1);
        var c = tree.AddCore("DiscordCanary", "1.0.500", 1);   // not registered, never patched
        Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable, DiscordVariant.Ptb]);

        var report = Injector.UnpatchAll(tree.LocalAppData);

        Assert.Equal(crlf, File.ReadAllBytes(a));
        Assert.Equal(FakeDiscordTree.StockBytes, File.ReadAllBytes(b));
        Assert.Equal(FakeDiscordTree.StockBytes, File.ReadAllBytes(c));
        Assert.Equal(FileOutcome.Unpatched, report.Files.Single(f => f.Path == a).Outcome);
        Assert.Equal(FileOutcome.Unpatched, report.Files.Single(f => f.Path == b).Outcome);
        Assert.Equal(FileOutcome.NotPatched, report.Files.Single(f => f.Path == c).Outcome);
        Assert.Empty(Directory.EnumerateFiles(tree.LocalAppData, "*.tunnel-tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void PatchAll_ReadOnlyFile_ErrorOthersContinue()
    {
        var ro = tree.AddCore("Discord", "1.0.9270", 1);
        var ok = tree.AddCore("Discord", "1.0.9270", 2);
        File.SetAttributes(ro, FileAttributes.ReadOnly);

        var report = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable]);

        Assert.Equal(FileOutcome.Error, report.Files.Single(f => f.Path == ro).Outcome);
        Assert.NotNull(report.Files.Single(f => f.Path == ro).Detail);
        Assert.Equal(FakeDiscordTree.StockBytes, File.ReadAllBytes(ro));
        Assert.Equal(PatchState.PatchedCurrent, State(ok));
        Assert.Empty(Directory.EnumerateFiles(tree.LocalAppData, "*.tunnel-tmp", SearchOption.AllDirectories));
    }

    /// <summary>The refusal itself, without needing the right to create a symlink (see the next test).</summary>
    [Theory]
    [InlineData(FileAttributes.ReparsePoint | FileAttributes.Archive)]
    [InlineData(FileAttributes.ReparsePoint | FileAttributes.Directory)]
    [InlineData(FileAttributes.Directory)]
    public void EnsureRegularFile_RefusesReparsePointsAndDirectories(FileAttributes attributes) =>
        Assert.Throws<IOException>(() => Injector.EnsureRegularFile(@"C:\x\index.js", attributes));

    [Theory]
    [InlineData(FileAttributes.Archive)]
    [InlineData(FileAttributes.Normal)]
    [InlineData(FileAttributes.ReadOnly | FileAttributes.Hidden)]
    public void EnsureRegularFile_AcceptsPlainFiles(FileAttributes attributes) => Injector.EnsureRegularFile(@"C:\x\index.js", attributes);

    /// <summary>End to end; only runs its assertions where symlinks can be created (Developer Mode or admin).</summary>
    [Fact]
    public void PatchAll_SymlinkIndexJs_ErrorNotWrittenThrough()
    {
        var target = Path.Combine(tree.LocalAppData, "elsewhere.js");
        File.WriteAllBytes(target, FakeDiscordTree.StockBytes);
        var file = tree.AddCore("Discord", "1.0.9270", 1);
        File.Delete(file);
        try
        {
            File.CreateSymbolicLink(file, target);
        }
        catch (IOException)
        {
            return;   // symlinks need Developer Mode or admin; the check is still covered by the Injector code path
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        var report = Injector.PatchAll(tree.LocalAppData, tree.LoaderPath, [DiscordVariant.Stable]);

        Assert.Equal(FileOutcome.Error, Assert.Single(report.Files).Outcome);
        Assert.Equal(FakeDiscordTree.StockBytes, File.ReadAllBytes(target));
        File.Delete(file);
    }
}
