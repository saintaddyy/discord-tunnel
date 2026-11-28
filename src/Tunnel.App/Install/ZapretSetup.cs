using System.IO;
using System.Net.Http;
using System.Text;
using Tunnel.App.SystemActions;
using Tunnel.Contracts;
using Tunnel.Core.Abstractions;
using Tunnel.Core.Updates;

namespace Tunnel.App.Install;

/// <summary>A zapret step failed; <see cref="Code"/> is one of the <c>InstallErrors.Zapret*</c> codes.</summary>
public sealed class ZapretSetupException(string code, Exception inner) : Exception(inner.Message, inner)
{
    public string Code { get; } = code;
}

/// <summary>
/// The pinned zapret release for Install / Repair. Tunnel.exe does not carry it: <see cref="PrepareAsync"/> downloads
/// <c>zapret-discord-youtube-&lt;version&gt;.zip</c> from flowseal's GitHub release (or takes a zip the user downloaded by hand),
/// accepts it only with the SHA-256 embedded at build time, unpacks it with <see cref="SafeZipExtractor"/> and checks it with the
/// updater's <see cref="ReleaseValidator"/> (required files, <c>WinDivert64.sys</c> signature, a supported strategy), all inside
/// <see cref="StagingDir"/>: that folder is covered by the Defender exclusion (decision 16), which the installer adds before this
/// runs. <see cref="Commit"/> swaps the checked files into <c>zapret\&lt;version&gt;</c> once the old service is stopped.
/// <para>
/// A version folder this class installed carries <see cref="ManifestName"/> (the zip's SHA-256 and every file's SHA-256). Repair
/// downloads nothing while that folder still has every listed file unchanged and passes the validator; a file an antivirus removed
/// or changed means a new download (the "zapret files are missing" recovery).
/// </para>
/// </summary>
public sealed class ZapretSetup(TunnelPaths paths, IZapretDownloader downloader, IAuthenticodeVerifier verifier, IStrategyCatalog catalog)
{
    public const string ManifestName = "tunnel-files.sha256";
    private const string ZipHeader = "# zip ";

    /// <summary>Size limit for a zip the user picked by hand (the same 100 MB as for the download); settable for tests.</summary>
    internal long MaxZipBytes { get; set; } = ReleaseDownload.DefaultMaxBytes;

    /// <summary>
    /// <c>zapret\_download\_staging</c>. Inside the zapret folder for the Defender exclusion, and inside the updater's
    /// <c>_download</c> folder because the old service is still running while this folder is in use: after an update its
    /// <see cref="UpdateManager.PruneVersions"/> deletes every folder under <c>zapret</c> except the active version, the previous
    /// one and <c>_download</c>, and would otherwise take the files that are being checked here.
    /// </summary>
    public static string StagingDir(TunnelPaths paths) =>
        Path.Combine(paths.ZapretDir, UpdateManager.DownloadFolderName, Installer.StagingFolderName);

    private string Staging => StagingDir(paths);
    private string Fresh => Path.Combine(Staging, "files");

