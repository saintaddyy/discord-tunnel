using System.IO;
using System.Net.Http;
using Tunnel.App.Install;
using Tunnel.App.Tests.Fakes;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Updates;

namespace Tunnel.App.Tests.Install;

/// <summary>The installer's zapret download (v1.0.1): Tunnel.exe no longer carries the release zip. Fakes only, no network.</summary>
public class ZapretDownloadTests
{
    private const string PinnedUrl = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/1.10.4/zapret-discord-youtube-1.10.4.zip";

    private static InstallHarness NewHarness()
    {
        var h = new InstallHarness();
        h.AddDiscord(h.UserA);
        return h;
    }

    private static Task<InstallResult> Install(InstallHarness h, string? zip = null, SyncProgress<InstallProgress>? progress = null) =>
        h.CreateInstaller().InstallAsync(InstallHarness.Options(h.UserA) with { ZapretZipPath = zip }, progress ?? new SyncProgress<InstallProgress>(),
            CancellationToken.None);

    private static string Staging(InstallHarness h) => ZapretSetup.StagingDir(h.Paths);

    [Fact]
    public async Task Success_DownloadsThePinnedAsset_VerifiesAndInstalls()
    {
        using var h = NewHarness();
        var progress = new SyncProgress<InstallProgress>();

        var r = await Install(h, progress: progress);

        Assert.True(r.Ok, r.Error + " " + r.Detail);
        Assert.Equal(PinnedUrl, Assert.Single(h.Downloader.Urls).AbsoluteUri);
        var ver = h.Paths.VersionDir("1.10.4");
        foreach (var (path, data) in FakePayload.ReleaseFiles)
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(ver, path)));
        Assert.True(File.Exists(Path.Combine(ver, ZapretSetup.ManifestName)));
        Assert.Contains(h.Verifier.Checked, p => p.EndsWith(@"bin\WinDivert64.sys", StringComparison.OrdinalIgnoreCase));
        Assert.False(Directory.Exists(Staging(h)));
        Assert.Contains(progress.Reports, p => p.Step == InstallStep.DownloadZapret && p.Download is { Received: > 0 });
        // Defender exclusion, locked folder and download come before the old service is stopped and anything is copied.
        Assert.True(h.Journal.IndexOf("defender:add") < h.Journal.IndexOf("download:zapret"));
        Assert.True(h.Journal.IndexOf("acl") < h.Journal.IndexOf("download:zapret"));
        Assert.True(h.Journal.IndexOf("download:zapret") < h.Journal.IndexOf("copy:service"));
    }

    [Fact]
    public async Task HashMismatch_Refused_NothingInstalled_ExclusionTakenBack()
    {
        using var h = NewHarness();
        h.Downloader.Bytes = FakePayload.Zip(("zapret-discord-youtube-1.10.4/bin/winws.exe", "tampered"u8.ToArray())).ToArray();

        var r = await Install(h);

        Assert.False(r.Ok);
        Assert.Equal(InstallErrors.ZapretHash, r.Error);
        Assert.Contains(FakePayload.ReleaseSha256, r.Detail);
        Assert.Contains(PinnedUrl, r.Detail);
        Assert.False(Directory.Exists(h.Paths.VersionDir("1.10.4")));
        Assert.False(Directory.Exists(Staging(h)));
        Assert.DoesNotContain("svc:stop", h.Journal.Entries);
        Assert.DoesNotContain("copy:service", h.Journal.Entries);
        Assert.Contains("defender:remove", h.Journal.Entries);
        var line = Assert.Single(File.ReadAllLines(Path.Combine(h.Paths.LogsDir, InstallLog.FileName)));
        Assert.Contains(" DownloadZapret zapretHash ", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NetworkFailure_ClearErrorWithTheAddress()
    {
        using var h = NewHarness();
        h.Downloader.Failure = new HttpRequestException("No such host is known. (github.com:443)");

        var r = await Install(h);

        Assert.Equal(InstallErrors.ZapretDownload, r.Error);
        Assert.True(InstallErrors.IsZapret(r.Error));
        Assert.Contains(PinnedUrl, r.Detail);
        Assert.Contains("HttpRequestException: No such host is known.", r.Detail);
        Assert.False(Directory.Exists(Staging(h)));
        Assert.DoesNotContain("copy:service", h.Journal.Entries);
    }

    [Fact]
    public async Task Timeout_IsADownloadFailure()
    {
        using var h = NewHarness();
        h.Downloader.Failure = new TimeoutException("No data for 30 s");

        var r = await Install(h);

        Assert.Equal(InstallErrors.ZapretDownload, r.Error);
        Assert.Contains("TimeoutException: No data for 30 s", r.Detail);
    }

    [Fact]
    public async Task RepairWithoutInternet_OldInstallKeepsRunning()
    {
        using var h = NewHarness();
        Assert.True((await Install(h)).Ok);
        var winws = Path.Combine(h.Paths.VersionDir("1.10.4"), "bin", "winws.exe");
        File.Delete(winws);   // quarantined: Repair has to download
        h.Downloader.Failure = new HttpRequestException("network down");
        var stopsBefore = h.Journal.Entries.Count(e => e == "svc:stop");

        var r = await Install(h);

        Assert.Equal(InstallErrors.ZapretDownload, r.Error);
        Assert.Equal(stopsBefore, h.Journal.Entries.Count(e => e == "svc:stop"));   // the service was never stopped
        Assert.True(File.Exists(Path.Combine(h.Paths.VersionDir("1.10.4"), "general.bat")));
        Assert.DoesNotContain("defender:remove", h.Journal.Entries);   // the first install recorded the exclusion
    }

    [Fact]
    public async Task AlreadyPresentAndIntact_NotDownloadedAgain()
    {
        using var h = NewHarness();
        Assert.True((await Install(h)).Ok);
        h.Downloader.Failure = new HttpRequestException("would fail if called");
        var progress = new SyncProgress<InstallProgress>();

        var r = await Install(h, progress: progress);

        Assert.True(r.Ok, r.Error + " " + r.Detail);
        Assert.Single(h.Downloader.Urls);
        Assert.DoesNotContain(progress.Reports, p => p.Step == InstallStep.DownloadZapret);
    }

    [Fact]
    public async Task AlreadyPresent_ButAFileChanged_DownloadsAgain()
    {
        using var h = NewHarness();
        Assert.True((await Install(h)).Ok);
        File.WriteAllText(Path.Combine(h.Paths.VersionDir("1.10.4"), "bin", "WinDivert64.sys"), "changed");

        Assert.True((await Install(h)).Ok);

        Assert.Equal(2, h.Downloader.Urls.Count);
        Assert.Equal("windivert sys", File.ReadAllText(Path.Combine(h.Paths.VersionDir("1.10.4"), "bin", "WinDivert64.sys")));
    }

    [Fact]
    public async Task InvalidSignature_Refused()
    {
        using var h = NewHarness();
        h.Verifier.Valid = false;

        var r = await Install(h);

        Assert.Equal(InstallErrors.ZapretInvalid, r.Error);
        Assert.Contains("WinDivert64.sys", r.Detail);
        Assert.False(Directory.Exists(h.Paths.VersionDir("1.10.4")));
        Assert.False(Directory.Exists(Staging(h)));
    }

    [Fact]
    public async Task ManualZip_WithThePinnedHash_InstallsWithoutNetwork()
    {
        using var h = NewHarness();
        h.Downloader.Failure = new HttpRequestException("GitHub blocked");
        var zip = Path.Combine(h.Temp, "Downloads", "zapret-discord-youtube-1.10.4.zip");
        File.WriteAllBytes(zip, FakePayload.ReleaseZip);

        var r = await Install(h, zip);

        Assert.True(r.Ok, r.Error + " " + r.Detail);
        Assert.Empty(h.Downloader.Urls);
        Assert.Equal(FakePayload.WinwsBytes, File.ReadAllBytes(Path.Combine(h.Paths.VersionDir("1.10.4"), "bin", "winws.exe")));
        Assert.True(File.Exists(zip));   // the user's file is left alone
    }

    [Fact]
    public async Task ManualZip_WithAnotherHash_Refused()
    {
        using var h = NewHarness();
        var zip = Path.Combine(h.Temp, "Downloads", "other.zip");
        File.WriteAllBytes(zip, FakePayload.Zip(("a/bin/winws.exe", "x"u8.ToArray())).ToArray());

        var r = await Install(h, zip);

        Assert.Equal(InstallErrors.ZapretHash, r.Error);
        Assert.Empty(h.Downloader.Urls);
        Assert.False(Directory.Exists(h.Paths.VersionDir("1.10.4")));
    }

    [Fact]
    public async Task ManualZip_Missing_ZapretFileError()
    {
        using var h = NewHarness();

        var r = await Install(h, Path.Combine(h.Temp, "nope.zip"));

        Assert.Equal(InstallErrors.ZapretFile, r.Error);
        Assert.True(InstallErrors.IsZapret(r.Error));
    }

    [Fact]
    public async Task BadEmbeddedPin_NothingDownloadedIsAccepted()
    {
        using var h = NewHarness();
        h.Payload.ZapretSha256 = new string('0', 64);

        var r = await Install(h);

        Assert.Equal(InstallErrors.ZapretHash, r.Error);
        Assert.False(Directory.Exists(h.Paths.VersionDir("1.10.4")));
    }

    [Fact]
    public async Task ManualZip_OverTheSizeLimit_RefusedBeforeItIsCopied()
    {
        using var h = NewHarness();
        var zip = Path.Combine(h.Temp, "Downloads", "huge.zip");
        File.WriteAllBytes(zip, FakePayload.ReleaseZip);
        var setup = h.Zapret();
        setup.MaxZipBytes = FakePayload.ReleaseZip.Length - 1;

        var e = await Assert.ThrowsAsync<ZapretSetupException>(() =>
            setup.PrepareAsync("1.10.4", FakePayload.ReleaseSha256, zip, () => { }, null, CancellationToken.None));

        Assert.Equal(InstallErrors.ZapretFile, e.Code);
        Assert.Contains(zip, e.Message);
        Assert.False(Directory.Exists(Staging(h)));
    }

    [Fact]
    public void Staging_IsInsideTheUpdatersDownloadFolder()
    {
        // The old service is still running during the download: after an update its PruneVersions deletes every folder under
        // zapret except the active version, the previous one and _download.
        using var h = NewHarness();
        Assert.Equal(Path.Combine(h.Paths.ZapretDir, UpdateManager.DownloadFolderName), Path.GetDirectoryName(Staging(h)));
    }
}
