using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Updates;

namespace Tunnel.Core.Tests.Updates;

public sealed class UpdateManagerTests : IDisposable
{
    private const string ApprovedUrl = "https://example.test/approved-versions.json";
    private const string Asset = "zapret-discord-youtube-1.11.0.zip";
    private const string AssetUrl = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/1.11.0/" + Asset;

    private readonly string dir = Directory.CreateTempSubdirectory("tunnel-upd-").FullName;
    private readonly TunnelPaths paths;
    private readonly byte[] zipBytes;
    private readonly List<string> prepared = [];

    public UpdateManagerTests()
    {
        paths = new TunnelPaths(Path.Combine(dir, "data"));
        var src = Path.Combine(dir, "src.zip");
        SafeZipExtractorTests.BuildZip(src, ReleaseTree.Files.Select(f => (f, System.Text.Encoding.UTF8.GetBytes(f))).ToArray());
        zipBytes = File.ReadAllBytes(src);
    }

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private string Sha => Convert.ToHexStringLower(SHA256.HashData(zipBytes));

    private static string Approved(params (string V, string H)[] items) =>
        "{\"schema\":1,\"versions\":[" + string.Join(",", items.Select(i => $"{{\"version\":\"{i.V}\",\"sha256\":\"{i.H}\"}}")) + "]}";

    private FakeHttpHandler Handler(string approvedJson) => new FakeHttpHandler()
        .Json(TunnelConstants.FlowsealLatestReleaseApi, GitHubReleaseClientTests.ReleaseJson("v1.11.0", (Asset, AssetUrl)))
        .Json(ApprovedUrl, approvedJson)
        .Bytes(AssetUrl, zipBytes);

    private UpdateManager Manager(FakeHttpHandler h, bool supported = true, bool signed = true) =>
        new(h.Client(), paths, new FakeCatalog(supported), new FakeVerifier(signed), d => prepared.Add(d), NullLogger<UpdateManager>.Instance,
            new Uri(ApprovedUrl));

    private static readonly ReleaseInfo Release = new("1.11.0", Asset, new Uri(AssetUrl));

    private static TunnelConfig Cfg(string? active = "1.10.4") => TunnelConfig.Default with { ActiveVersion = active };

    private string DownloadDir => Path.Combine(paths.ZapretDir, "_download");

    private void AssertNoDownloadLeft() =>
        Assert.True(!Directory.Exists(DownloadDir) || Directory.GetFileSystemEntries(DownloadDir).Length == 0);

    [Fact]
    public async Task Check_NotListed_NotApproved()
    {
        var m = Manager(Handler(Approved(("1.10.4", Sha))));
        var o = await m.CheckAsync(Cfg(), TunnelState.Default, CancellationToken.None);
        Assert.Equal(UpdateState.NotApproved, o.State);
        Assert.Equal("1.11.0", o.Release?.Version);
    }

    [Fact]
    public async Task Check_Listed_Available()
    {
        var m = Manager(Handler(Approved(("1.11.0", Sha))));
        var o = await m.CheckAsync(Cfg(), TunnelState.Default, CancellationToken.None);
        Assert.Equal(UpdateState.Available, o.State);
        Assert.Equal(Release, o.Release);
    }

    [Fact]
    public async Task Check_Rejected_Idle()
    {
        var m = Manager(Handler(Approved(("1.11.0", Sha))));
        var o = await m.CheckAsync(Cfg(), TunnelState.Default with { RejectedVersions = ["1.11.0"] }, CancellationToken.None);
        Assert.Equal(UpdateState.Idle, o.State);
    }

    [Fact]
    public async Task Check_SameAsActive_Idle()
    {
        var m = Manager(Handler(Approved(("1.11.0", Sha))));
        var o = await m.CheckAsync(Cfg("1.11.0"), TunnelState.Default, CancellationToken.None);
        Assert.Equal(UpdateState.Idle, o.State);
    }

    [Fact]
    public async Task Check_GitHubDown_Idle()
    {
        var h = new FakeHttpHandler().Throw(TunnelConstants.FlowsealLatestReleaseApi).Json(ApprovedUrl, Approved(("1.11.0", Sha)));
        var o = await Manager(h).CheckAsync(Cfg(), TunnelState.Default, CancellationToken.None);
        Assert.Equal(UpdateState.Idle, o.State);
        Assert.Null(o.Release);
    }

    [Fact]
    public async Task Check_ApprovedListDown_NotApproved()
    {
        var h = Handler("").Throw(ApprovedUrl);
        var o = await Manager(h).CheckAsync(Cfg(), TunnelState.Default, CancellationToken.None);
        Assert.Equal(UpdateState.NotApproved, o.State);
    }

