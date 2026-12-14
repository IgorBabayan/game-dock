using GameDock.Presentation.Services;
using GameDock.Services.Settings;
using GameDock.Tests.Support;

namespace GameDock.Tests.Presentation;

public class AutoUpdaterTests
{
    private FakeUpdateService _updates = new();
    private readonly FakeToastService _toasts = new();

    private AutoUpdater CreateUpdater(AppSettings settings) =>
        new(new FakeSettingsService(settings), _updates, _toasts);

    [Fact]
    public async Task CheckForUpdates_Installable_ToastDownloadsAndInstalls()
    {
        var updater = CreateUpdater(new AppSettings { AutoUpdate = false, RestartDelaySeconds = 0 });

        Assert.True(await updater.CheckForUpdatesAsync());
        var toast = Assert.Single(_toasts.Toasts);
        Assert.Equal(AutoUpdater.DownloadAndInstallText, toast.ActionText);

        toast.ActionCommand!.Execute(null);

        Assert.Equal(1, _updates.Launches);
        Assert.Equal(0, _updates.ReleasePageOpens);
        Assert.DoesNotContain(toast, _toasts.Toasts);
    }

    [Fact]
    public async Task CheckForUpdates_UpToDate_HasNoAction()
    {
        _updates = new FakeUpdateService { Latest = null };
        var updater = CreateUpdater(new AppSettings());

        Assert.False(await updater.CheckForUpdatesAsync());
        Assert.False(Assert.Single(_toasts.Toasts).HasAction);
    }

    [Fact]
    public async Task RunOnStartup_NotifyOnlyCopy_OffersTheReleasePageInsteadOfInstalling()
    {
        _updates = new FakeUpdateService { IsInstalled = false, CanNotifyOnly = true };
        var updater = CreateUpdater(new AppSettings { RestartDelaySeconds = 0 });

        await updater.RunOnStartupAsync();
        var toast = Assert.Single(_toasts.Toasts);
        Assert.Equal("Open release page", toast.ActionText);
        Assert.NotEqual("Download", toast.ActionText);

        toast.ActionCommand!.Execute(null);

        Assert.Equal(1, _updates.ReleasePageOpens);
        Assert.Equal(0, _updates.Launches);
    }

    [Fact]
    public async Task CheckForUpdates_CopyThatCannotUpdate_HasNoAction()
    {
        // Windows copy that was not installed with the installer: nothing to install into, no release-page fallback.
        _updates = new FakeUpdateService { IsInstalled = false, CanNotifyOnly = false };
        var updater = CreateUpdater(new AppSettings());

        Assert.True(await updater.CheckForUpdatesAsync());
        Assert.False(Assert.Single(_toasts.Toasts).HasAction);
    }

    [Fact]
    public async Task Countdown_Cancelled_PointsToDownloadAndInstall()
    {
        var updater = CreateUpdater(new AppSettings { RestartDelaySeconds = 30 });

        var run = updater.RunOnStartupAsync();
        var countdown = Assert.Single(_toasts.Toasts, t => t.HasAction);
        countdown.ActionCommand!.Execute(null);
        await run;

        Assert.Equal(0, _updates.Launches);
        Assert.Contains(_toasts.Messages, m => m.Contains("\"Download and install\"", StringComparison.Ordinal));
    }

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
