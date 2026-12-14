using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using GameDock.Services.Platform;

namespace GameDock.Services.GitHub;

/// <summary>
/// Anonymous client for GitHub Releases. The latest tag comes from the <c>github.com/{owner}/{repo}/releases/latest</c>
/// redirect, which is not limited to 60 anonymous API requests an hour; the release itself is read from
/// <c>api.github.com</c> only when its tag is new (and kept on disk, so restarts don't read it again).
/// </summary>
public sealed class GitHubReleaseClient : IGitHubReleaseClient, IDisposable
{
    /// <summary>Pauses between download attempts; one more attempt than there are delays.</summary>
    private static readonly TimeSpan[] DefaultDownloadRetryDelays =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];

    /// <summary>
    /// Download progress is reported at most this often. Network reads return every few KB, and every report is
    /// marshalled to the UI thread and re-formats texts: unthrottled that is thousands of UI updates per installer.
    /// </summary>
    private const long ProgressIntervalMs = 100;

    private const int BufferSize = 81920;

    /// <summary>Suffix of the detached signature published next to a release asset (<c>GameDock-Setup-1.0.0.exe.sig</c>).</summary>
    public const string SignatureSuffix = ".sig";

    /// <summary>A base64 RSA-4096 signature is ~700 bytes: anything much larger is not a signature file.</summary>
    private const int MaxSignatureFileBytes = 16 * 1024;

    /// <summary>API calls: small JSON documents, compressed on the wire.</summary>
    private readonly HttpClient _api;

    /// <summary>
    /// Asset downloads: separate client without automatic decompression, so HTTP range requests (resume) always
    /// address the raw bytes of the file.
    /// </summary>
    private readonly HttpClient _downloads;

    private readonly TimeSpan[] _downloadRetryDelays;

    /// <summary>
    /// Assets are usually uploaded to a release for a while after it is published. Until then a cached answer for the
    /// same tag is revalidated (with <c>If-None-Match</c>, a <c>304</c> is not counted against the rate limit) instead
    /// of trusted, so a release first seen half-uploaded still gets its installer and signature.
    /// </summary>
    internal static readonly TimeSpan ReleaseSettleTime = TimeSpan.FromHours(1);

    private const string ReleaseTagPathMarker = "/releases/tag/";

    /// <summary>Last answer per repository: the tag it belongs to, its <c>ETag</c> and the parsed release.</summary>
    private readonly ReleaseCache _releaseCache;

    private readonly Func<DateTimeOffset> _now;

    public GitHubReleaseClient()
        : this(CreateHandler(DecompressionMethods.All), CreateHandler(DecompressionMethods.None), DefaultDownloadRetryDelays,
            Path.Combine(PlatformInfo.LocalDataFolder, "release-cache.json"))
    {
    }

    /// <summary>Tests: custom transports (no network), short retry pauses, optional cache file and clock.</summary>
    internal GitHubReleaseClient(
        HttpMessageHandler apiHandler,
        HttpMessageHandler downloadHandler,
        TimeSpan[] downloadRetryDelays,
        string? cacheFile = null,
        Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(apiHandler);
        ArgumentNullException.ThrowIfNull(downloadHandler);
        ArgumentNullException.ThrowIfNull(downloadRetryDelays);

        _downloadRetryDelays = downloadRetryDelays;
        _releaseCache = new ReleaseCache(cacheFile);
        _now = now ?? (() => DateTimeOffset.UtcNow);

        var version = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
        // GitHub rejects API requests without a User-Agent.
        var userAgent = new ProductInfoHeaderValue("GameDock", VersionHelper.Normalize(version).ToString());

        // Timeouts are controlled per call with cancellation tokens (downloads may take a while).
        _api = new HttpClient(apiHandler) { Timeout = Timeout.InfiniteTimeSpan };
        _api.DefaultRequestHeaders.UserAgent.Add(userAgent);

        // No automatic decompression, so HTTP range requests (resume) always address the raw bytes of the file.
        _downloads = new HttpClient(downloadHandler) { Timeout = Timeout.InfiniteTimeSpan };
        _downloads.DefaultRequestHeaders.UserAgent.Add(userAgent);
    }

    private static SocketsHttpHandler CreateHandler(DecompressionMethods decompression) => new()
    {
        AutomaticDecompression = decompression,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        ConnectTimeout = TimeSpan.FromSeconds(15)
    };

    public async Task<ReleaseInfo?> GetLatestReleaseAsync(
        string owner,
        string repository,
        Regex installerPattern,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentNullException.ThrowIfNull(installerPattern);

        var cacheKey = $"{owner}/{repository}";
        var patternKey = PatternKey(installerPattern);

        // github.com answers "which tag is latest" without touching the API quota: one HEAD request per app.
        var tag = await FindLatestTagAsync(owner, repository, cancellationToken).ConfigureAwait(false);
        if (tag is null)
        {
            // No published release (yet, or any more).
            _releaseCache.Remove(cacheKey);
            return null;
        }

        // The cached answer is only valid for the same tag and installer pattern.
        var cached = _releaseCache.Get(cacheKey);
        if (cached is not null && (cached.Tag != tag || cached.PatternKey != patternKey))
            cached = null;

        // Same release as last time (also across restarts): no API request at all.
        if (cached is not null && IsSettled(cached))
            return cached.Release;

        var uri = new Uri($"https://api.github.com/repos/{owner}/{repository}/releases/tags/{Uri.EscapeDataString(tag)}");

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (cached?.ETag is { } cachedETag && EntityTagHeaderValue.TryParse(cachedETag, out var etagValue))
            request.Headers.IfNoneMatch.Add(etagValue);

        // Stream the body straight into the deserializer instead of buffering it first.
        using var response = await _api
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        // Unchanged since the last check: no body, no parsing, no rate limit used.
        if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
        {
            _releaseCache.Set(cacheKey, cached with { FetchedAt = _now() });
            return cached.Release;
        }

        // Deleted between the two requests.
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            _releaseCache.Remove(cacheKey);
            return null;
        }

        if (IsRateLimited(response, out var resetsAt))
            throw new GitHubRateLimitException(resetsAt);

        response.EnsureSuccessStatusCode();

        await using var json = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        // Source-generated metadata: no reflection-based serializer warm-up on the first check.
        var dto = await JsonSerializer
            .DeserializeAsync(json, GitHubJsonContext.Default.ReleaseDto, cancellationToken)
            .ConfigureAwait(false);

        var release = ToReleaseInfo(dto, installerPattern);

        _releaseCache.Set(cacheKey, new CachedRelease(
            tag, patternKey, response.Headers.ETag?.ToString(), dto?.PublishedAt, _now(), release));

        return release;
    }

    /// <summary>
    /// Published long enough before it was read that its assets were complete: the cached answer is final for its tag.
    /// </summary>
    private static bool IsSettled(CachedRelease cached) =>
        cached.PublishedAt is not { } published || cached.FetchedAt - published >= ReleaseSettleTime;

    /// <summary>
    /// The tag <c>github.com/{owner}/{repo}/releases/latest</c> redirects to, or <c>null</c> when nothing is published.
    /// </summary>
    private async Task<string?> FindLatestTagAsync(string owner, string repository, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{owner}/{repository}/releases/latest");
        // For JSON github.com answers this URL itself instead of redirecting.
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));

        using var response = await _api
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        if (IsRateLimited(response, out var resetsAt))
            throw new GitHubRateLimitException(resetsAt);

        if ((int)response.StatusCode is >= 300 and < 400)
            return ParseReleaseTag(response.Headers.Location);

        response.EnsureSuccessStatusCode();

        // HttpClient followed the redirect: the final URL is the tag page (or /releases when nothing is published).
        return ParseReleaseTag(response.RequestMessage?.RequestUri);
    }

    /// <summary><c>https://github.com/o/r/releases/tag/v1.2.3</c> → <c>v1.2.3</c>; anything else → <c>null</c>.</summary>
    internal static string? ParseReleaseTag(Uri? location)
    {
        if (location is null)
            return null;

        var path = location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
        var index = path.LastIndexOf(ReleaseTagPathMarker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return null;

        var tag = Uri.UnescapeDataString(path[(index + ReleaseTagPathMarker.Length)..].TrimEnd('/'));
        return tag.Length == 0 || tag.Contains('/') ? null : tag;
    }

    private static ReleaseInfo? ToReleaseInfo(ReleaseDto? release, Regex installerPattern)
    {
        if (release is null || release.Draft || release.Prerelease ||
            !VersionHelper.TryParseTag(release.TagName, out var version))
            return null;

        Uri.TryCreate(release.HtmlUrl, UriKind.Absolute, out var pageUrl);

        return new ReleaseInfo(
            version,
            release.TagName!,
            release.PublishedAt,
            pageUrl,
            SelectInstaller(release.Assets, installerPattern));
    }

    private static string PatternKey(Regex pattern) => $"{(int)pattern.Options}:{pattern}";

    public Task<string> DownloadAsync(
        ReleaseAsset asset,
        string folder,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        DownloadAsync(asset, folder, progress, signatureVerifier: null, cancellationToken);

    public async Task<string> DownloadAsync(
        ReleaseAsset asset,
        string folder,
        IProgress<DownloadProgress>? progress,
        ISignatureVerifier? signatureVerifier,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        // The few-hundred-byte signature is fetched first: an unsigned or tampered release then fails before the
        // installer itself is downloaded.
        byte[]? signature = null;
        if (signatureVerifier is not null)
        {
            var signatureUrl = asset.SignatureUrl ?? throw new InvalidDataException(
                $"{asset.Name} is not signed ({asset.Name}{SignatureSuffix} is missing from the release).");
            signature = await DownloadSignatureAsync(signatureUrl, cancellationToken).ConfigureAwait(false);
        }

        Directory.CreateDirectory(folder);
        var targetPath = Path.Combine(folder, Path.GetFileName(asset.Name));
        var partialPath = targetPath + ".part";

        // Never resume from a leftover of an earlier, unrelated download.
        TryDelete(partialPath);

        // SHA-256 is computed while the bytes arrive, so the file is not read back from disk to be verified
        // (neither for GitHub's digest nor for the signature).
        using var hash = asset.Sha256 is null && signature is null ? null : new Sha256Tracker();

        try
        {
            await WithRetriesAsync(
                    asset.Name,
                    () => DownloadToFileAsync(asset, partialPath, hash, progress, cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);

            Verify(partialPath, asset, hash, signatureVerifier, signature);

            File.Move(partialPath, targetPath, overwrite: true);
            return targetPath;
        }
        catch
        {
            TryDelete(partialPath);
            throw;
        }
    }

    /// <summary>
    /// Runs <paramref name="attempt"/>, repeating it after the configured pauses while it fails with
    /// <see cref="IsTransientDownloadError"/>.
    /// </summary>
    private async Task WithRetriesAsync(string name, Func<Task> attempt, CancellationToken cancellationToken)
    {
        for (var number = 1; ; number++)
        {
            try
            {
                await attempt().ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (number < _downloadRetryDelays.Length + 1 &&
                                       IsTransientDownloadError(ex, cancellationToken))
            {
                // GitHub's release CDN regularly answers 502/503/504 for a short while (especially right
                // after an asset is published) or drops the connection: wait and continue where we stopped.
                Debug.WriteLine($"Download attempt {number} of {name} failed: {ex.Message}");
                await Task.Delay(_downloadRetryDelays[number - 1], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Downloads and decodes a base64 <c>.sig</c> file.</summary>
    private async Task<byte[]> DownloadSignatureAsync(Uri url, CancellationToken cancellationToken)
    {
        byte[]? content = null;
        await WithRetriesAsync(
                Path.GetFileName(url.AbsolutePath),
                async () =>
                {
                    using var response = await _downloads
                        .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                        .ConfigureAwait(false);
                    EnsureDownloadSucceeded(response);

                    if (response.Content.Headers.ContentLength > MaxSignatureFileBytes)
                        throw new InvalidDataException("The update signature file is too large.");

                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    using var buffer = new MemoryStream();
                    // Bounded copy: never buffer an unexpectedly large body.
                    var chunk = new byte[1024];
                    int read;
                    while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        if (buffer.Length + read > MaxSignatureFileBytes)
                            throw new InvalidDataException("The update signature file is too large.");
                        buffer.Write(chunk, 0, read);
                    }

                    content = buffer.ToArray();
                },
                cancellationToken)
            .ConfigureAwait(false);

        return DecodeSignature(content!);
    }

    /// <summary>The <c>.sig</c> file is the base64 signature, optionally surrounded by whitespace / a newline.</summary>
    internal static byte[] DecodeSignature(ReadOnlySpan<byte> content)
    {
        var text = System.Text.Encoding.ASCII.GetString(content).Trim();
        try
        {
            var signature = Convert.FromBase64String(text);
            if (signature.Length > 0)
                return signature;
        }
        catch (FormatException)
        {
        }

        throw new InvalidDataException("The update signature file is not valid base64.");
    }

    /// <summary>
    /// Downloads <paramref name="asset"/> into <paramref name="path"/>, resuming with an HTTP range request
    /// when the file already holds part of it and the server supports ranges.
    /// </summary>
    private async Task DownloadToFileAsync(
        ReleaseAsset asset,
        string path,
        Sha256Tracker? hash,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var existing = File.Exists(path) ? new FileInfo(path).Length : 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
        if (existing > 0)
            request.Headers.Range = new RangeHeaderValue(existing, null);

        using var response = await _downloads
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        // The previous attempt already received the whole file.
        if (existing > 0 && existing == asset.Size &&
            response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            if (hash is not null && hash.Length != existing)
                await hash.RebuildAsync(path, cancellationToken).ConfigureAwait(false);
            return;
        }

        EnsureDownloadSucceeded(response);

        // Server ignored the range (200 instead of 206): start over.
        var resume = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        var received = resume ? existing : 0;
        var total = asset.Size > 0
            ? asset.Size
            : response.Content.Headers.ContentLength is { } length ? length + received : 0;

        if (hash is not null)
        {
            if (!resume)
                hash.Reset();
            else if (hash.Length != received)
                // Rare: the bytes on disk and the running hash got out of step (e.g. a write failed halfway).
                await hash.RebuildAsync(path, cancellationToken).ConfigureAwait(false);
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(
            path, resume ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);

        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var lastReport = Environment.TickCount64;
            progress?.Report(new DownloadProgress(received, total));

            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                hash?.Append(buffer.AsSpan(0, read));
                received += read;

                if (progress is not null)
                {
                    var now = Environment.TickCount64;
                    if (now - lastReport >= ProgressIntervalMs)
                    {
                        lastReport = now;
                        progress.Report(new DownloadProgress(received, total));
                    }
                }
            }

            // Always end on the exact final value.
            progress?.Report(new DownloadProgress(received, total));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void EnsureDownloadSucceeded(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        var code = (int)response.StatusCode;
        var message = code >= 500
            ? $"GitHub's download server is not responding ({code} {response.ReasonPhrase}). Please try again in a few minutes."
            : $"Download failed: {code} {response.ReasonPhrase}.";

        throw new HttpRequestException(message, null, response.StatusCode);
    }

    /// <summary>Server-side hiccups and dropped connections that are worth another attempt.</summary>
    private static bool IsTransientDownloadError(Exception ex, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return false;

        return ex switch
        {
            HttpRequestException { StatusCode: null } => true, // DNS / connection failure
            HttpRequestException { StatusCode: { } status } =>
                status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500,
            HttpIOException => true, // connection closed while reading the body
            IOException { InnerException: SocketException } => true,
            _ => false
        };
    }

    public void Dispose()
    {
        _api.Dispose();
        _downloads.Dispose();
    }

    private static bool IsRateLimited(HttpResponseMessage response, out DateTimeOffset? resetsAt)
    {
        resetsAt = null;
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
            return false;

        if (!response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining) ||
            remaining.FirstOrDefault() != "0")
            return response.StatusCode == HttpStatusCode.TooManyRequests;

        if (response.Headers.TryGetValues("x-ratelimit-reset", out var reset) &&
            long.TryParse(reset.FirstOrDefault(), out var seconds))
            resetsAt = DateTimeOffset.FromUnixTimeSeconds(seconds);

        return true;
    }

    private static void Verify(
        string path,
        ReleaseAsset asset,
        Sha256Tracker? hash,
        ISignatureVerifier? signatureVerifier,
        byte[]? signature)
    {
        var length = new FileInfo(path).Length;
        if (asset.Size > 0 && length != asset.Size)
            throw new InvalidDataException($"Downloaded file has {length} bytes, expected {asset.Size}.");

        if (hash is null)
            return;

        if (hash.Length != length)
            throw new InvalidDataException("Downloaded file failed the SHA-256 check.");

        // One digest, computed during the download, serves both checks.
        var digest = hash.GetHashAndReset();

        if (asset.Sha256 is not null &&
            !string.Equals(Convert.ToHexStringLower(digest), asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Downloaded file failed the SHA-256 check.");

        if (signatureVerifier is not null && !signatureVerifier.VerifySha256(digest, signature!))
            throw new InvalidDataException(
                "Downloaded file failed the signature check: it was not published by the App Launcher release workflow.");
    }

    private static ReleaseAsset? SelectInstaller(IReadOnlyList<AssetDto>? assets, Regex pattern)
    {
        var asset = assets?.FirstOrDefault(a => a.Name is not null && pattern.IsMatch(a.Name));
        if (asset is null || !Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var url))
            return null;

        var name = Path.GetFileName(asset.Name!);
        return new ReleaseAsset(name, url, asset.Size, ParseSha256(asset.Digest), FindSignature(assets!, asset.Name!));
    }

    /// <summary>URL of <c>&lt;installer&gt;.sig</c> among the release assets, if the release is signed.</summary>
    private static Uri? FindSignature(IReadOnlyList<AssetDto> assets, string installerName)
    {
        foreach (var candidate in assets)
        {
            var name = candidate.Name;
            if (name is not null &&
                name.Length == installerName.Length + SignatureSuffix.Length &&
                name.StartsWith(installerName, StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(SignatureSuffix, StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(candidate.BrowserDownloadUrl, UriKind.Absolute, out var url))
                return url;
        }

        return null;
    }

    /// <summary>GitHub publishes asset digests as <c>sha256:&lt;hex&gt;</c>.</summary>
    private static string? ParseSha256(string? digest)
    {
        const string prefix = "sha256:";
        return digest is not null && digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? digest[prefix.Length..]
            : null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not delete {path}: {ex.Message}");
        }
    }

    /// <summary>Running SHA-256 of the bytes written to the partial file.</summary>
    private sealed class Sha256Tracker : IDisposable
    {
        private IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        /// <summary>Number of bytes hashed so far.</summary>
        public long Length { get; private set; }

        public void Append(ReadOnlySpan<byte> data)
        {
            _hash.AppendData(data);
            Length += data.Length;
        }

        public void Reset()
        {
            _hash.Dispose();
            _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Length = 0;
        }

        /// <summary>Re-hashes what is on disk (only needed when a resumed download lost track).</summary>
        public async Task RebuildAsync(string path, CancellationToken cancellationToken)
        {
            Reset();

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                int read;
                while ((read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
                    Append(buffer.AsSpan(0, read));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>SHA-256 of everything appended.</summary>
        public byte[] GetHashAndReset()
        {
            var digest = _hash.GetHashAndReset();
            Length = 0;
            return digest;
        }

        public void Dispose() => _hash.Dispose();
    }
}

// ===== GitHub API payload (only the fields we use) =====

internal sealed record ReleaseDto(
    string? TagName,
    string? HtmlUrl,
    bool Draft,
    bool Prerelease,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<AssetDto>? Assets);

internal sealed record AssetDto(
    string? Name,
    string? BrowserDownloadUrl,
    long Size,
    string? Digest);

/// <summary>Compile-time JSON metadata for the GitHub payload (snake_case properties).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ReleaseDto))]
[JsonSerializable(typeof(Dictionary<string, CachedRelease>))]
internal sealed partial class GitHubJsonContext : JsonSerializerContext;