    /// <summary>No approved-versions address (the build's default): not one request leaves the machine, nothing is written.</summary>
    [Fact]
    public async Task NotConfigured_CheckAndInstall_SendNoRequestAtAll()
    {
        var h = Handler(Approved(("1.11.0", Sha)));
        var m = new UpdateManager(h.Client(), paths, new FakeCatalog(true), new FakeVerifier(true), d => prepared.Add(d),
            NullLogger<UpdateManager>.Instance, approvedVersionsUrl: null);
        Assert.False(m.Configured);

        var o = await m.CheckAsync(Cfg(), TunnelState.Default, CancellationToken.None);
        Assert.Equal(new CheckOutcome(UpdateState.NotConfigured, null), o);

        var (state, installed) = await m.InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.NotConfigured, state);
        Assert.Null(installed);

        Assert.Empty(h.Requests);
        Assert.Empty(prepared);
        Assert.False(Directory.Exists(DownloadDir));
        Assert.False(Directory.Exists(paths.VersionDir("1.11.0")));
    }

    [Fact]
    public void Configured_WhenAnAddressIsGiven() => Assert.True(Manager(Handler(Approved())).Configured);

    [Fact]
    public async Task Install_HashMismatch_FailedAndNothingLeft()
    {
        var m = Manager(Handler(Approved(("1.11.0", "ab" + new string('0', 62)))));
        var (state, installed) = await m.InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.Failed, state);
        Assert.Null(installed);
        Assert.False(Directory.Exists(paths.VersionDir("1.11.0")));
        AssertNoDownloadLeft();
        Assert.Empty(prepared);
    }

    [Fact]
    public async Task Install_NotListedOnRefetch_NotApprovedNoDownload()
    {
        var h = Handler(Approved(("1.10.4", Sha)));
        var (state, installed) = await Manager(h).InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.NotApproved, state);
        Assert.Null(installed);
        Assert.DoesNotContain(h.Requests, r => r.RequestUri!.AbsoluteUri == AssetUrl);
        Assert.False(Directory.Exists(paths.VersionDir("1.11.0")));
    }

    [Fact]
    public async Task Install_Ok_CallsPrepareAndReturnsVersion()
    {
        var m = Manager(Handler(Approved(("1.11.0", Sha.ToUpperInvariant()))));
        var (state, installed) = await m.InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.Idle, state);
        Assert.Equal("1.11.0", installed);
        var vdir = paths.VersionDir("1.11.0");
        Assert.Equal(vdir, Assert.Single(prepared));
        Assert.True(File.Exists(Path.Combine(vdir, "bin", "WinDivert64.sys")));
        AssertNoDownloadLeft();
    }

    [Fact]
    public async Task Install_LeftoverFolderFromFailedAttempt_Replaced()
    {
        var vdir = paths.VersionDir("1.11.0");
        Directory.CreateDirectory(vdir);
        File.WriteAllText(Path.Combine(vdir, "stale.txt"), "s");
        var (state, installed) = await Manager(Handler(Approved(("1.11.0", Sha)))).InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.Idle, state);
        Assert.Equal("1.11.0", installed);
        Assert.False(File.Exists(Path.Combine(vdir, "stale.txt")));
    }

    [Fact]
    public async Task Install_UnsupportedFormat_NeedsNewerTunnel_FolderRemoved()
    {
        var (state, installed) = await Manager(Handler(Approved(("1.11.0", Sha))), supported: false).InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.NeedsNewerTunnel, state);
        Assert.Null(installed);
        Assert.False(Directory.Exists(paths.VersionDir("1.11.0")));
        AssertNoDownloadLeft();
    }

    [Fact]
    public async Task Install_BadSignature_Failed_FolderRemoved()
    {
        var (state, _) = await Manager(Handler(Approved(("1.11.0", Sha))), signed: false).InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.Failed, state);
        Assert.False(Directory.Exists(paths.VersionDir("1.11.0")));
    }

    [Fact]
    public async Task Install_PrepareThrows_Failed_FolderRemoved()
    {
        var m = new UpdateManager(Handler(Approved(("1.11.0", Sha))).Client(), paths, new FakeCatalog(true), new FakeVerifier(true),
            _ => throw new IOException("disk"), NullLogger<UpdateManager>.Instance, new Uri(ApprovedUrl));
        var (state, _) = await m.InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.Failed, state);
        Assert.False(Directory.Exists(paths.VersionDir("1.11.0")));
    }

    [Fact]
    public async Task Install_TooLarge_Failed()
    {
        var m = Manager(Handler(Approved(("1.11.0", Sha))));
        m.MaxDownloadBytes = zipBytes.Length - 1;
        var (state, _) = await m.InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.Failed, state);
        AssertNoDownloadLeft();
        Assert.False(Directory.Exists(paths.VersionDir("1.11.0")));
    }

    [Fact]
    public async Task Install_DownloadFails_Failed()
    {
        var h = Handler(Approved(("1.11.0", Sha))).Throw(AssetUrl);
        var (state, _) = await Manager(h).InstallAsync(Release, CancellationToken.None);
        Assert.Equal(UpdateState.Failed, state);
        AssertNoDownloadLeft();
    }

    [Fact]
    public async Task Install_ForeignAssetUrl_FailedNoRequest()
    {
        var h = Handler(Approved(("1.11.0", Sha)));
        var (state, _) = await Manager(h).InstallAsync(Release with { AssetUrl = new Uri("https://evil.example/" + Asset) }, CancellationToken.None);
        Assert.Equal(UpdateState.Failed, state);
        Assert.DoesNotContain(h.Requests, r => r.RequestUri!.Host == "evil.example");
    }

    [Fact]
    public async Task Install_ActiveVersion_RefusedWithoutTouchingIt()
    {
        var vdir = paths.VersionDir("1.11.0");
        Directory.CreateDirectory(vdir);
        File.WriteAllText(Path.Combine(vdir, "keep.txt"), "k");
        var (state, _) = await Manager(Handler(Approved(("1.11.0", Sha)))).InstallAsync(Release, CancellationToken.None, activeVersion: "1.11.0");
        Assert.Equal(UpdateState.Failed, state);
        Assert.True(File.Exists(Path.Combine(vdir, "keep.txt")));
    }

    [Fact]
    public void Prune_KeepsActiveAndPrevious()
    {
        foreach (var v in new[] { "1.9", "1.10.4", "1.11.0", "1.11.0.partial", "_download" })
            Directory.CreateDirectory(Path.Combine(paths.ZapretDir, v));
        File.WriteAllText(Path.Combine(paths.ZapretDir, "1.9", "x.txt"), "x");

        Manager(new FakeHttpHandler()).PruneVersions("1.11.0", "1.10.4");

        var left = Directory.GetDirectories(paths.ZapretDir).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["1.10.4", "1.11.0", "_download"], left);
    }

    [Fact]
    public void Prune_SkipsReparsePoints()
    {
        var outside = Path.Combine(dir, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "p");
        Directory.CreateDirectory(Path.Combine(paths.ZapretDir, "1.11.0"));
        var link = Path.Combine(paths.ZapretDir, "link");
        CreateJunction(link, outside);

        Manager(new FakeHttpHandler()).PruneVersions("1.11.0", null);

        Assert.True(File.Exists(Path.Combine(outside, "precious.txt")));
        Assert.True(Directory.Exists(link));
        Assert.True(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));
        Directory.Delete(link);   // the link only
        Assert.True(File.Exists(Path.Combine(outside, "precious.txt")));
    }

    /// <summary>An old version folder is deleted, but a junction inside it is only unlinked: what it points at stays.</summary>
    [Fact]
    public void Prune_UnlinksNestedJunction_TargetUntouched()
    {
        var outside = Path.Combine(dir, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "precious.txt"), "p");
        Directory.CreateDirectory(Path.Combine(paths.ZapretDir, "1.11.0"));
        var old = Path.Combine(paths.ZapretDir, "1.9");
        Directory.CreateDirectory(Path.Combine(old, "bin"));
        File.WriteAllText(Path.Combine(old, "bin", "x.txt"), "x");
        CreateJunction(Path.Combine(old, "lists"), outside);

        Manager(new FakeHttpHandler()).PruneVersions("1.11.0", null);

        Assert.False(Directory.Exists(old));
        Assert.True(File.Exists(Path.Combine(outside, "precious.txt")));
    }

    /// <summary>A directory junction is a reparse point that needs no privilege (a symlink needs Developer Mode or admin).</summary>
    private static void CreateJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "/d", "/c", "mklink", "/J", link, target })
            psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, "mklink /J failed: " + err);
        Assert.True(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    [Fact]
    public void Schedule_FirstCheckTwoMinutesAfterStart()
    {
        var start = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(start.AddMinutes(2), UpdateSchedule.NextCheck(null, start, start));
        Assert.Equal(start.AddMinutes(2), UpdateSchedule.NextCheck(start.AddDays(-3), start, start));
        Assert.Equal(start.AddHours(23), UpdateSchedule.NextCheck(start.AddHours(-1), start, start));
    }

    [Fact]
    public void Schedule_FutureLastCheck_TreatedAsNow()
    {
        var start = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(start.AddHours(24), UpdateSchedule.NextCheck(start.AddYears(5), start, start));
    }
}
