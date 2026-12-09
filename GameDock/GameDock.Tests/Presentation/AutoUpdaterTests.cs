using GameDock.Presentation.Services;
using GameDock.Services.Settings;
using GameDock.Tests.Support;

namespace GameDock.Tests.Presentation;

public class AutoUpdaterTests
{
    private readonly FakeUpdateService _updates = new();
    private readonly FakeToastService _toasts = new();

    private AutoUpdater CreateUpdater(AppSettings settings) =>
        new(new FakeSettingsService(settings), _updates, _toasts);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunOnStartup_InstallsWithStartAfterUpdateSetting(bool startAfterUpdate)
    {
        var updater = CreateUpdater(new AppSettings { RestartDelaySeconds = 0, StartAfterUpdate = startAfterUpdate });

        await updater.RunOnStartupAsync();

        Assert.Equal(startAfterUpdate, Assert.Single(_updates.Launches));
        Assert.False(updater.IsBusy);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DownloadAndInstall_ExplicitValue_OverridesSetting(bool saved, bool requested)
    {
        var updater = CreateUpdater(new AppSettings { AutoUpdate = false, StartAfterUpdate = saved });
        await updater.CheckForUpdatesAsync();

        await updater.DownloadAndInstallAsync(restartDelaySeconds: 0, startAfterUpdate: requested);

        Assert.Equal(requested, Assert.Single(_updates.Launches));
    }

    [Fact]
    public async Task RunOnStartup_AutoUpdateDisabled_DoesNotInstall()
    {
        var updater = CreateUpdater(new AppSettings { AutoUpdate = false, RestartDelaySeconds = 0 });

        await updater.RunOnStartupAsync();

        Assert.Empty(_updates.Launches);
    }

    [Fact]
    public async Task Countdown_WithoutStartAfterUpdate_SaysTheAppWillClose()
    {
        var updater = CreateUpdater(new AppSettings { RestartDelaySeconds = 1, StartAfterUpdate = false });

        await updater.RunOnStartupAsync();

        Assert.Contains(AutoUpdater.CountdownMessage(1, relaunch: false), _toasts.Messages);
        Assert.DoesNotContain(_toasts.Messages, m => m.Contains("restart", StringComparison.Ordinal));
        Assert.False(Assert.Single(_updates.Launches));
    }

    [Theory]
    [InlineData(5, true, "App Launcher will restart in 5 seconds")]
    [InlineData(1, true, "App Launcher will restart in 1 second")]
    [InlineData(5, false, "App Launcher will close in 5 seconds to install the update")]
    [InlineData(1, false, "App Launcher will close in 1 second to install the update")]
    public void CountdownMessage_DependsOnRelaunch(int seconds, bool relaunch, string expected)
    {
        Assert.Equal(expected, AutoUpdater.CountdownMessage(seconds, relaunch));
    }
}
