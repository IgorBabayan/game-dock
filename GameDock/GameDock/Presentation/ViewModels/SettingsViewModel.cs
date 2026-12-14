using System.ComponentModel;
using System.Globalization;
using System.Diagnostics;
using GameDock.Presentation.Services;
using GameDock.Presentation.Services.Toasts;
using GameDock.Services.GitHub;
using GameDock.Services.Notifications;
using GameDock.Services.Platform;
using GameDock.Services.Settings;
using GameDock.Services.Updates;

namespace GameDock.Presentation.ViewModels;

/// <summary>Settings dialog: App Launcher's own auto-update and, on Linux, its application menu entry.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly IAutoUpdater _autoUpdater;
    private readonly IDesktopEntryService _desktopEntryService;
    private readonly IToastService _toastService;

    public SettingsViewModel(
        ISettingsService settingsService,
        IUpdateService updateService,
        IAutoUpdater autoUpdater,
        IDesktopEntryService desktopEntryService,
        IToastService toastService)
    {
        _settingsService = settingsService;
        _autoUpdater = autoUpdater;
        _desktopEntryService = desktopEntryService;
        _toastService = toastService;
        IsDesktopEntrySupported = desktopEntryService.IsSupported;

        var settings = settingsService.Current;
        AutoUpdate = settings.AutoUpdate;
        StartAfterUpdate = settings.StartAfterUpdate;
        RestartDelayText = settings.RestartDelaySeconds.ToString(CultureInfo.InvariantCulture);
        CurrentVersionText = $"Current version: {VersionHelper.Format(updateService.CurrentVersion)}";
        IsNotInstalled = !updateService.IsInstalled;

        // The updater is a singleton that outlives this dialog: unsubscribed in OnClosed.
        _autoUpdater.PropertyChanged += OnAutoUpdaterPropertyChanged;
    }

    /// <summary>Asks the view to close: <c>true</c> = saved, <c>false</c> = cancelled.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>Check GitHub for a new release of App Launcher on every start and install it automatically.</summary>
    [ObservableProperty]
    private bool _autoUpdate;

    /// <summary>Start an app once App Launcher has updated it (App Launcher itself always restarts).</summary>
    [ObservableProperty]
    private bool _startAfterUpdate;

    /// <summary>Text of the "Seconds before auto-restart" box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRestartDelayInvalid))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _restartDelayText = string.Empty;

    public string CurrentVersionText { get; }

    public int MaxRestartDelaySeconds => AppSettings.MaxRestartDelaySeconds;

    public bool IsRestartDelayInvalid => !TryGetRestartDelay(out _);

    /// <summary>Result of the last check, shown under the update buttons.</summary>
    public string? AvailableUpdateText => _autoUpdater.AvailableUpdate is { } update
        ? $"Version {VersionHelper.Format(update.Version)} is available."
        : null;

    public bool HasAvailableUpdate => _autoUpdater.AvailableUpdate is not null;

    /// <summary>True for development builds / unpacked copies, which are never updated.</summary>
    public bool IsNotInstalled { get; }

    /// <summary>Why this copy cannot update itself (shown when <see cref="IsNotInstalled"/>).</summary>
    public string NotInstalledText { get; } = GetNotInstalledText();

    internal static string GetNotInstalledText() =>
        OperatingSystem.IsWindows()
            ? "This copy was not installed with the installer, so it cannot update itself."
            : OperatingSystem.IsLinux()
                ? "This copy was not unpacked from a release archive, so it cannot update itself. " +
                  "Download App Launcher from GitHub Releases."
                : "Automatic installation of updates is available on Windows and Linux. On this system App Launcher " +
                  "tells you about new versions; download them from GitHub Releases.";

    public bool IsBusy => _autoUpdater.IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private Task CheckForUpdatesAsync() => _autoUpdater.CheckForUpdatesAsync();

    private bool CanCheckForUpdates() => !_autoUpdater.IsBusy;

    /// <summary>
    /// "Download and install": enabled once "Check for updates" (or the startup check) found a newer version.
    /// Downloads it, installs it and restarts into it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDownloadAndInstall))]
    private Task DownloadAndInstallAsync() =>
        // Use the value in the box even if Settings was not saved yet.
        _autoUpdater.DownloadAndInstallAsync(TryGetRestartDelay(out var seconds) ? seconds : null);

    private bool CanDownloadAndInstall() =>
        _autoUpdater.AvailableUpdate is not null && _autoUpdater.CanInstall && !_autoUpdater.IsBusy;

    /// <summary>Linux: the "Create desktop file" section is shown.</summary>
    public bool IsDesktopEntrySupported { get; }

    /// <summary>Adds App Launcher to the application menu (pointing at this copy) and reports the result.</summary>
    /// <remarks>AsyncRelayCommand disables the button while it runs, so a double click writes once.</remarks>
    [RelayCommand(CanExecute = nameof(IsDesktopEntrySupported))]
    private async Task CreateDesktopFileAsync(CancellationToken cancellationToken)
    {
        try
        {
            var path = await _desktopEntryService.CreateAsync(cancellationToken);
            var toast = _toastService.Show("App Launcher was added to the application menu", NotificationSeverity.Success);
            toast.Details = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or ArgumentException or PlatformNotSupportedException)
        {
            Debug.WriteLine($"Desktop file failed: {ex}");
            var toast = _toastService.Show("Could not create the desktop file", NotificationSeverity.Error);
            toast.Details = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        TryGetRestartDelay(out var restartDelay);

        _settingsService.Save(_settingsService.Current with
        {
            AutoUpdate = AutoUpdate,
            StartAfterUpdate = StartAfterUpdate,
            RestartDelaySeconds = restartDelay
        });

        CloseRequested?.Invoke(this, true);
    }

    private bool CanSave() => !IsRestartDelayInvalid;

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, false);

    /// <summary>Called by the view when the window closes by any means (Cancel, Esc, Alt+F4, ×).</summary>
    public void OnClosed() => _autoUpdater.PropertyChanged -= OnAutoUpdaterPropertyChanged;

    private bool TryGetRestartDelay(out int seconds) =>
        int.TryParse(RestartDelayText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out seconds)
        && seconds is >= 0 and <= AppSettings.MaxRestartDelaySeconds;

    private void OnAutoUpdaterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(AvailableUpdateText));
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(IsBusy));
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
        DownloadAndInstallCommand.NotifyCanExecuteChanged();
    }
}
