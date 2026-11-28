using Microsoft.Extensions.Logging;
using Tunnel.Contracts;
using Tunnel.Contracts.Config;
using Tunnel.Contracts.Protocol;
using Tunnel.Core.Abstractions;

namespace Tunnel.Core.Updates;

public sealed record CheckOutcome(UpdateState State, ReleaseInfo? Release);

/// <summary>
/// Checks flowseal's latest release against Tunnel's approved list and installs it into <c>zapret\&lt;version&gt;</c>.
/// Both update modes ("offer" and "auto") go through here; the mode, the "not during a call" rule and the switch of
/// <c>ActiveVersion</c>/<c>PreviousVersion</c> belong to the host (M10). Nothing is installed unless the version is listed in
/// the approved list and the downloaded zip has exactly the listed SHA-256 (fail-closed, spec 11.1 Q3).
/// <paramref name="approvedVersionsUrl"/> is the owner's list (the service passes <see cref="UpdateSource.Configured"/>);
/// <c>null</c> = updates are not configured: <see cref="CheckAsync"/> and <see cref="InstallAsync"/> answer
/// <see cref="UpdateState.NotConfigured"/> without sending a single request.
/// </summary>
public sealed class UpdateManager(HttpClient http, TunnelPaths paths, IStrategyCatalog catalog, IAuthenticodeVerifier verifier,
    Action<string> prepareVersion, ILogger<UpdateManager> log, Uri? approvedVersionsUrl)
{
    public const string DownloadFolderName = "_download";

    private readonly Uri? approvedUrl = approvedVersionsUrl;

    /// <summary>False when no approved-versions address was given: nothing is ever fetched.</summary>
    public bool Configured => approvedUrl is not null;

    /// <summary>Download size limit (100 MB); settable for tests.</summary>
    internal long MaxDownloadBytes { get; set; } = ReleaseDownload.DefaultMaxBytes;

    private string DownloadDir => Path.Combine(paths.ZapretDir, DownloadFolderName);

    public async Task<CheckOutcome> CheckAsync(TunnelConfig cfg, TunnelState st, CancellationToken ct)
    {
        if (approvedUrl is null)
            return new CheckOutcome(UpdateState.NotConfigured, null);

        var latest = await new GitHubReleaseClient(http).GetLatestAsync(ct).ConfigureAwait(false);
        if (latest is null
            || string.Equals(latest.Version, cfg.ActiveVersion, StringComparison.OrdinalIgnoreCase)
            || st.RejectedVersions.Contains(latest.Version, StringComparer.OrdinalIgnoreCase))
            return new CheckOutcome(UpdateState.Idle, null);

        var approved = await ApprovedVersions.FetchAsync(http, approvedUrl, ct, log).ConfigureAwait(false);
        return approved.Lists(latest.Version)
            ? new CheckOutcome(UpdateState.Available, latest)
            : new CheckOutcome(UpdateState.NotApproved, latest);
    }

    /// <summary>
    /// Downloads, verifies and extracts <paramref name="r"/>. Returns <c>(Idle, version)</c> on success; the host then sets
    /// <c>ActiveVersion</c>. <paramref name="activeVersion"/> (pass <c>cfg.ActiveVersion</c>) is never overwritten.
    /// <paramref name="onDownloaded"/> is called once the zip is on disk with the approved hash, before it is unpacked
    /// (the host shows "Installing" from then on).
    /// </summary>
    public async Task<(UpdateState State, string? InstalledVersion)> InstallAsync(ReleaseInfo r, CancellationToken ct, string? activeVersion = null,
        Action? onDownloaded = null)
    {
        if (approvedUrl is null)
            return (UpdateState.NotConfigured, null);
        if (!TunnelPaths.IsSafeVersion(r.Version) || !GitHubReleaseClient.IsAcceptableAsset(r.AssetName, r.AssetUrl))
        {
            log.LogWarning("Refusing update {Version}: bad version name or asset {Asset}", r.Version, r.AssetUrl);
            return (UpdateState.Failed, null);
        }
        if (string.Equals(r.Version, activeVersion, StringComparison.OrdinalIgnoreCase))
        {
            log.LogWarning("Refusing to reinstall the active zapret version {Version}", r.Version);
            return (UpdateState.Failed, null);
        }

        var approved = await ApprovedVersions.FetchAsync(http, approvedUrl, ct, log).ConfigureAwait(false);
        if (!approved.Lists(r.Version))
        {
            log.LogInformation("zapret {Version} is not in the approved list", r.Version);
            return (UpdateState.NotApproved, null);
        }

        Directory.CreateDirectory(DownloadDir);
        var zipPath = Path.Combine(DownloadDir, r.AssetName);
        var versionDir = paths.VersionDir(r.Version);
        var installed = false;
        var touchedVersionDir = false;
        try
        {
            string sha;
            try
            {
                sha = await ReleaseDownload.DownloadAsync(http, r.AssetUrl, zipPath, MaxDownloadBytes, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
                                          || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                log.LogWarning(e, "Download of zapret {Version} failed", r.Version);
                return (UpdateState.Failed, null);
            }

            if (!approved.Matches(r.Version, sha))
            {
                log.LogWarning("zapret {Version}: SHA-256 {Sha} does not match the approved list", r.Version, sha);
                return (UpdateState.Failed, null);
            }

            onDownloaded?.Invoke();
            touchedVersionDir = true;
            try
            {
                if (Directory.Exists(versionDir))
                    DeleteTree(new DirectoryInfo(versionDir));   // leftover of an earlier failed attempt
                SafeZipExtractor.Extract(zipPath, versionDir);
                prepareVersion(versionDir);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                log.LogWarning(e, "zapret {Version}: extraction or preparation failed", r.Version);
                return (UpdateState.Failed, null);
            }

            var v = ReleaseValidator.Validate(versionDir, catalog, verifier);
            if (!v.Ok)
            {
                log.LogWarning("zapret {Version} rejected: {Error}", r.Version, v.Error);
                return (v.NeedsNewerTunnel ? UpdateState.NeedsNewerTunnel : UpdateState.Failed, null);
            }

            installed = true;
            log.LogInformation("zapret {Version} installed", r.Version);
            return (UpdateState.Idle, r.Version);
        }
        finally
        {
            TryDeleteFile(zipPath);
            if (!installed && touchedVersionDir)
                TryDeleteDir(versionDir);
        }
    }

    /// <summary>Deletes every folder under <c>ZapretDir</c> except <paramref name="active"/>, <paramref name="previous"/> and
    /// <c>_download</c>. Reparse points (junctions, symlinks) are skipped, never followed or deleted.</summary>
    public void PruneVersions(string active, string? previous)
    {
        if (!TunnelPaths.IsSafeVersion(active))
            throw new ArgumentException($"Unsafe active version: '{active}'", nameof(active));
        if (!Directory.Exists(paths.ZapretDir))
            return;

        foreach (var dir in new DirectoryInfo(paths.ZapretDir).EnumerateDirectories())
        {
            var name = dir.Name;
            if (string.Equals(name, active, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, previous, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, DownloadFolderName, StringComparison.OrdinalIgnoreCase)
                || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            try
            {
                DeleteTree(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.LogWarning(e, "Could not delete old zapret folder {Folder}", name);
            }
        }
    }

    /// <summary>Recursive delete that unlinks nested reparse points instead of descending into them.</summary>
    private static void DeleteTree(DirectoryInfo dir)
    {
        foreach (var child in dir.EnumerateFileSystemInfos())
        {
            if (child is DirectoryInfo sub && !sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                DeleteTree(sub);
                continue;
            }
            child.Attributes &= ~FileAttributes.ReadOnly;
            child.Delete();   // a reparse-point directory is removed as a link; its target is untouched
        }
        dir.Delete();
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "Could not delete download {Path}", path);
        }
    }

    private void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                DeleteTree(new DirectoryInfo(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "Could not delete failed version folder {Path}", path);
        }
    }
}
