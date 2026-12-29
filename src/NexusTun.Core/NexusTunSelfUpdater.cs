using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Net;
using System.Security.Cryptography;

namespace NexusTun.Core;

public enum UpdateStage
{
    Downloading,
    Verifying,
    Extracting,
    ReadyToInstall
}

public sealed record UpdateDownloadProgress(
    UpdateStage Stage,
    long BytesDownloaded,
    long TotalBytes,
    double BytesPerSecond)
{
    public double Percent => TotalBytes > 0
        ? Math.Clamp(BytesDownloaded * 100.0 / TotalBytes, 0, 100)
        : 0;
}

public sealed record StagedUpdatePackage(
    string Version,
    string StageDirectory,
    string ComputedSha256,
    bool IsSmallPackage,
    string? BinRevision);

public static class NexusTunSelfUpdater
{
    private const long MaxPackageSizeBytes = 350L * 1024 * 1024; // 350 MB safety cap
    private const int MaxRedirects = 5;

    private static readonly string[] AllowedRedirectHosts =
    [
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    ];

    public static bool IsAllowedInitialDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!uri.IsDefaultPort || uri.UserInfo.Length != 0 || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
        return uri.AbsolutePath.StartsWith("/NexusTun/NexusTun/releases/download/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAllowedRedirectUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri) return false;
        if (!uri.IsDefaultPort || uri.UserInfo.Length != 0 || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return IsAllowedInitialDownloadUrl(uri.AbsoluteUri);
        foreach (var host in AllowedRedirectHosts)
        {
            if (string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static async Task<StagedUpdatePackage> DownloadAndStageAsync(
        UpdateCheckResult update,
        int? fallbackProxyPort = null,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (update.IsSmallPackage && !await Task.Run(() => UpdateFiles.MatchesBin(AppContext.BaseDirectory, update.BinRevision), ct))
            update = update.PortableFallback ?? throw new InvalidDataException("A full Portable package is required.");
        return await WithPortableFallbackAsync(update, choice => StageAsync(choice, fallbackProxyPort, progress, ct), ct);
    }

    internal static async Task<T> WithPortableFallbackAsync<T>(UpdateCheckResult update,
        Func<UpdateCheckResult, Task<T>> stage, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { return await stage(update); }
        catch (Exception ex) when (update.IsSmallPackage && update.PortableFallback is { CanAutoUpdate: true } &&
            !ct.IsCancellationRequested && ex is IncompatiblePackageException or HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone })
        {
            ct.ThrowIfCancellationRequested();
            return await stage(update.PortableFallback);
        }
    }

    private sealed class IncompatiblePackageException() : IOException("A compatible full Portable package is required.");

    private static async Task<StagedUpdatePackage> StageAsync(UpdateCheckResult update, int? proxy,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        if (!update.CanAutoUpdate || !IsAllowedInitialDownloadUrl(update.DownloadUrl))
            throw new InvalidOperationException("No trusted update package.");

        if (update.AssetSizeBytes > MaxPackageSizeBytes) throw new InvalidDataException("Package too large.");
        UpdateSpace.Require(AppContext.BaseDirectory, update.AssetSizeBytes);
        var work = CreateWorkspace();
        var zip = Path.Combine(work, "package.zip");
        try
        {
            await DownloadVerifiedAsync(update, zip, proxy, progress, ct);
            await using var input = File.OpenRead(zip);
            var sha = await VerifyPackageAsync(input, update.ExpectedSha256!, ct);

            progress?.Report(new(UpdateStage.Extracting, update.AssetSizeBytes, update.AssetSizeBytes, 0));
            input.Position = 0;
            var payload = Path.Combine(work, "payload");
            Dictionary<string, string> files;
            try { files = await Task.Run(() => UpdateFiles.ReadArchive(input, payload, ct), ct); }
            catch (InvalidDataException) when (update.IsSmallPackage) { throw new IncompatiblePackageException(); }
            var version = FileVersionInfo.GetVersionInfo(Path.Combine(payload, "NexusTun.exe"));
            if ($"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}" != update.LatestVersion)
            {
                if (update.IsSmallPackage) throw new IncompatiblePackageException();
                throw new InvalidDataException("The executable does not match the release tag.");
            }
            if (update.IsSmallPackage)
            {
                if (files.Keys.Any(n => n.StartsWith("bin/"))) throw new IncompatiblePackageException();
                if (!await Task.Run(() => UpdateFiles.MatchesBin(AppContext.BaseDirectory, update.BinRevision), ct)) throw new IncompatiblePackageException();
            }
            else if (!UpdateFiles.ValidPortable(files, update.BinRevision))
                throw new InvalidDataException("Incomplete Portable package.");
            await Task.Run(() => UpdateSpace.BeforeInstall(AppContext.BaseDirectory, work, files.Keys, true), ct);
            ct.ThrowIfCancellationRequested();
            progress?.Report(new(UpdateStage.ReadyToInstall, update.AssetSizeBytes, update.AssetSizeBytes, 0));
            return new(update.LatestVersion, work, sha, update.IsSmallPackage, update.BinRevision);
        }
        catch
        {
            try
            {
                if (new UpdateLedger(work).StagingOnly) TryDeleteDirectory(work);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
            throw;
        }
    }

    internal static string CreateWorkspace()
    {
        // Same volume for atomic replacement. Never elevate a helper from a user-writable TEMP path.
        var work = Path.Combine(AppContext.BaseDirectory, UpdateCoordinator.Prefix + Guid.NewGuid().ToString("N"));
        using var identity = WindowsIdentity.GetCurrent();
        var admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var owner = admin ? new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) : identity.User!;
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.SetOwner(owner);
        acl.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(work).Create(acl);
        UpdateCoordinator.ValidateWorkspace(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), work);
        UpdateLedger.WriteNew(Path.Combine(work, "staging"), true);
        return work;
    }

    public static void Discard(StagedUpdatePackage package)
    {
        UpdateCoordinator.DiscardStaging(package.StageDirectory);
    }

    public static bool CanWriteInstallDirectory(string? directoryPath = null)
    {
        var dir = string.IsNullOrWhiteSpace(directoryPath) ? AppContext.BaseDirectory : directoryPath;
        var probe = Path.Combine(dir, $".nexustun-perm-{Guid.NewGuid():N}.tmp");
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static async Task<string> VerifyPackageAsync(Stream input, string expected, CancellationToken ct)
    {
        var sha = Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
        if (!sha.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SHA-256 verification failed.");
        return sha;
    }

    public static async Task DownloadPortableAsync(UpdateCheckResult release, string destination, int? proxy,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        if (release.GetManualPackage() is not { IsSmallPackage: false } package ||
            !Path.GetExtension(destination).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A verified Portable ZIP is required.");
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await DownloadVerifiedAsync(package, temp, proxy, progress, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, destination, true);
        }
        finally { TryDeleteFile(temp); }
    }

    internal static HttpClientHandler DownloadHandler(int? proxy)
    {
        if (proxy is <= 0 or > 65535) throw new InvalidOperationException("Invalid VPN port.");
        return new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseProxy = proxy.HasValue,
            Proxy = proxy.HasValue ? new WebProxy($"http://127.0.0.1:{proxy.Value}") : null
        };
    }

    private static async Task DownloadVerifiedAsync(UpdateCheckResult package, string destination, int? proxy,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        using var http = new HttpClient(DownloadHandler(proxy)) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"NexusTun/{package.CurrentVersion}");
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NexusTun", "Downloads");
        await DownloadCachedAsync(http, package, cache, destination, progress, ct);
    }

    // Only the digest identifies a resumable download. Never persist signed CDN links.
    internal static async Task DownloadCachedAsync(HttpClient http, UpdateCheckResult package, string cache,
        string destination, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        if (!package.CanAutoUpdate || !IsAllowedInitialDownloadUrl(package.DownloadUrl) ||
            package.ExpectedSha256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit) ||
            package.AssetSizeBytes is < 0 or > MaxPackageSizeBytes)
            throw new InvalidDataException("Untrusted package.");
        UpdateFiles.RejectLink(Path.GetDirectoryName(cache)!);
        Directory.CreateDirectory(cache);
        UpdateFiles.RejectLink(cache);
        UpdateDownloadCache.Prune(cache, DateTime.UtcNow);
        using var entry = new UpdateDownloadCache(cache, hash);
        var size = package.AssetSizeBytes;
        var limit = size > 0 ? size : MaxPackageSizeBytes;
        entry.Consolidate(limit);
        UpdateSpace.BeforeDownload(cache, destination, limit);
        bool corrupt = false;
        try
        {
            await using (var file = new FileStream(entry.Temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true))
            {
                await entry.RestoreAsync(file, limit, ct);
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (size == 0 || file.Length < size)
                            await DownloadFileAsync(http, package.DownloadUrl!, entry, file, size, progress, ct);
                        break;
                    }
                    catch (Exception ex) when (attempt < 2 && !ct.IsCancellationRequested &&
                        ex is not HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone } &&
                        ex is HttpRequestException or OperationCanceledException or HttpIOException)
                    {
                        await Task.Delay(500 * (attempt + 1), ct);
                    }
                }
                progress?.Report(new(UpdateStage.Verifying, file.Length, file.Length, 0));
                file.Position = 0;
                try { await VerifyPackageAsync(file, hash, ct); }
                catch (InvalidDataException) { corrupt = true; throw; }
                file.Position = 0;
                await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                await file.CopyToAsync(output, ct);
                await output.FlushAsync(ct);
            }
        }
        catch (InvalidDataException) when (corrupt)
        {
            entry.Clear();
            throw;
        }
        catch
        {
            entry.KeepProgress();
            throw;
        }
        entry.Clear();
    }

    private static async Task DownloadFileAsync(HttpClient http, string initialUrl, UpdateDownloadCache entry, FileStream fileStream,
        long expectedSize, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct, bool restart = false)
    {
        var offset = restart ? 0 : fileStream.Length;
        fileStream.Position = offset;
        var currentUri = new Uri(initialUrl);
        HttpResponseMessage? response = null;

        for (var redirect = 0; redirect <= MaxRedirects; redirect++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
            if (offset > 0) req.Headers.Range = new(offset, null);
            var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

            if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = resp.Headers.Location;
                resp.Dispose();
                if (location is null)
                    throw new HttpRequestException("Redirect response missing Location header.");

                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                if (!IsAllowedRedirectUri(nextUri))
                    throw new InvalidOperationException($"Blocked redirect to untrusted host: {nextUri.Host}");

                currentUri = nextUri;
                continue;
            }

            response = resp;
            break;
        }

        if (response is null)
            throw new HttpRequestException("Too many redirects while downloading update.");

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
            {
                await DownloadFileAsync(http, initialUrl, entry, fileStream, expectedSize, progress, ct, restart: true);
                return;
            }
            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            long contentLength;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = headers.ContentRange;
                if (offset == 0 || range?.Unit != "bytes" || range.From != offset || range.Length is not long length ||
                    range.To != length - 1 || length <= offset || headers.ContentLength is long count && count != length - offset)
                    throw new InvalidDataException("Invalid resume range.");
                contentLength = length;
            }
            else if (response.StatusCode == HttpStatusCode.OK)
            {
                offset = 0;
                contentLength = headers.ContentLength ?? expectedSize;
            }
            else throw new InvalidDataException("Unexpected download response.");
            if (contentLength > MaxPackageSizeBytes || expectedSize > 0 && contentLength != expectedSize)
                throw new InvalidDataException("Unexpected package size.");
            if (offset == 0)
            {
                await entry.CheckpointAsync(fileStream, ct);
                fileStream.SetLength(0);
                fileStream.Position = 0;
            }
            progress?.Report(new(UpdateStage.Downloading, offset, contentLength, 0));
            await using var netStream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[81920];
            long totalRead = offset;
            var sw = Stopwatch.StartNew();
            var lastReportMs = 0L;
            long checkpoint = offset;

            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            while (true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(60));
                int read;
                try { read = await netStream.ReadAsync(buffer, idle.Token); }
                catch (IOException e) { throw new HttpRequestException("Update download interrupted.", e); }
                if (read <= 0) break;

                totalRead += read;
                if (totalRead > MaxPackageSizeBytes || contentLength > 0 && totalRead > contentLength)
                {
                    fileStream.SetLength(offset);
                    throw new InvalidDataException("Update package exceeded maximum allowed size during download.");
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);

                if (checkpoint == offset || totalRead - checkpoint >= 1024 * 1024)
                {
                    fileStream.Flush(true);
                    checkpoint = totalRead;
                }
                var elapsedMs = sw.ElapsedMilliseconds;
                if (elapsedMs - lastReportMs >= 120 || totalRead == contentLength)
                {
                    lastReportMs = elapsedMs;
                    var speed = elapsedMs > 0 ? (totalRead - offset) * 1000.0 / elapsedMs : 0;
                    progress?.Report(new UpdateDownloadProgress(UpdateStage.Downloading, totalRead, contentLength, speed));
                }
            }

            if (contentLength > 0 && totalRead != contentLength)
                throw new HttpRequestException("The update download ended early.");
            await fileStream.FlushAsync(ct);
            var finalElapsed = Math.Max(sw.ElapsedMilliseconds, 1);
            progress?.Report(new UpdateDownloadProgress(
                UpdateStage.Downloading,
                totalRead,
                contentLength > 0 ? contentLength : totalRead,
                (totalRead - offset) * 1000.0 / finalElapsed));
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