    /// <summary>
    /// Makes the release ready in the staging folder. Returns false (and touches nothing) when <paramref name="version"/> is already
    /// installed intact and no <paramref name="localZip"/> was given. <paramref name="onDownload"/> is called right before the
    /// download starts. Throws <see cref="ZapretSetupException"/> on any failure (the staging folder is then gone).
    /// </summary>
    public async Task<bool> PrepareAsync(string version, string sha256, string? localZip, Action onDownload,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (localZip is null && IsInstalled(version, sha256))
            return false;

        var ok = false;
        try
        {
            TreeCleaner.DeleteTree(Staging);
            Directory.CreateDirectory(Staging);
            var zip = Path.Combine(Staging, "zapret.zip");
            string actual;
            if (localZip is not null)
            {
                // Copied into the locked staging folder first, then hashed: the file the user can still change is never the one checked.
                try
                {
                    using var s = new FileStream(localZip, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (s.Length > MaxZipBytes)
                        throw new InvalidDataException($"the file is larger than {MaxZipBytes / 1_000_000} MB, so it is not the zapret release archive");
                    FileReplace.Write(s, zip);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                              or InvalidDataException)
                {
                    throw new ZapretSetupException(InstallErrors.ZapretFile, new IOException($"Cannot read '{localZip}': {e.Message}", e));
                }
                actual = ReleaseDownload.HashFile(zip);
            }
            else
            {
                var url = ReleaseDownload.PinnedAssetUrl(version);
                onDownload();
                try
                {
                    actual = await downloader.DownloadAsync(url, zip, progress, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException or InvalidDataException or UnauthorizedAccessException
                                              || (e is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    throw new ZapretSetupException(InstallErrors.ZapretDownload, new IOException($"GET {url} failed: {e.Message}", e));
                }
            }

            if (!ReleaseDownload.HashMatches(sha256, actual))
                throw new ZapretSetupException(InstallErrors.ZapretHash, new InvalidDataException(
                    $"{(localZip is null ? "downloaded" : localZip)}: SHA-256 {actual}, expected {sha256} ({ReleaseDownload.PinnedAssetUrl(version)})"));

            try
            {
                SafeZipExtractor.Extract(zip, Fresh);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new ZapretSetupException(InstallErrors.ZapretInvalid, e);
            }
            finally
            {
                TryDelete(() => File.Delete(zip));
            }

            var v = ReleaseValidator.Validate(Fresh, catalog, verifier);
            if (!v.Ok)
                throw new ZapretSetupException(InstallErrors.ZapretInvalid, new InvalidDataException(v.Error));
            ok = true;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Staging folder itself (create / write): same class of failure as copying Tunnel's files.
            throw new ZapretSetupException(InstallErrors.CopyFailed, e);
        }
        finally
        {
            if (!ok)
                Discard();
        }
    }

    /// <summary>
    /// After <see cref="PrepareAsync"/> returned true: puts the staged files in place unless that version folder already holds
    /// them all (so a healthy folder keeps its user lists), and records the manifest. Returns true when the folder was replaced.
    /// </summary>
    public bool Commit(string version, string sha256)
    {
        var versionDir = paths.VersionDir(version);
        var manifest = BuildManifest(sha256, Fresh);
        var replaced = false;
        if (!ContainsSameFiles(versionDir, Fresh))
        {
            TreeCleaner.DeleteTree(versionDir);
            Directory.Move(Fresh, versionDir);
            replaced = true;
        }
        File.WriteAllText(Path.Combine(versionDir, ManifestName), manifest, new UTF8Encoding(false));
        Discard();
        return replaced;
    }

    /// <summary>Best effort: removes the staging folder.</summary>
    public void Discard() => TryDelete(() => TreeCleaner.DeleteTree(Staging));

    /// <summary>The version folder has our manifest for this zip, every listed file unchanged, and passes the release validator.</summary>
    public bool IsInstalled(string version, string sha256)
    {
        try
        {
            var dir = new DirectoryInfo(paths.VersionDir(version));
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
            var manifest = new FileInfo(Path.Combine(dir.FullName, ManifestName));
            if (!manifest.Exists || manifest.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
            var lines = File.ReadAllLines(manifest.FullName);
            if (lines.Length < 2 || !ReleaseDownload.HashMatches(sha256, lines[0].StartsWith(ZipHeader, StringComparison.Ordinal) ? lines[0][ZipHeader.Length..] : null))
                return false;
            var root = dir.FullName + Path.DirectorySeparatorChar;
            foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
            {
                var parts = line.Split(" *", 2);
                if (parts.Length != 2 || !ReleaseDownload.IsSha256Hex(parts[0]))
                    return false;
                var full = Path.GetFullPath(Path.Combine(dir.FullName, parts[1]));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return false;
                var file = new FileInfo(full);
                if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || !ReleaseDownload.HashMatches(parts[0], ReleaseDownload.HashFile(full)))
                    return false;
            }
            return ReleaseValidator.Validate(dir.FullName, catalog, verifier).Ok;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>True when every file of <paramref name="fresh"/> is in <paramref name="installed"/> with the same content (more files there are fine).</summary>
    internal static bool ContainsSameFiles(string installed, string fresh)
    {
        if (!Directory.Exists(installed))
            return false;
        foreach (var file in Directory.EnumerateFiles(fresh, "*", SearchOption.AllDirectories))
        {
            var other = new FileInfo(Path.Combine(installed, Path.GetRelativePath(fresh, file)));
            if (!other.Exists || other.Attributes.HasFlag(FileAttributes.ReparsePoint) || other.Length != new FileInfo(file).Length
                || ReleaseDownload.HashFile(file) != ReleaseDownload.HashFile(other.FullName))
                return false;
        }
        return true;
    }

    /// <summary><c># zip &lt;sha&gt;</c>, then one <c>&lt;sha&gt; *&lt;relative path&gt;</c> line per file (sha256sum's binary format).</summary>
    private static string BuildManifest(string zipSha, string dir)
    {
        var sb = new StringBuilder().Append(ZipHeader).Append(zipSha.ToLowerInvariant()).Append('\n');
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            sb.Append(ReleaseDownload.HashFile(file)).Append(" *").Append(Path.GetRelativePath(dir, file)).Append('\n');
        return sb.ToString();
    }

    private static void TryDelete(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
