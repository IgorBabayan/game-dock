using GameDock.Presentation.ViewModels;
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
    public async Task DownloadAndUpdate_UsesUnsavedDialogValues()
    {
        var autoUpdater = new FakeAutoUpdater { AvailableUpdate = FakeUpdateService.NewRelease };
        var viewModel = Create(new FakeSettingsService(new AppSettings()), autoUpdater);

        viewModel.StartAfterUpdate = false;
        viewModel.RestartDelayText = "7";
        await viewModel.DownloadAndUpdateCommand.ExecuteAsync(null);

        // App Launcher always restarts after its own update: only the countdown comes from the dialog.
        Assert.Equal(7, Assert.Single(autoUpdater.Installs));
    }

    private static SettingsViewModel Create(FakeSettingsService settings, FakeAutoUpdater? autoUpdater = null) =>
        new(settings, new FakeUpdateService(), autoUpdater ?? new FakeAutoUpdater());
}
