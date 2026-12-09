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
    public async Task RunOnStartup_InstallsWhateverStartAfterUpdateSays(bool startAfterUpdate)
    {
        // "Start app after update" is only for managed apps; App Launcher always restarts after its own update.
        var updater = CreateUpdater(new AppSettings { RestartDelaySeconds = 0, StartAfterUpdate = startAfterUpdate });

        await updater.RunOnStartupAsync();

        Assert.Equal(1, _updates.Launches);
        Assert.False(updater.IsBusy);
    }

    [Fact]
    public async Task DownloadAndInstall_ExplicitDelay_Installs()
    {
        var updater = CreateUpdater(new AppSettings { AutoUpdate = false, RestartDelaySeconds = 300 });
        await updater.CheckForUpdatesAsync();

        await updater.DownloadAndInstallAsync(restartDelaySeconds: 0);

        Assert.Equal(1, _updates.Launches);
    }

    [Fact]
    public async Task RunOnStartup_AutoUpdateDisabled_DoesNotInstall()
    {
        var updater = CreateUpdater(new AppSettings { AutoUpdate = false, RestartDelaySeconds = 0 });

        await updater.RunOnStartupAsync();

        Assert.Equal(0, _updates.Launches);
    }

    [Fact]
    public async Task Countdown_StartAfterUpdateOff_StillSaysTheAppWillRestart()
    {
        var updater = CreateUpdater(new AppSettings { RestartDelaySeconds = 1, StartAfterUpdate = false });

        await updater.RunOnStartupAsync();

        Assert.Contains(AutoUpdater.CountdownMessage(1), _toasts.Messages);
        Assert.DoesNotContain(_toasts.Messages, m => m.Contains("will close", StringComparison.Ordinal));
        Assert.Equal(1, _updates.Launches);
    }

    [Theory]
    [InlineData(5, "App Launcher will restart in 5 seconds")]
    [InlineData(1, "App Launcher will restart in 1 second")]
    public void CountdownMessage_SaysRestart(int seconds, string expected)
    {
        Assert.Equal(expected, AutoUpdater.CountdownMessage(seconds));
    }
}
