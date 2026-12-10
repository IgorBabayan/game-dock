using System.Text.RegularExpressions;
using GameDock.Services.Catalog;
using GameDock.Services.GitHub;
using GameDock.Services.Installation;
using GameDock.Tests.Support;

namespace GameDock.Tests.Services;

/// <summary>
/// Downloaded installers / archives must not pile up in the temp folder, and the startup cleanup must never delete
/// files an operation is still using. Covers both installers (the parts that run on every OS).
/// </summary>
public class AppInstallerDownloadsTests : IDisposable
{
    /// <summary>Unique id: only a throw-away folder under the portable apps folder is touched.</summary>
    private readonly ManagedApp _app = TestApps.Create(id: $"gamedock-tests-{Guid.NewGuid():N}");

    private readonly TempDirectory _temp = new();
    private readonly FakeReleaseClient _client = new();
    private readonly FakeRegistry _registry = new();

    public void Dispose()
    {
        var installFolder = PortableAppRegistry.GetInstallFolder(_app);
        foreach (var folder in new[] { installFolder, installFolder + ".new", installFolder + ".old" })
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }

        _temp.Dispose();
    }

    public static TheoryData<string> Installers => new() { "portable", "inno" };

    private string DownloadRoot => _temp.Combine("Apps");

    private IAppInstaller Create(string kind) => kind == "portable"
        ? new PortableAppInstaller(_client, _registry, DownloadRoot)
        : new InnoSetupInstaller(_client, _registry, DownloadRoot);

    private static ReleaseInfo Release(string assetName) => new(
        new Version(1, 0, 0),
        "v1.0.0",
        DateTimeOffset.UtcNow,
        null,
        new ReleaseAsset(assetName, new Uri($"https://example.com/{assetName}"), 10, null));

    private string CreateLeftover()
    {
        var path = Path.Combine(DownloadRoot, "old-app", "Old-Setup-0.9.0.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "leftover");
        return path;
    }

    [Theory]
    [MemberData(nameof(Installers))]
    public void CleanupDownloads_RemovesLeftoversOfEarlierRuns(string kind)
    {
        var installer = Create(kind);
        CreateLeftover();

        installer.CleanupDownloads();

        Assert.False(Directory.Exists(DownloadRoot));
    }

    [Theory]
    [MemberData(nameof(Installers))]
    public void CleanupDownloads_NothingDownloaded_DoesNotThrow(string kind)
    {
        Create(kind).CleanupDownloads();

        Assert.False(Directory.Exists(DownloadRoot));
    }

    [Theory]
    [MemberData(nameof(Installers))]
    public async Task CleanupDownloads_WhileAnOperationRuns_KeepsItsFiles(string kind)
    {
        var installer = Create(kind);
        _client.Block = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var install = installer.InstallAsync(_app, Release("Test-1.0.0.exe"), null, null, null);
        await _client.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var leftover = CreateLeftover();

        installer.CleanupDownloads();
        Assert.True(File.Exists(leftover));

        _client.Block.SetException(new IOException("network down"));
        await Assert.ThrowsAsync<IOException>(() => install);

        // Once the operation finished, the next cleanup runs.
        installer.CleanupDownloads();
        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public async Task Portable_UnpackFails_DeletesTheDownloadedArchive()
    {
        var installer = new PortableAppInstaller(_client, _registry, DownloadRoot);
        _client.Content = "not a gzip archive"u8.ToArray();

        await Assert.ThrowsAnyAsync<Exception>(
            () => installer.InstallAsync(_app, Release("Test-1.0.0-linux-x64.tar.gz"), null, null, null));

        Assert.NotNull(_client.DownloadedPath);
        Assert.False(File.Exists(_client.DownloadedPath));
    }

    [Fact]
    public async Task Portable_AppImage_IsInstalledAsTheExecutable()
    {
        // AppImages are a Linux format; Unix file modes are not available on Windows.
        if (OperatingSystem.IsWindows())
            return;

        var app = TestApps.Create(id: _app.Id, exeName: "keynova.exe");
        var installer = new PortableAppInstaller(_client, new PortableAppRegistry(), DownloadRoot);
        _client.Content = "#!/bin/sh\n"u8.ToArray();

        await installer.InstallAsync(app, Release("keynova-1.0.0-x86_64.AppImage"), null, null, null);

        var installed = Assert.IsType<InstalledApp>(new PortableAppRegistry().Find(app));
        var executable = Path.Combine(PortableAppRegistry.GetInstallFolder(app), "keynova");
        Assert.Equal(new Version(1, 0, 0), installed.Version);
        Assert.Equal(executable, installed.GetExePath(app.ExeName));
        Assert.Equal("#!/bin/sh\n", File.ReadAllText(executable));
        Assert.True((File.GetUnixFileMode(executable) & UnixFileMode.UserExecute) != 0);

        // Moved, not copied: nothing is left in the download folder.
        Assert.False(File.Exists(_client.DownloadedPath));
    }

    [Fact]
    public async Task InnoSetup_InstallerRan_DeletesTheDownloadedSetup()
    {
        // Starting a process with shell execute is only predictable on Windows: there, a file that is not a valid
        // program fails to start (no dialog, ErrorDialog is off), which still has to remove the download.
        if (!OperatingSystem.IsWindows())
            return;

        var installer = new InnoSetupInstaller(_client, _registry, DownloadRoot);
        _client.Content = "not a program"u8.ToArray();

        await Assert.ThrowsAnyAsync<Exception>(
            () => installer.InstallAsync(_app, Release("Test-Setup-1.0.0.exe"), null, null, null));

        Assert.NotNull(_client.DownloadedPath);
        Assert.False(File.Exists(_client.DownloadedPath));
    }

    [Fact]
    public void Constructors_ValidateArguments()
    {
        Assert.Throws<ArgumentNullException>(() => new PortableAppInstaller(null!, _registry, DownloadRoot));
        Assert.Throws<ArgumentNullException>(() => new PortableAppInstaller(_client, null!, DownloadRoot));
        Assert.ThrowsAny<ArgumentException>(() => new PortableAppInstaller(_client, _registry, " "));
        Assert.Throws<ArgumentNullException>(() => new InnoSetupInstaller(null!, _registry, DownloadRoot));
        Assert.Throws<ArgumentNullException>(() => new InnoSetupInstaller(_client, null!, DownloadRoot));
        Assert.ThrowsAny<ArgumentException>(() => new InnoSetupInstaller(_client, _registry, " "));
    }

    /// <summary>Writes <see cref="Content"/> as the downloaded file, or waits for <see cref="Block"/>.</summary>
    private sealed class FakeReleaseClient : IGitHubReleaseClient
    {
        public TaskCompletionSource<string>? Block { get; set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public byte[] Content { get; set; } = [];

        public string? DownloadedPath { get; private set; }

        public Task<ReleaseInfo?> GetLatestReleaseAsync(
            string owner, string repository, Regex installerPattern, CancellationToken cancellationToken = default) =>
            Task.FromResult<ReleaseInfo?>(null);

        public Task<string> DownloadAsync(
            ReleaseAsset asset,
            string folder,
            IProgress<DownloadProgress>? progress,
            ISignatureVerifier? signatureVerifier,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            if (Block is not null)
                return Block.Task;

            Directory.CreateDirectory(folder);
            DownloadedPath = Path.Combine(folder, asset.Name);
            File.WriteAllBytes(DownloadedPath, Content);
            return Task.FromResult(DownloadedPath);
        }
    }

    private sealed class FakeRegistry : IInstalledAppRegistry
    {
        public InstalledApp? Find(ManagedApp app) => null;
    }
}
