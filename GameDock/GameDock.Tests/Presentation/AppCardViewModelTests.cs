using GameDock.Presentation.Services;
using GameDock.Presentation.ViewModels;
using GameDock.Services.Catalog;
using GameDock.Services.GitHub;
using GameDock.Services.Installation;
using GameDock.Services.Settings;
using GameDock.Tests.Support;

namespace GameDock.Tests.Presentation;

public class AppCardViewModelTests
{
    private static readonly InstalledApp OldVersion = new(new Version(1, 0, 0), "/apps/test", null, IsAllUsers: false);
    private static readonly InstalledApp NewVersion = new(new Version(2, 0, 0), "/apps/test", null, IsAllUsers: false);

    private static readonly ReleaseInfo Release = new(
        new Version(2, 0, 0), "v2.0.0", DateTimeOffset.UtcNow, null,
        new ReleaseAsset("Test-2.0.0.exe", new Uri("https://example.com/t.exe"), 10, null));

    private readonly FakeRegistry _registry = new();
    private readonly FakeAppInstaller _installer;

    public AppCardViewModelTests() => _installer = new FakeAppInstaller(_registry);

    [Fact]
    public async Task Update_StartAfterUpdateOn_StartsTheNewVersion()
    {
        var card = CreateInstalledCard(startAfterUpdate: true);

        await card.UpdateCommand.ExecuteAsync(null);

        Assert.Equal(NewVersion, Assert.Single(_installer.Launched));
    }

    [Fact]
    public async Task Update_StartAfterUpdateOff_DoesNotStartTheApp()
    {
        var card = CreateInstalledCard(startAfterUpdate: false);

        await card.UpdateCommand.ExecuteAsync(null);

        Assert.Equal(1, _installer.Installs);
        Assert.Empty(_installer.Launched);
    }

    [Fact]
    public async Task Install_FreshInstall_NeverStartsTheApp()
    {
        _registry.Installed = null;
        var card = Create(startAfterUpdate: true);
        card.SetRelease(Release, error: null);

        await card.InstallCommand.ExecuteAsync(null);

        Assert.Equal(1, _installer.Installs);
        Assert.Empty(_installer.Launched);
    }

    [Fact]
    public async Task Update_Failed_DoesNotStartTheApp()
    {
        _installer.Error = new InstallerFailedException("boom");
        var card = CreateInstalledCard(startAfterUpdate: true);

        await card.UpdateCommand.ExecuteAsync(null);

        Assert.Empty(_installer.Launched);
    }

    private AppCardViewModel CreateInstalledCard(bool startAfterUpdate)
    {
        _registry.Installed = OldVersion;
        var card = Create(startAfterUpdate);
        card.RefreshInstalled();
        card.SetRelease(Release, error: null);
        Assert.True(card.IsUpdateAvailable);
        return card;
    }

    private AppCardViewModel Create(bool startAfterUpdate) => new(
        TestApps.Create(),
        _installer,
        _registry,
        new FakeToastService(),
        new FakeDialogService(),
        new FakeSettingsService(new AppSettings { StartAfterUpdate = startAfterUpdate }));

    private sealed class FakeRegistry : IInstalledAppRegistry
    {
        public InstalledApp? Installed { get; set; }

        public InstalledApp? Find(ManagedApp app) => Installed;
    }

    /// <summary>"Installs" by switching the registry to the new version; records launches.</summary>
    private sealed class FakeAppInstaller(FakeRegistry registry) : IAppInstaller
    {
        public Exception? Error { get; set; }

        public int Installs { get; private set; }

        public List<InstalledApp> Launched { get; } = [];

        public Task InstallAsync(
            ManagedApp app,
            ReleaseInfo release,
            InstalledApp? current,
            IProgress<DownloadProgress>? progress,
            Action<InstallStage>? onStage,
            CancellationToken cancellationToken = default)
        {
            Installs++;
            if (Error is not null)
                return Task.FromException(Error);

            registry.Installed = NewVersion;
            return Task.CompletedTask;
        }

        public Task UninstallAsync(ManagedApp app, InstalledApp installed, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public void Launch(ManagedApp app, InstalledApp installed) => Launched.Add(installed);

        public bool IsRunning(ManagedApp app, InstalledApp installed) => false;

        public void CleanupDownloads()
        {
        }
    }

    private sealed class FakeDialogService : IDialogService
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool isDestructive = false) =>
            Task.FromResult(true);

        public Task ShowSettingsAsync() => Task.CompletedTask;
    }
}
