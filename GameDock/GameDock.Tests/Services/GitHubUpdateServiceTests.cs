using System.Text.RegularExpressions;
using GameDock.Services.GitHub;
using GameDock.Services.Platform;
using GameDock.Services.Updates;
using GameDock.Tests.Support;

namespace GameDock.Tests.Services;

public class GitHubUpdateServiceTests
{
    private readonly FakeReleaseClient _client = new();
    private readonly GitHubUpdateService _service;

    public GitHubUpdateServiceTests()
    {
        _service = new GitHubUpdateService(_client);
    }

    private static ReleaseAsset Installer => new("GameDock-Setup-9.0.0.exe", new Uri("https://example.com/i.exe"), 10, null);

    private static ReleaseInfo Release(Version version, ReleaseAsset? installer) =>
        new(version, $"v{version}", DateTimeOffset.UtcNow, null, installer);

    [Fact]
    public void CurrentVersion_IsNormalized()
    {
        Assert.Equal(VersionHelper.Normalize(_service.CurrentVersion), _service.CurrentVersion);
    }

    [Fact]
    public void Platform_Flags()
    {
        Assert.Equal(!OperatingSystem.IsWindows(), _service.CanNotifyOnly);
        // The test host is never an Inno Setup install nor an unpacked release archive.
        Assert.False(_service.IsInstalled);
    }

    [Fact]
    public void Linux_ReleaseCopy_InstallsUpdatesItself()
    {
        using var temp = new TempDirectory();
        var app = LinuxReleaseCopy(temp);

        var service = new GitHubUpdateService(_client, () => null, app, updatesInPlace: true);

        Assert.True(service.IsInstalled);
        Assert.False(service.CanNotifyOnly);
    }

    [Fact]
    public void Linux_DevelopmentBuild_OnlyNotifies()
    {
        using var temp = new TempDirectory();
        var app = LinuxReleaseCopy(temp);
        File.Delete(Path.Combine(app, "install.sh"));

        var service = new GitHubUpdateService(_client, () => null, app, updatesInPlace: true);

        Assert.False(service.IsInstalled);
        Assert.Equal(!OperatingSystem.IsWindows(), service.CanNotifyOnly);
    }

    [Fact]
    public void NotLinux_ReleaseFolder_IsNotUpdatedInPlace()
    {
        // macOS (and Windows without the Inno Setup uninstaller): the Linux layout alone does not count.
        using var temp = new TempDirectory();
        var service = new GitHubUpdateService(_client, () => null, LinuxReleaseCopy(temp), updatesInPlace: false);

        Assert.False(service.IsInstalled);
    }

    [Fact]
    public async Task Linux_Download_UnpacksTheArchiveNextToTheApp()
    {
        using var temp = new TempDirectory();
        var app = LinuxReleaseCopy(temp);
        _client.DownloadedPath = ReleaseArchive.Create(temp, temp.Combine("GameDock-9.0.0-linux-x64.tar.gz"),
            new Dictionary<string, string> { ["GameDock"] = "new", ["install.sh"] = "new" });
        var service = new GitHubUpdateService(_client, () => null, app, updatesInPlace: true);

        var staged = await service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null);

