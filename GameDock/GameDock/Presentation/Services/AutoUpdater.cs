using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using GameDock.Presentation.Services.Toasts;
using GameDock.Services.GitHub;
using GameDock.Services.Notifications;
using GameDock.Services.Settings;
using GameDock.Services.Updates;

namespace GameDock.Presentation.Services;

/// <summary>
/// Same update rules as the other apps (GD / LE Save Editor): check the latest GitHub release on start,
/// download it with a progress toast, count down, then let the silent installer replace and relaunch the app.
/// </summary>
public sealed partial class AutoUpdater(
    ISettingsService settingsService,
    IUpdateService updateService,
    IToastService toastService) : ObservableObject, IAutoUpdater
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Long enough to reach the toast's button.</summary>
    private static readonly TimeSpan UpdateAvailableToastDuration = TimeSpan.FromSeconds(15);

    /// <summary>Label of the button that downloads, installs and restarts (toast and Settings).</summary>
    internal const string DownloadAndInstallText = "Download and install";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private ReleaseInfo? _availableUpdate;

    public bool CanInstall => updateService.IsInstalled;

    public async Task RunOnStartupAsync()
    {
        if (!settingsService.Current.AutoUpdate || IsBusy)
            return;

        if (!updateService.IsInstalled)
        {
            // macOS and Linux development builds cannot replace themselves: only tell the user about a new release.
            if (updateService.CanNotifyOnly)
                await NotifyOnStartupAsync();
            return;
        }

        ReleaseInfo? update;
        IsBusy = true;
        try
        {
            update = await CheckCoreAsync();
        }
        catch (Exception ex) when (IsCheckError(ex))
        {
            // Offline, GitHub unavailable or rate-limited: silently keep the current version.
            Debug.WriteLine($"Update check failed: {ex.Message}");
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (update is null)
        {
            // Up to date: remove installers left over from the previous update.
            updateService.CleanupDownloads();
            return;
        }

        await DownloadAndInstallAsync();
    }

    public async Task<bool> CheckForUpdatesAsync()
    {
        if (IsBusy)
            return AvailableUpdate is not null;

        IsBusy = true;
        ReleaseInfo? update;
        try
        {
            update = await CheckCoreAsync();
        }
        catch (Exception ex) when (IsCheckError(ex))
        {
            var toast = toastService.Show("Could not check for updates", NotificationSeverity.Error);
            toast.Details = Describe(ex);
            return false;
        }
        finally
        {
            IsBusy = false;
        }

        if (update is null)
        {
            toastService.Show("App Launcher is up to date", NotificationSeverity.Success);
            return false;
        }

        ShowUpdateAvailable(update, $"A new version {VersionHelper.Format(update.Version)} is available");
        return true;
    }

    public async Task DownloadAndInstallAsync(int? restartDelaySeconds = null)
    {
        var update = AvailableUpdate;
        if (update is null || IsBusy || !updateService.IsInstalled)
            return;

        IsBusy = true;
        using var cancellation = new CancellationTokenSource();
        var version = VersionHelper.Format(update.Version);

        var toast = toastService.ShowPersistent("A new version of App Launcher is downloading");
        toast.Details = $"Version {version}";
        toast.Progress = 0;
        toast.SetAction("Cancel", cancellation.Cancel);

        try
        {
            // Progress<T> is created on the UI thread, so reports arrive on the UI thread.
            var progress = new Progress<DownloadProgress>(p =>
            {
                toast.Progress = p.Fraction ?? 0;
                toast.Details = p.TotalBytes > 0
                    ? $"Version {version} · {ToMegabytes(p.BytesReceived):0.0} of {ToMegabytes(p.TotalBytes):0.0} MB"
                    : $"Version {version} · {ToMegabytes(p.BytesReceived):0.0} MB";
            });

            var installerPath = await updateService.DownloadAsync(update, progress, cancellation.Token);
            toastService.Dismiss(toast);

            if (!await CountdownAsync(restartDelaySeconds ?? settingsService.Current.RestartDelaySeconds))
                return;

            // App Launcher always restarts after its own update; "Start app after update" is only for managed apps.
            updateService.LaunchInstaller(installerPath);

            // Exit now so the installer can replace the files; it starts the new version afterwards.
            WindowHelper.ShutdownApplication();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            toastService.Show("Update cancelled");
        }
        catch (Exception ex) when (IsInstallError(ex))
        {
            // Network problem, bad download or the UAC prompt was declined: keep running the current version.
            Debug.WriteLine($"Update failed: {ex}");
            var error = toastService.Show("Update failed", NotificationSeverity.Error);
            error.Details = Describe(ex);
        }
        finally
        {
            toastService.Dismiss(toast);
            IsBusy = false;
        }
    }

    /// <summary>Checks for a newer release and, if there is one, shows a toast that opens its download page.</summary>
    private async Task NotifyOnStartupAsync()
    {
        ReleaseInfo? update;
        IsBusy = true;
        try
        {
            update = await CheckCoreAsync();
        }
        catch (Exception ex) when (IsCheckError(ex))
        {
            Debug.WriteLine($"Update check failed: {ex.Message}");
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (update is not null)
            ShowUpdateAvailable(update,
                $"A new version {VersionHelper.Format(update.Version)} of App Launcher is available");
    }

    /// <summary>
    /// "New version" toast. Copies that can update themselves get "Download and install" (download, install and
    /// restart, same as Settings); the others (macOS, development builds) can only open the release page.
    /// </summary>
    private void ShowUpdateAvailable(ReleaseInfo update, string message)
    {
        var toast = toastService.Show(message, duration: UpdateAvailableToastDuration);

        if (updateService.IsInstalled)
        {
            toast.SetAction(DownloadAndInstallText, () =>
            {
                toastService.Dismiss(toast);
                // Never throws for update problems (reported with a toast); the button must not wait for it.
                _ = DownloadAndInstallAsync();
            });
        }
        else if (updateService.CanNotifyOnly)
        {
            toast.SetAction("Open release page", () => updateService.OpenReleasePage(update));
        }
    }

    /// <summary>Shows "App Launcher will restart in N seconds" and ticks it down.</summary>
    /// <returns><c>false</c> if the user cancelled the restart.</returns>
    private async Task<bool> CountdownAsync(int restartDelaySeconds)
    {
        var seconds = Math.Clamp(restartDelaySeconds, 0, AppSettings.MaxRestartDelaySeconds);
        if (seconds == 0)
            return true;

        using var cancellation = new CancellationTokenSource();
        var toast = toastService.ShowPersistent(CountdownMessage(seconds));
        toast.Details = "The new version starts automatically after installation.";
        toast.SetAction("Cancel", cancellation.Cancel);

        try
        {
            for (var remaining = seconds; remaining > 0; remaining--)
            {
                toast.Message = CountdownMessage(remaining);
                toast.Progress = (double)remaining / seconds;
                await Task.Delay(TimeSpan.FromSeconds(1), cancellation.Token);
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            toastService.Show("Restart cancelled. Use \"Download and install\" in Settings to install later.");
            return false;
        }
        finally
        {
            toastService.Dismiss(toast);
        }
    }

    private async Task<ReleaseInfo?> CheckCoreAsync()
    {
        using var timeout = new CancellationTokenSource(CheckTimeout);
        var update = await updateService.CheckForUpdateAsync(timeout.Token);
        AvailableUpdate = update;
        return update;
    }

    internal static string CountdownMessage(int seconds) =>
        seconds == 1
            ? "App Launcher will restart in 1 second"
            : $"App Launcher will restart in {seconds} seconds";

    private static bool IsCheckError(Exception ex) =>
        ex is HttpRequestException or OperationCanceledException or JsonException or IOException;

    private static bool IsInstallError(Exception ex) =>
        ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException
            or Win32Exception;

    private static string Describe(Exception ex) =>
        ex is OperationCanceledException ? "The request timed out." : ex.Message;

    private static double ToMegabytes(long bytes) => bytes / 1024d / 1024d;
}
