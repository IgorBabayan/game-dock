using GameDock.Presentation.ViewModels;
using GameDock.Services.Notifications;
using GameDock.Services.Settings;
using GameDock.Tests.Support;

namespace GameDock.Tests.Presentation;

public class SettingsViewModelTests
{
    [Fact]
    public void NotInstalledText_MatchesWhatThisPlatformCanUpdate()
    {
        var text = SettingsViewModel.GetNotInstalledText();

        if (OperatingSystem.IsWindows())
            Assert.Contains("installer", text);
        else if (OperatingSystem.IsLinux())
            Assert.Contains("release archive", text);
        else
            Assert.Contains("Windows and Linux", text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Constructor_LoadsStartAfterUpdate(bool value)
    {
        var viewModel = Create(new FakeSettingsService(new AppSettings { StartAfterUpdate = value }));

        Assert.Equal(value, viewModel.StartAfterUpdate);
    }

    [Fact]
    public void Save_PersistsStartAfterUpdate()
    {
        var settings = new FakeSettingsService(new AppSettings());
        var viewModel = Create(settings);
        bool? closed = null;
        viewModel.CloseRequested += (_, saved) => closed = saved;

        viewModel.StartAfterUpdate = false;
        viewModel.SaveCommand.Execute(null);

        Assert.False(settings.Current.StartAfterUpdate);
        Assert.True(closed);
    }

    [Fact]
    public void Cancel_DoesNotPersistStartAfterUpdate()
    {
        var settings = new FakeSettingsService(new AppSettings());
        var viewModel = Create(settings);

        viewModel.StartAfterUpdate = false;
        viewModel.CancelCommand.Execute(null);

        Assert.True(settings.Current.StartAfterUpdate);
    }

    [Fact]
    public async Task DownloadAndInstall_UsesUnsavedDialogValues()
    {
        var autoUpdater = new FakeAutoUpdater { AvailableUpdate = FakeUpdateService.NewRelease };
        var viewModel = Create(new FakeSettingsService(new AppSettings()), autoUpdater);

        viewModel.StartAfterUpdate = false;
        viewModel.RestartDelayText = "7";
        await viewModel.DownloadAndInstallCommand.ExecuteAsync(null);

        // App Launcher always restarts after its own update: only the countdown comes from the dialog.
        Assert.Equal(7, Assert.Single(autoUpdater.Installs));
    }

    [Fact]
    public void DownloadAndInstall_NoUpdateFound_IsDisabled()
    {
        var viewModel = Create(new FakeSettingsService(new AppSettings()), new FakeAutoUpdater());

        Assert.False(viewModel.DownloadAndInstallCommand.CanExecute(null));
    }

    [Fact]
    public void DownloadAndInstall_CopyCannotInstall_IsDisabled()
    {
        var autoUpdater = new FakeAutoUpdater { AvailableUpdate = FakeUpdateService.NewRelease, CanInstall = false };
        var viewModel = Create(new FakeSettingsService(new AppSettings()), autoUpdater);

        Assert.False(viewModel.DownloadAndInstallCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreateDesktopFile_FollowsPlatformSupport(bool supported)
    {
        var viewModel = Create(new FakeSettingsService(new AppSettings()),
            desktopEntry: new FakeDesktopEntryService { IsSupported = supported });

        Assert.Equal(supported, viewModel.IsDesktopEntrySupported);
        Assert.Equal(supported, viewModel.CreateDesktopFileCommand.CanExecute(null));
    }

    [Fact]
    public async Task CreateDesktopFile_Success_WritesOnceAndShowsThePath()
    {
        var desktopEntry = new FakeDesktopEntryService();
        var toasts = new FakeToastService();
        var viewModel = Create(new FakeSettingsService(new AppSettings()), desktopEntry: desktopEntry, toasts: toasts);

        await viewModel.CreateDesktopFileCommand.ExecuteAsync(null);

        Assert.Equal(1, desktopEntry.Creates);
        var toast = Assert.Single(toasts.Toasts);
        Assert.Equal(NotificationSeverity.Success, toast.Severity);
        Assert.Equal(FakeDesktopEntryService.DesktopFilePath, toast.Details);
    }

    [Fact]
    public async Task CreateDesktopFile_Failure_ShowsTheErrorAndDoesNotThrow()
    {
        var toasts = new FakeToastService();
        var viewModel = Create(new FakeSettingsService(new AppSettings()),
            desktopEntry: new FakeDesktopEntryService { Error = new UnauthorizedAccessException("Access denied.") },
            toasts: toasts);

        await viewModel.CreateDesktopFileCommand.ExecuteAsync(null);

        var toast = Assert.Single(toasts.Toasts);
        Assert.Equal(NotificationSeverity.Error, toast.Severity);
        Assert.Equal("Access denied.", toast.Details);
    }

    private static SettingsViewModel Create(
        FakeSettingsService settings,
        FakeAutoUpdater? autoUpdater = null,
        FakeDesktopEntryService? desktopEntry = null,
        FakeToastService? toasts = null) =>
        new(settings, new FakeUpdateService(), autoUpdater ?? new FakeAutoUpdater(),
            desktopEntry ?? new FakeDesktopEntryService(), toasts ?? new FakeToastService());
}
