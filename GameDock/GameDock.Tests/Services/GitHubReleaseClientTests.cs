using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using GameDock.Services.GitHub;
using GameDock.Services.Updates;
using GameDock.Tests.Support;

namespace GameDock.Tests.Services;

public class GitHubReleaseClientTests : IDisposable
{
    private static readonly Regex InstallerPattern = new(@"^App-Setup-.*\.exe$");
    private static readonly TimeSpan[] NoDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];

    private readonly StubHttpMessageHandler _api = new();
    private readonly StubHttpMessageHandler _downloads = new();
    private readonly GitHubReleaseClient _client;
    private readonly TempDirectory _temp = new();

    public GitHubReleaseClientTests()
    {
        _client = new GitHubReleaseClient(_api, _downloads, NoDelays);
    }

    public void Dispose()
    {
        _client.Dispose();
        _temp.Dispose();
    }

    private static string ReleaseJson(
        string tag = "v1.2.3",
        bool draft = false,
        bool prerelease = false,
        string publishedAt = "2026-11-01T10:00:00Z",
        string assets = """
            [
              { "name": "Source.zip", "browser_download_url": "https://example.com/Source.zip", "size": 1, "digest": null },
              { "name": "App-Setup-1.2.3.exe", "browser_download_url": "https://example.com/App-Setup-1.2.3.exe", "size": 1234, "digest": "sha256:ABCDEF" }
            ]
            """) => $$"""
        {
          "tag_name": "{{tag}}",
          "html_url": "https://github.com/owner/repo/releases/tag/{{tag}}",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "published_at": "{{publishedAt}}",
          "assets": {{assets}}
        }
        """;

    // ===== GetLatestReleaseAsync =====

    private const string LatestUrl = "https://github.com/owner/repo/releases/latest";
    private const string ApiUrl = "https://api.github.com/repos/owner/repo/releases/tags/v1.2.3";

    /// <summary>github.com/owner/repo/releases/latest → .../releases/tag/<paramref name="tag"/>.</summary>
    private static Func<HttpRequestMessage, HttpResponseMessage> Redirect(string tag = "v1.2.3") => request =>
        new HttpResponseMessage(HttpStatusCode.Found)
        {
            // "/owner/repo/releases/latest" → "/owner/repo/releases/tag/<tag>"
            Headers = { Location = new Uri(request.RequestUri!, $"{string.Concat(request.RequestUri!.Segments[..3])}releases/tag/{tag}") }
        };

    /// <summary>The redirect, then the release from the API.</summary>
    private void Publish(string json, string tag = "v1.2.3") => _api.Enqueue(Redirect(tag)).Enqueue(HttpStatusCode.OK, json);

    [Fact]
    public async Task GetLatestRelease_ParsesReleaseAndSelectsInstaller()
    {
        Publish(ReleaseJson());

        var release = await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.NotNull(release);
        Assert.Equal(new Version(1, 2, 3), release.Version);
        Assert.Equal("v1.2.3", release.TagName);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero), release.PublishedAt);
        Assert.Equal("https://github.com/owner/repo/releases/tag/v1.2.3", release.PageUrl?.AbsoluteUri);

        var installer = Assert.IsType<ReleaseAsset>(release.Installer);
        Assert.Equal("App-Setup-1.2.3.exe", installer.Name);
        Assert.Equal("https://example.com/App-Setup-1.2.3.exe", installer.DownloadUrl.AbsoluteUri);
        Assert.Equal(1234, installer.Size);
        Assert.Equal("ABCDEF", installer.Sha256);
    }

    [Fact]
    public async Task GetLatestRelease_ReadsTheTagFromTheRedirect_ThenThatReleaseFromTheApi()
    {
        Publish(ReleaseJson());

        await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.Equal(2, _api.Requests.Count);
        var probe = _api.Requests[0];
        Assert.Equal(HttpMethod.Head, probe.Method);
        Assert.Equal(LatestUrl, probe.RequestUri?.AbsoluteUri);
        // For JSON github.com answers /releases/latest itself instead of redirecting to the tag.
        Assert.Contains(probe.Headers.Accept, h => h.MediaType == "text/html");

        var request = _api.Requests[1];
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(ApiUrl, request.RequestUri?.AbsoluteUri);
        Assert.Contains(request.Headers.Accept, h => h.MediaType == "application/vnd.github+json");
        Assert.True(request.Headers.Contains("X-GitHub-Api-Version"));
        Assert.Contains(request.Headers.UserAgent, p => p.Product?.Name == "GameDock");
    }

    [Fact]
    public async Task GetLatestRelease_FollowedRedirect_TagIsReadFromTheFinalUrl()
    {
        _api.Enqueue(request =>
        {
            // What HttpClient does on its own: the final response carries the redirected request.
            request.RequestUri = new Uri("https://github.com/owner/repo/releases/tag/v1.2.3");
            return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
        });
        _api.Enqueue(HttpStatusCode.OK, ReleaseJson());

        var release = await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.Equal("v1.2.3", release?.TagName);
        Assert.Equal(ApiUrl, _api.Requests[1].RequestUri?.AbsoluteUri);
    }

    [Fact]
    public async Task GetLatestRelease_NoMatchingAsset_ReturnsReleaseWithoutInstaller()
    {
        Publish(ReleaseJson(assets: """
            [ { "name": "App-1.2.3-linux-x64.tar.gz", "browser_download_url": "https://example.com/a.tar.gz", "size": 5 } ]
            """));

        var release = await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.NotNull(release);
        Assert.Null(release.Installer);
    }

    [Fact]
    public async Task GetLatestRelease_AssetWithoutDigestOrValidUrl_IsHandled()
    {
        Publish(ReleaseJson(assets: """
            [ { "name": "App-Setup-1.exe", "browser_download_url": "https://example.com/App-Setup-1.exe", "size": 5, "digest": "md5:123" } ]
            """));
        Publish(ReleaseJson(assets: """
            [ { "name": "App-Setup-1.exe", "browser_download_url": "not a url", "size": 5 } ]
            """));

        var withoutSha = await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);
        var badUrl = await _client.GetLatestReleaseAsync("owner", "other-repo", InstallerPattern);

        Assert.Null(withoutSha?.Installer?.Sha256);
        Assert.NotNull(withoutSha?.Installer);
        Assert.Null(badUrl?.Installer);
    }

    [Fact]
    public async Task GetLatestRelease_NotFound_ReturnsNull()
    {
        _api.Enqueue(HttpStatusCode.NotFound);

        Assert.Null(await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
        Assert.Single(_api.Requests);
    }

    [Fact]
    public async Task GetLatestRelease_NothingPublished_RedirectsToReleases_ReturnsNullWithoutApiRequest()
    {
        _api.Enqueue(_ => new HttpResponseMessage(HttpStatusCode.Found)
            { Headers = { Location = new Uri("https://github.com/owner/repo/releases") } });

        Assert.Null(await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
        Assert.Single(_api.Requests);
    }

    [Fact]
    public async Task GetLatestRelease_ReleaseDeletedBetweenTheRequests_ReturnsNull()
    {
        _api.Enqueue(Redirect()).Enqueue(HttpStatusCode.NotFound);

        Assert.Null(await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
    }

    [Theory]
    [InlineData("v1.2.3", true, false)]
    [InlineData("v1.2.3", false, true)]
    [InlineData("nightly", false, false)]
    public async Task GetLatestRelease_DraftPrereleaseOrInvalidTag_ReturnsNull(string tag, bool draft, bool prerelease)
    {
        Publish(ReleaseJson(tag, draft, prerelease), tag);

        Assert.Null(await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
    }

    [Fact]
    public async Task GetLatestRelease_RateLimited_ThrowsWithResetTime()
    {
        var reset = DateTimeOffset.UtcNow.AddMinutes(20);
        _api.Enqueue(Redirect()).Enqueue(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.Add("x-ratelimit-remaining", "0");
            response.Headers.Add("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString());
            return response;
        });

        var ex = await Assert.ThrowsAsync<GitHubRateLimitException>(
            () => _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));

        Assert.Equal(reset.ToUnixTimeSeconds(), ex.ResetsAt?.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task GetLatestRelease_TooManyRequests_ThrowsRateLimit()
    {
        _api.Enqueue(Redirect()).Enqueue(HttpStatusCode.TooManyRequests);

        var ex = await Assert.ThrowsAsync<GitHubRateLimitException>(
            () => _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));

        Assert.Null(ex.ResetsAt);
    }

    [Fact]
    public async Task GetLatestRelease_ProbeTooManyRequests_ThrowsRateLimit()
    {
        _api.Enqueue(HttpStatusCode.TooManyRequests);

        await Assert.ThrowsAsync<GitHubRateLimitException>(
            () => _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task GetLatestRelease_OtherErrors_ThrowHttpRequestException(HttpStatusCode status)
    {
        _api.Enqueue(Redirect()).Enqueue(status);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(
            () => _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));

        Assert.IsNotType<GitHubRateLimitException>(ex);
        Assert.Equal(status, ex.StatusCode);
    }

    [Fact]
    public async Task GetLatestRelease_ProbeServerError_ThrowsHttpRequestException()
    {
        _api.Enqueue(HttpStatusCode.BadGateway);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(
            () => _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));

        Assert.Equal(HttpStatusCode.BadGateway, ex.StatusCode);
    }

    [Fact]
    public async Task GetLatestRelease_ValidatesArguments()
    {
        await Assert.ThrowsAnyAsync<ArgumentException>(() => _client.GetLatestReleaseAsync("", "repo", InstallerPattern));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => _client.GetLatestReleaseAsync("owner", " ", InstallerPattern));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _client.GetLatestReleaseAsync("owner", "repo", null!));
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task GetLatestRelease_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern, cts.Token));
    }

    [Theory]
    [InlineData("https://github.com/owner/repo/releases/tag/v1.0.87", "v1.0.87")]
    [InlineData("https://github.com/owner/repo/releases/tag/v1.0.87/", "v1.0.87")]
    [InlineData("/owner/repo/releases/tag/1.2.3", "1.2.3")]
    [InlineData("https://github.com/owner/repo/releases", null)]
    [InlineData("https://github.com/owner/repo/releases/tag/", null)]
    public void ParseReleaseTag_ReadsTheTagFromTheRedirect(string location, string? expected) =>
        Assert.Equal(expected, GitHubReleaseClient.ParseReleaseTag(new Uri(location, UriKind.RelativeOrAbsolute)));

    // ===== GetLatestReleaseAsync: cached releases =====

    private static Func<HttpRequestMessage, HttpResponseMessage> WithETag(string etag, string body) => _ =>
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    };

    private static HttpResponseMessage NotModified(HttpRequestMessage _) => new(HttpStatusCode.NotModified);

    [Fact]
    public async Task GetLatestRelease_SameTag_ReusesTheReleaseWithoutApiRequest()
    {
        // The 60 requests/hour API is asked once per release, not once per check.
        Publish(ReleaseJson());
        _api.Enqueue(Redirect());

        var first = await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);
        var second = await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(3, _api.Requests.Count);
        Assert.Equal(HttpMethod.Head, _api.Requests[2].Method);
    }

    [Fact]
    public async Task GetLatestRelease_NewTag_ReadsTheNewRelease()
    {
        Publish(ReleaseJson("v1.2.3"));
        Publish(ReleaseJson("v1.2.4"), "v1.2.4");

        await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);
        var changed = await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.Equal(new Version(1, 2, 4), changed?.Version);
        Assert.Equal("https://api.github.com/repos/owner/repo/releases/tags/v1.2.4", _api.Requests[3].RequestUri?.AbsoluteUri);
    }

    [Fact]
    public async Task GetLatestRelease_FreshRelease_IsRevalidatedWithETag_AndReusedOn304()
    {
        // Read minutes after publishing: assets may still be uploading, so the same tag is asked again (304 is free).
        var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        using var client = new GitHubReleaseClient(_api, _downloads, NoDelays, now: () => now);
        _api.Enqueue(Redirect()).Enqueue(WithETag("\"v1\"", ReleaseJson(publishedAt: "2026-12-14T11:55:00Z")));
        _api.Enqueue(Redirect()).Enqueue(NotModified);

        var first = await client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);
        var second = await client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Empty(_api.Requests[1].Headers.IfNoneMatch);
        Assert.Equal("\"v1\"", Assert.Single(_api.Requests[3].Headers.IfNoneMatch).Tag);
    }

    [Fact]
    public async Task GetLatestRelease_FreshRelease_PicksUpAssetsUploadedLater()
    {
        var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        using var client = new GitHubReleaseClient(_api, _downloads, NoDelays, now: () => now);
        _api.Enqueue(Redirect()).Enqueue(HttpStatusCode.OK, ReleaseJson(publishedAt: "2026-12-14T11:59:00Z", assets: "[]"));
        _api.Enqueue(Redirect()).Enqueue(HttpStatusCode.OK, ReleaseJson(publishedAt: "2026-12-14T11:59:00Z"));

        Assert.Null((await client.GetLatestReleaseAsync("owner", "repo", InstallerPattern))?.Installer);
        Assert.NotNull((await client.GetLatestReleaseAsync("owner", "repo", InstallerPattern))?.Installer);
    }

    [Fact]
    public async Task GetLatestRelease_IgnoredRelease_IsCachedToo()
    {
        Publish(ReleaseJson("nightly"), "nightly");
        _api.Enqueue(Redirect("nightly"));

        Assert.Null(await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
        Assert.Null(await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
        Assert.Equal(3, _api.Requests.Count);
    }

    [Fact]
    public async Task GetLatestRelease_CacheIsPerRepositoryAndInstallerPattern()
    {
        Publish(ReleaseJson());
        _api.Enqueue(Redirect()).Enqueue(HttpStatusCode.OK, ReleaseJson());
        _api.Enqueue(Redirect()).Enqueue(HttpStatusCode.OK, ReleaseJson());

        await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);
        await _client.GetLatestReleaseAsync("owner", "other-repo", InstallerPattern);
        var otherPattern = await _client.GetLatestReleaseAsync("owner", "repo", new Regex(@"^Other-.*\.exe$"));

        Assert.Equal(6, _api.Requests.Count);
        Assert.Null(otherPattern?.Installer);
    }

    [Fact]
    public async Task GetLatestRelease_NothingPublished_ClearsTheCachedRelease()
    {
        Publish(ReleaseJson());
        _api.Enqueue(HttpStatusCode.NotFound);
        Publish(ReleaseJson());

        await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);
        Assert.Null(await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
        Assert.NotNull(await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));

        Assert.Equal(5, _api.Requests.Count);
    }

    [Fact]
    public async Task GetLatestRelease_NotModifiedWithoutCachedRelease_Throws()
    {
        _api.Enqueue(Redirect()).Enqueue(NotModified);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
    }

    [Fact]
    public async Task GetLatestRelease_CacheFile_SurvivesARestart()
    {
        var file = Path.Combine(_temp.Path, "cache", "release-cache.json");
        _api.Enqueue(Redirect()).Enqueue(WithETag("\"v1\"", ReleaseJson(assets: """
            [
              { "name": "App-Setup-1.2.3.exe", "browser_download_url": "https://example.com/App-Setup-1.2.3.exe", "size": 1234, "digest": "sha256:ABCDEF" },
              { "name": "App-Setup-1.2.3.exe.sig", "browser_download_url": "https://example.com/App-Setup-1.2.3.exe.sig", "size": 96 }
            ]
            """)));

        ReleaseInfo? first;
        using (var client = new GitHubReleaseClient(_api, _downloads, NoDelays, file))
            first = await client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        _api.Enqueue(Redirect());
        using var restarted = new GitHubReleaseClient(_api, _downloads, NoDelays, file);
        var second = await restarted.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.Equal(3, _api.Requests.Count); // HEAD + API, then only HEAD after the restart
    }

    [Fact]
    public async Task GetLatestRelease_DamagedCacheFile_IsIgnored()
    {
        var file = Path.Combine(_temp.Path, "release-cache.json");
        await File.WriteAllTextAsync(file, "{ not json");
        using var client = new GitHubReleaseClient(_api, _downloads, NoDelays, file);
        Publish(ReleaseJson());

        Assert.NotNull(await client.GetLatestReleaseAsync("owner", "repo", InstallerPattern));
        Assert.Contains("v1.2.3", await File.ReadAllTextAsync(file));
    }

    // ===== DownloadAsync =====

    private static byte[] Payload(int length)
    {
        var bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        return bytes;
    }

    private static ReleaseAsset Asset(byte[] payload, bool withSha = true, long? size = null) => new(
        "App-Setup-1.2.3.exe",
        new Uri("https://example.com/App-Setup-1.2.3.exe"),
        size ?? payload.Length,
        withSha ? Convert.ToHexStringLower(SHA256.HashData(payload)) : null);

    [Fact]
    public async Task Download_WritesVerifiedFileAndReportsFinalProgress()
    {
        var payload = Payload(300_000);
        _downloads.EnqueueBytes(HttpStatusCode.OK, payload);
        var progress = new RecordingProgress();

        var path = await _client.DownloadAsync(Asset(payload), _temp.Combine("dl"), progress);

        Assert.Equal(_temp.Combine("dl", "App-Setup-1.2.3.exe"), path);
        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(path + ".part"));
        Assert.Equal(new DownloadProgress(payload.Length, payload.Length), progress.Reports[^1]);
        Assert.Equal(0, progress.Reports[0].BytesReceived);
    }

    [Fact]
    public async Task Download_ShaIsCheckedCaseInsensitively()
    {
        var payload = Payload(1000);
        _downloads.EnqueueBytes(HttpStatusCode.OK, payload);
        var asset = Asset(payload) with { Sha256 = Convert.ToHexString(SHA256.HashData(payload)) };

        var path = await _client.DownloadAsync(asset, _temp.Path, progress: null);

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Download_WithoutShaOrSize_StillSucceeds()
    {
        var payload = Payload(1000);
        _downloads.EnqueueBytes(HttpStatusCode.OK, payload);
        var progress = new RecordingProgress();

        var path = await _client.DownloadAsync(Asset(payload, withSha: false, size: 0), _temp.Path, progress);

        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.Equal(payload.Length, progress.Reports[^1].TotalBytes);
    }

    [Fact]
    public async Task Download_ShaMismatch_ThrowsAndLeavesNoFiles()
    {
        var payload = Payload(1000);
        _downloads.EnqueueBytes(HttpStatusCode.OK, payload);
        var asset = Asset(payload) with { Sha256 = new string('0', 64) };

        await Assert.ThrowsAsync<InvalidDataException>(() => _client.DownloadAsync(asset, _temp.Path, null));

        Assert.Empty(Directory.GetFiles(_temp.Path));
    }

    [Fact]
    public async Task Download_SizeMismatch_ThrowsAndLeavesNoFiles()
    {
        var payload = Payload(1000);
        _downloads.EnqueueBytes(HttpStatusCode.OK, payload);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _client.DownloadAsync(Asset(payload, withSha: false, size: 999), _temp.Path, null));

        Assert.Empty(Directory.GetFiles(_temp.Path));
    }

    [Fact]
    public async Task Download_RetriesTransientServerErrors()
    {
        var payload = Payload(1000);
        _downloads
            .Enqueue(HttpStatusCode.BadGateway)
            .EnqueueException(new HttpRequestException("connection refused"))
            .Enqueue(HttpStatusCode.ServiceUnavailable)
            .EnqueueBytes(HttpStatusCode.OK, payload);

        var path = await _client.DownloadAsync(Asset(payload), _temp.Path, null);

        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.Equal(4, _downloads.Requests.Count);
    }

    [Fact]
    public async Task Download_GivesUpAfterLastRetry()
    {
        var payload = Payload(10);
        for (var i = 0; i < NoDelays.Length + 1; i++)
            _downloads.Enqueue(HttpStatusCode.ServiceUnavailable);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => _client.DownloadAsync(Asset(payload), _temp.Path, null));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
        Assert.Contains("not responding", ex.Message);
        Assert.Equal(NoDelays.Length + 1, _downloads.Requests.Count);
        Assert.Empty(Directory.GetFiles(_temp.Path));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Download_ClientErrors_AreNotRetried(HttpStatusCode status)
    {
        _downloads.Enqueue(status);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => _client.DownloadAsync(Asset(Payload(10)), _temp.Path, null));

        Assert.Equal(status, ex.StatusCode);
        Assert.Single(_downloads.Requests);
    }

    [Fact]
    public async Task Download_ResumesWithRangeRequestAfterDroppedConnection()
    {
        var payload = Payload(200_000);
        const int firstPart = 70_000;

        _downloads
            .Enqueue(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FailingStream(payload.AsMemory(0, firstPart).ToArray()))
            })
            .Enqueue(request =>
            {
                var from = (int)request.Headers.Range!.Ranges.Single().From!.Value;
                return new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(payload, from, payload.Length - from)
                };
            });

        var path = await _client.DownloadAsync(Asset(payload), _temp.Path, null);

        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.Null(_downloads.Requests[0].Headers.Range);
        Assert.Equal(firstPart, _downloads.Requests[1].Headers.Range?.Ranges.Single().From);
    }

    [Fact]
    public async Task Download_ServerIgnoringRange_StartsOver()
    {
        var payload = Payload(50_000);
        _downloads
            .Enqueue(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FailingStream(payload.AsMemory(0, 10_000).ToArray()))
            })
            .EnqueueBytes(HttpStatusCode.OK, payload); // 200 with the whole file instead of 206

        var path = await _client.DownloadAsync(Asset(payload), _temp.Path, null);

        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Download_IgnoresLeftoverPartialFile()
    {
        var payload = Payload(1000);
        await File.WriteAllBytesAsync(_temp.Combine("App-Setup-1.2.3.exe.part"), Payload(400));
        _downloads.EnqueueBytes(HttpStatusCode.OK, payload);

        var path = await _client.DownloadAsync(Asset(payload), _temp.Path, null);

        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.Null(Assert.Single(_downloads.Requests).Headers.Range);
    }

    [Fact]
    public async Task Download_StripsDirectoriesFromAssetName()
    {
        var payload = Payload(100);
        _downloads.EnqueueBytes(HttpStatusCode.OK, payload);
        var asset = Asset(payload) with { Name = "../../evil.exe" };

        var path = await _client.DownloadAsync(asset, _temp.Path, null);

        Assert.Equal(_temp.Combine("evil.exe"), path);
    }

    [Fact]
    public async Task Download_Cancelled_IsNotRetriedAndCleansUp()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _client.DownloadAsync(Asset(Payload(10)), _temp.Path, null, cts.Token));

        Assert.Empty(Directory.GetFiles(_temp.Path));
    }

    // ===== Signed downloads =====

    private static readonly Uri SignatureUrl = new("https://example.com/App-Setup-1.2.3.exe.sig");

    private static ReleaseAsset SignedAsset(byte[] payload, bool withSha = true) =>
        Asset(payload, withSha) with { SignatureUrl = SignatureUrl };

    [Fact]
    public async Task GetLatestRelease_SignedRelease_SetsSignatureUrl()
    {
        Publish(ReleaseJson(assets: """
            [
              { "name": "App-Setup-1.2.3.exe", "browser_download_url": "https://example.com/App-Setup-1.2.3.exe", "size": 5 },
              { "name": "App-Setup-1.2.3.EXE.SIG", "browser_download_url": "https://example.com/App-Setup-1.2.3.exe.sig", "size": 96 }
            ]
            """));

        var release = await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.Equal(SignatureUrl, release?.Installer?.SignatureUrl);
    }

    [Theory]
    [InlineData("Source.zip.sig")]          // signature of another asset
    [InlineData("App-Setup-1.2.3.exe.asc")] // not the .sig format
    [InlineData("App-Setup-1.2.3.exe")]     // the installer itself
    public async Task GetLatestRelease_WithoutMatchingSignature_HasNoSignatureUrl(string otherAsset)
    {
        Publish(ReleaseJson(assets: $$"""
            [
              { "name": "App-Setup-1.2.3.exe", "browser_download_url": "https://example.com/App-Setup-1.2.3.exe", "size": 5 },
              { "name": "{{otherAsset}}", "browser_download_url": "https://example.com/other", "size": 96 }
            ]
            """));

        var release = await _client.GetLatestReleaseAsync("owner", "repo", InstallerPattern);

        Assert.NotNull(release?.Installer);
        Assert.Null(release.Installer.SignatureUrl);
    }

    [Fact]
    public async Task Download_ValidSignature_FetchesSignatureFirstAndSucceeds()
    {
        using var signer = new TestSigner();
        var payload = Payload(300_000);
        _downloads
            .Enqueue(HttpStatusCode.OK, signer.SignatureFile(payload) + "\n")
            .EnqueueBytes(HttpStatusCode.OK, payload);

        var path = await _client.DownloadAsync(SignedAsset(payload), _temp.Path, null, signer.Verifier);

        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.Equal(
            [SignatureUrl, new Uri("https://example.com/App-Setup-1.2.3.exe")],
            _downloads.Requests.Select(r => r.RequestUri));
        // The signature file is not kept next to the installer.
        Assert.Equal([path], Directory.GetFiles(_temp.Path));
    }

    [Fact]
    public async Task Download_SignatureIsCheckedEvenWithoutGitHubDigest()
    {
        using var signer = new TestSigner();
        var payload = Payload(1000);
        _downloads
            .Enqueue(HttpStatusCode.OK, signer.SignatureFile(Payload(999)))
            .EnqueueBytes(HttpStatusCode.OK, payload);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(
            () => _client.DownloadAsync(SignedAsset(payload, withSha: false), _temp.Path, null, signer.Verifier));

        Assert.Contains("signature", ex.Message);
        Assert.Empty(Directory.GetFiles(_temp.Path));
    }

    [Fact]
    public async Task Download_SignatureFromAnotherKey_ThrowsAndLeavesNoFiles()
    {
        using var signer = new TestSigner();
        using var attacker = new TestSigner();
        var payload = Payload(1000);
        _downloads
            .Enqueue(HttpStatusCode.OK, attacker.SignatureFile(payload))
            .EnqueueBytes(HttpStatusCode.OK, payload);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _client.DownloadAsync(SignedAsset(payload), _temp.Path, null, signer.Verifier));

        Assert.Empty(Directory.GetFiles(_temp.Path));
    }

    [Fact]
    public async Task Download_UnsignedAssetWithVerifier_ThrowsWithoutDownloading()
    {
        using var signer = new TestSigner();

        var ex = await Assert.ThrowsAsync<InvalidDataException>(
            () => _client.DownloadAsync(Asset(Payload(10)), _temp.Path, null, signer.Verifier));

        Assert.Contains("not signed", ex.Message);
        Assert.Empty(_downloads.Requests);
    }

    [Theory]
    [InlineData("not base64 !")]
    [InlineData("   ")]
    public async Task Download_MalformedSignatureFile_ThrowsBeforeTheInstallerIsDownloaded(string content)
    {
        using var signer = new TestSigner();
        _downloads.Enqueue(HttpStatusCode.OK, content);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => _client.DownloadAsync(SignedAsset(Payload(10)), _temp.Path, null, signer.Verifier));

        Assert.Single(_downloads.Requests);
    }

    [Fact]
    public async Task Download_OversizedSignatureFile_IsRejected()
    {
        using var signer = new TestSigner();
        _downloads.Enqueue(HttpStatusCode.OK, new string('A', 20_000));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(
            () => _client.DownloadAsync(SignedAsset(Payload(10)), _temp.Path, null, signer.Verifier));

        Assert.Contains("too large", ex.Message);
    }

    [Fact]
    public async Task Download_SignatureNotFound_ThrowsWithoutRetrying()
    {
        using var signer = new TestSigner();
        _downloads.Enqueue(HttpStatusCode.NotFound);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(
            () => _client.DownloadAsync(SignedAsset(Payload(10)), _temp.Path, null, signer.Verifier));

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Single(_downloads.Requests);
    }

    [Fact]
    public async Task Download_SignatureTransientError_IsRetried()
    {
        using var signer = new TestSigner();
        var payload = Payload(1000);
        _downloads
            .Enqueue(HttpStatusCode.ServiceUnavailable)
            .Enqueue(HttpStatusCode.OK, signer.SignatureFile(payload))
            .EnqueueBytes(HttpStatusCode.OK, payload);

        var path = await _client.DownloadAsync(SignedAsset(payload), _temp.Path, null, signer.Verifier);

        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
        Assert.Equal(3, _downloads.Requests.Count);
    }

    [Fact]
    public async Task Download_ResumedDownload_IsVerifiedAgainstTheWholeFile()
    {
        using var signer = new TestSigner();
        var payload = Payload(200_000);
        var half = payload.Length / 2;
        _downloads
            .Enqueue(HttpStatusCode.OK, signer.SignatureFile(payload))
            .Enqueue(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FailingStream(payload[..half]))
            })
            .Enqueue(_ => new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(payload[half..])
            });

        var path = await _client.DownloadAsync(SignedAsset(payload), _temp.Path, null, signer.Verifier);

        Assert.Equal(payload, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Download_WithoutVerifier_IgnoresTheSignature()
    {
        var payload = Payload(1000);
        _downloads.EnqueueBytes(HttpStatusCode.OK, payload);

        var path = await _client.DownloadAsync(SignedAsset(payload), _temp.Path, null);

        Assert.True(File.Exists(path));
        Assert.Single(_downloads.Requests);
    }

    [Theory]
    [InlineData("AQID", new byte[] { 1, 2, 3 })]
    [InlineData("  AQID\r\n", new byte[] { 1, 2, 3 })]
    public void DecodeSignature_AcceptsBase64WithWhitespace(string content, byte[] expected)
    {
        Assert.Equal(expected, GitHubReleaseClient.DecodeSignature(System.Text.Encoding.ASCII.GetBytes(content)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("%%%")]
    public void DecodeSignature_RejectsInvalidContent(string content)
    {
        Assert.Throws<InvalidDataException>(
            () => GitHubReleaseClient.DecodeSignature(System.Text.Encoding.ASCII.GetBytes(content)));
    }

    [Fact]
    public async Task Download_ValidatesArguments()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _client.DownloadAsync(null!, _temp.Path, null));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => _client.DownloadAsync(Asset(Payload(1)), " ", null));
    }

    [Fact]
    public void Constructor_ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(() => new GitHubReleaseClient(null!, _downloads, NoDelays));
        Assert.Throws<ArgumentNullException>(() => new GitHubReleaseClient(_api, null!, NoDelays));
        Assert.Throws<ArgumentNullException>(() => new GitHubReleaseClient(_api, _downloads, null!));
    }

    [Fact]
    public void DefaultConstructor_CreatesUsableClient()
    {
        using var client = new GitHubReleaseClient();
        Assert.NotNull(client);
    }

    /// <summary>A fresh ECDSA P-256 key pair: signs like packaging/update-signing.sh, verifies like the app.</summary>
    private sealed class TestSigner : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public TestSigner()
        {
            Verifier = UpdateSignatureVerifier.FromPem(_key.ExportSubjectPublicKeyInfoPem());
        }

        public UpdateSignatureVerifier Verifier { get; }

        /// <summary>Content of the <c>.sig</c> file for <paramref name="data"/>.</summary>
        public string SignatureFile(byte[] data) =>
            Convert.ToBase64String(_key.SignHash(SHA256.HashData(data), DSASignatureFormat.Rfc3279DerSequence));

        public void Dispose()
        {
            Verifier.Dispose();
            _key.Dispose();
        }
    }

    /// <summary>Synchronous <see cref="IProgress{T}"/> (Progress&lt;T&gt; posts to the thread pool).</summary>
    private sealed class RecordingProgress : IProgress<DownloadProgress>
    {
        public List<DownloadProgress> Reports { get; } = [];

        public void Report(DownloadProgress value) => Reports.Add(value);
    }

    /// <summary>Returns <paramref name="data"/>, then fails like a dropped connection.</summary>
    private sealed class FailingStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            Position < Length ? base.Read(buffer, offset, count) : throw new HttpIOException(HttpRequestError.ResponseEnded);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position < Length
                ? base.ReadAsync(buffer, cancellationToken)
                : ValueTask.FromException<int>(new HttpIOException(HttpRequestError.ResponseEnded));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