        Assert.Equal(Path.Combine(app, ".update", "GameDock"), staged);
        Assert.Equal("new", File.ReadAllText(Path.Combine(staged, "GameDock")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(app, "GameDock")));
    }

    [Fact]
    public async Task Linux_LaunchInstaller_SwapsInTheUpdateAndStartsItAfterUpdate()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new TempDirectory();
        var app = LinuxReleaseCopy(temp);
        _client.DownloadedPath = ReleaseArchive.Create(temp, temp.Combine("GameDock-9.0.0-linux-x64.tar.gz"),
            new Dictionary<string, string> { ["GameDock"] = ReleaseArchive.RecordingExecutable, ["install.sh"] = "new" });
        var service = new GitHubUpdateService(_client, () => null, app, updatesInPlace: true);
        var staged = await service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null);

        service.LaunchInstaller(staged);

        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "install.sh")));
        Assert.False(Directory.Exists(Path.Combine(app, ".update")));

        // The new copy must wait for this one's single-instance lock, not just activate it.
        var started = Path.Combine(app, "started");
        for (var i = 0; i < 100 && !File.Exists(started); i++)
            await Task.Delay(50);
        Assert.Equal(global::GameDock.Program.AfterUpdateArgument, File.ReadAllText(started));
    }

    [Fact]
    public void Linux_CleanupDownloads_RemovesAStagedUpdate()
    {
        using var temp = new TempDirectory();
        var app = LinuxReleaseCopy(temp);
        Directory.CreateDirectory(Path.Combine(app, ".update", "GameDock"));
        var service = new GitHubUpdateService(_client, () => null, app, updatesInPlace: true);

        service.CleanupDownloads();

        Assert.False(Directory.Exists(Path.Combine(app, ".update")));
    }

    private static string LinuxReleaseCopy(TempDirectory temp)
    {
        var app = temp.Combine("GameDock");
        ReleaseArchive.WriteFiles(app, new Dictionary<string, string> { ["GameDock"] = "old", ["install.sh"] = "old" });
        return app;
    }

    [Fact]
    public async Task CheckForUpdate_NewerReleaseWithInstaller_ReturnsIt()
    {
        var release = Release(new Version(int.MaxValue, 0, 0), Installer);
        _client.Latest = release;

        Assert.Same(release, await _service.CheckForUpdateAsync());
        Assert.Equal((GitHubUpdateService.Owner, GitHubUpdateService.Repository), (_client.Owner, _client.Repository));
    }

    [Fact]
    public async Task CheckForUpdate_SameVersion_ReturnsNull()
    {
        _client.Latest = Release(_service.CurrentVersion, Installer);

        Assert.Null(await _service.CheckForUpdateAsync());
    }

    [Fact]
    public async Task CheckForUpdate_OlderVersion_ReturnsNull()
    {
        _client.Latest = Release(new Version(0, 0, 0), Installer);

        Assert.Null(await _service.CheckForUpdateAsync());
    }

    [Fact]
    public async Task CheckForUpdate_NewerReleaseWithoutInstaller_ReturnsNull()
    {
        _client.Latest = Release(new Version(int.MaxValue, 0, 0), installer: null);

        Assert.Null(await _service.CheckForUpdateAsync());
    }

    [Fact]
    public async Task CheckForUpdate_NoRelease_ReturnsNull()
    {
        _client.Latest = null;

        Assert.Null(await _service.CheckForUpdateAsync());
    }

    [Fact]
    public async Task CheckForUpdate_UsesThisPlatformsInstallerPattern()
    {
        await _service.CheckForUpdateAsync();

        // Not IsType: on Windows the pattern is a [GeneratedRegex], i.e. a generated subclass of Regex.
        var pattern = Assert.IsAssignableFrom<Regex>(_client.Pattern);
        if (OperatingSystem.IsWindows())
        {
            Assert.Matches(pattern, "GameDock-Setup-0.1.12.exe");
            Assert.DoesNotMatch(pattern, "GameDock-0.1.12-linux-x64.tar.gz");
        }
        else
        {
            Assert.Matches(pattern, $"GameDock-0.1.12-{PlatformInfo.RuntimeId}.tar.gz");
            Assert.Matches(pattern, $"GameDock-0.1.12-{PlatformInfo.RuntimeId}.zip");
            Assert.DoesNotMatch(pattern, "GameDock-Setup-0.1.12.exe");
        }
    }

    [Fact]
    public async Task CheckForUpdate_PropagatesRateLimit()
    {
        _client.Error = new GitHubRateLimitException(null);

        await Assert.ThrowsAsync<GitHubRateLimitException>(() => _service.CheckForUpdateAsync());
    }

    [Fact]
    public async Task Download_DelegatesToClientWithTheInstaller()
    {
        var path = await _service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null);

        Assert.Equal("downloaded", path);
        Assert.Equal(Installer, _client.DownloadedAsset);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "GameDock", "Updates"), _client.DownloadFolder);
    }

    [Fact]
    public async Task Download_WithoutInstaller_Throws()
    {
        var ex = await Assert.ThrowsAsync<InvalidDataException>(
            () => _service.DownloadAsync(Release(new Version(9, 0, 0), null), null));

        Assert.Contains(PlatformInfo.InstallerKind, ex.Message);
        Assert.Null(_client.DownloadedAsset);
    }

    [Fact]
    public async Task Download_Null_Throws()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.DownloadAsync(null!, null));
    }

    [Fact]
    public async Task Download_PassesTheUpdateKeyToTheClient()
    {
        var verifier = new FakeVerifier();
        var calls = 0;
        var service = new GitHubUpdateService(_client, () => { calls++; return verifier; });

        // Checking for updates never loads the key.
        await service.CheckForUpdateAsync();
        Assert.Equal(0, calls);

        await service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null);
        await service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null);

        Assert.Same(verifier, _client.SignatureVerifier);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Download_BuildWithoutKey_DownloadsWithoutSignatureCheck()
    {
        var service = new GitHubUpdateService(_client, () => null);

        await service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null);

        Assert.Equal(Installer, _client.DownloadedAsset);
        Assert.Null(_client.SignatureVerifier);
    }

    [Fact]
    public async Task Download_InvalidBuiltInKey_FailsEveryTime()
    {
        var service = new GitHubUpdateService(_client, () => throw new InvalidDataException("bad key"));

        for (var i = 0; i < 2; i++)
            await Assert.ThrowsAsync<InvalidDataException>(
                () => service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null));

        Assert.Null(_client.DownloadedAsset);
    }

    [Fact]
    public async Task Download_DefaultConstructor_UsesTheKeyBuiltIntoTheApp()
    {
        using var embedded = UpdateSignatureVerifier.LoadEmbedded();

        await _service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null);

        // Only CI release builds embed a key; a plain test build has none.
        Assert.Equal(embedded is null, _client.SignatureVerifier is null);
    }

    [Fact]
    public async Task Dispose_ReleasesTheLoadedUpdateKey()
    {
        var verifier = new FakeVerifier();
        var service = new GitHubUpdateService(_client, () => verifier);
        await service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null);

        service.Dispose();

        Assert.True(verifier.IsDisposed);
    }

    [Fact]
    public void Dispose_KeyNeverLoaded_DoesNotLoadIt()
    {
        var calls = 0;
        var service = new GitHubUpdateService(_client, () => { calls++; return new FakeVerifier(); });

        service.Dispose();

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Dispose_KeyFailedToLoad_DoesNotThrow()
    {
        var service = new GitHubUpdateService(_client, () => throw new InvalidDataException("bad key"));
        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.DownloadAsync(Release(new Version(9, 0, 0), Installer), null));

        service.Dispose();
    }

    [Fact]
    public void Constructor_ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(() => new GitHubUpdateService(null!, () => null));
        Assert.Throws<ArgumentNullException>(() => new GitHubUpdateService(_client, null!));
        Assert.ThrowsAny<ArgumentException>(() => new GitHubUpdateService(_client, () => null, " ", true));
    }

    [Fact]
    public void LaunchInstaller_EmptyPath_Throws()
    {
        Assert.ThrowsAny<ArgumentException>(() => _service.LaunchInstaller(" "));
    }

    [Fact]
    public void BuildInstallerArguments_AlwaysRelaunchesAppLauncher()
    {
        // "Start app after update" is only for managed apps: App Launcher restarts after its own update in any case.
        var arguments = GitHubUpdateService.BuildInstallerArguments(@"C:\Temp\install.log");

        Assert.Contains("/RELAUNCH=1", arguments);
        Assert.DoesNotContain("/RELAUNCH=0", arguments);
    }

    [Fact]
    public void BuildInstallerArguments_IsSilentAndLogsToQuotedPath()
    {
        var arguments = GitHubUpdateService.BuildInstallerArguments(@"C:\My Temp\install.log");

        Assert.Contains("/VERYSILENT", arguments);
        Assert.Contains("/CLOSEAPPLICATIONS", arguments);
        // Restart Manager must never start the app: only the installer script does, and only when asked to.
        Assert.Contains("/NORESTARTAPPLICATIONS", arguments);
        Assert.EndsWith("/LOG=\"C:\\My Temp\\install.log\"", arguments);
    }

    [Fact]
    public void OpenReleasePage_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => _service.OpenReleasePage(null!));
    }

    private sealed class FakeReleaseClient : IGitHubReleaseClient
    {
        public ReleaseInfo? Latest { get; set; }
        public Exception? Error { get; set; }
        public string? Owner { get; private set; }
        public string? Repository { get; private set; }
        public Regex? Pattern { get; private set; }
        public ReleaseAsset? DownloadedAsset { get; private set; }
        public string? DownloadFolder { get; private set; }
        public ISignatureVerifier? SignatureVerifier { get; private set; }
        public string DownloadedPath { get; set; } = "downloaded";

        public Task<ReleaseInfo?> GetLatestReleaseAsync(
            string owner, string repository, Regex installerPattern, CancellationToken cancellationToken = default)
        {
            (Owner, Repository, Pattern) = (owner, repository, installerPattern);
            return Error is null ? Task.FromResult(Latest) : Task.FromException<ReleaseInfo?>(Error);
        }

        public Task<string> DownloadAsync(
            ReleaseAsset asset,
            string folder,
            IProgress<DownloadProgress>? progress,
            ISignatureVerifier? signatureVerifier,
            CancellationToken cancellationToken = default)
        {
            (DownloadedAsset, DownloadFolder, SignatureVerifier) = (asset, folder, signatureVerifier);
            return Task.FromResult(DownloadedPath);
        }
    }

    private sealed class FakeVerifier : ISignatureVerifier, IDisposable
    {
        public bool IsDisposed { get; private set; }

        public bool VerifySha256(ReadOnlySpan<byte> sha256, ReadOnlySpan<byte> signature) => true;

        public void Dispose() => IsDisposed = true;
    }
}
