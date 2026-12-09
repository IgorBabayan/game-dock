using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using GameDock.Presentation.Services;
using GameDock.Presentation.Services.Toasts;
using GameDock.Services.Catalog;
using GameDock.Services.GitHub;
using GameDock.Services.Installation;
using GameDock.Services.Notifications;
using GameDock.Services.Platform;
using GameDock.Services.Settings;

namespace GameDock.Presentation.ViewModels;

/// <summary>One app on the launcher: its installed state, latest release and the Install / Update / Remove / Open actions.</summary>
public sealed partial class AppCardViewModel : ObservableObject
{
    private readonly IAppInstaller _installer;
    private readonly IInstalledAppRegistry _registry;
    private readonly IToastService _toasts;
    private readonly IDialogService _dialogs;
    private readonly ISettingsService _settings;

    private CancellationTokenSource? _operation;

    public AppCardViewModel(
        ManagedApp app,
        IAppInstaller installer,
        IInstalledAppRegistry registry,
        IToastService toasts,
        IDialogService dialogs,
        ISettingsService settings)
    {
        App = app;
        _installer = installer;
        _registry = registry;
        _toasts = toasts;
        _dialogs = dialogs;
        _settings = settings;

        Icon = LoadIcon(app.IconUri);
    }

    /// <summary>Raised when the app was installed or removed, so the launcher can move it to the other section.</summary>
    public event EventHandler? InstalledStateChanged;

    public ManagedApp App { get; }

    public string Name => App.Name;
    public string Tagline => App.Tagline;
    public string Description => App.Description;
    public Bitmap? Icon { get; }

    // ===== State =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalled), nameof(IsUpdateAvailable), nameof(MetaText), nameof(Status),
        nameof(StatusText), nameof(IsUpToDate), nameof(IsAvailableToInstall), nameof(PrimaryText),
        nameof(IsPrimaryAccent))]
    private InstalledApp? _installed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateAvailable), nameof(MetaText), nameof(Status), nameof(StatusText),
        nameof(IsUpToDate), nameof(IsAvailableToInstall), nameof(PrimaryText), nameof(IsPrimaryAccent),
        nameof(UpdatedAt), nameof(CanInstall), nameof(LatestVersionText))]
    private ReleaseInfo? _latest;

    /// <summary>Why the latest release could not be read (offline, rate limit...), or <c>null</c>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _releaseError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrimaryText), nameof(IsProgressIndeterminate))]
    private bool _isBusy;

    [ObservableProperty]
    private string _busyText = string.Empty;

    /// <summary>Download progress 0..100, or <c>null</c> for an indeterminate bar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    private double? _progress;

    [ObservableProperty]
    private bool _canCancel;

    /// <summary>Checked on the card: the app is part of "Install selected" / "Update selected".</summary>
    [ObservableProperty]
    private bool _isSelected;

    public bool IsInstalled => Installed is not null;

    public bool CanInstall => Latest?.Installer is not null;

    public bool IsUpdateAvailable =>
        Installed?.Version is { } installed && Latest is { Installer: not null } latest && latest.Version > installed;

    /// <summary>
    /// Only while busy: an indeterminate progress bar animates on every frame even when its card is idle,
    /// which would keep the renderer (and a CPU core) busy for nothing.
    /// </summary>
    public bool IsProgressIndeterminate => IsBusy && Progress is null;

    /// <summary>Installed version, or the latest release when not installed ("1.0.47"), or <c>null</c>.</summary>
    private string? DisplayVersion =>
        Installed is { } installed
            ? installed.Version is { } v ? VersionHelper.Format(v) : null
            : Latest is { } latest ? VersionHelper.Format(latest.Version) : null;

    /// <summary>Card line under the description: "v1.0.47  ·  Dec 4, 2026".</summary>
    public string MetaText => LibraryView.MetaText(DisplayVersion, Latest?.PublishedAt?.ToLocalTime());

    public AppStatus Status => LibraryView.ResolveStatus(IsInstalled, IsUpdateAvailable, CanInstall, Latest is not null);

    /// <summary>State line of the card ("Up to date", "Update available", ...).</summary>
    public string StatusText =>
        LibraryView.StatusText(Status, ReleaseError is not null, Latest is not null, PlatformInfo.MissingInstallerStatus);

    // Colors of the state line (Classes.ok / .update / .available in the card templates).
    public bool IsUpToDate => Status == AppStatus.UpToDate;

    public bool IsAvailableToInstall => Status == AppStatus.AvailableToInstall;

    public DateTimeOffset? UpdatedAt => Latest?.PublishedAt;

    /// <summary>Latest release version for the update banner ("1.0.48"), or <c>null</c>.</summary>
    public string? LatestVersionText => Latest is { } latest ? VersionHelper.Format(latest.Version) : null;

    /// <summary>Text of the main button: "Update to v1.0.48", "Open application" or "Install".</summary>
    public string PrimaryText => LibraryView.PrimaryText(IsUpdateAvailable, IsInstalled, LatestVersionText);

    /// <summary>The main button is the accented one: Update or Install.</summary>
    public bool IsPrimaryAccent => !IsInstalled || IsUpdateAvailable;

    // ===== Refresh =====

    /// <summary>Re-reads the installed state from the registry (cheap; also called when the window is activated).</summary>
    public void RefreshInstalled()
    {
        if (IsBusy)
            return;

        var previous = Installed;
        Installed = _registry.Find(App);

        // Called on every window activation: only touch the commands when something actually changed.
        if (Equals(previous, Installed))
            return;

        RefreshCommands();

        if ((previous is null) != (Installed is null))
            InstalledStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetRelease(ReleaseInfo? release, string? error)
    {
        // Keep the last known release if this check failed.
        if (error is null)
            Latest = release;

        ReleaseError = error;
        RefreshCommands();
    }

    // ===== Commands =====

    /// <summary>Main button: Update when a newer version exists, otherwise Open or Install.</summary>
    [RelayCommand(CanExecute = nameof(CanRunPrimary))]
    private Task PrimaryAsync()
    {
        if (IsUpdateAvailable)
            return UpdateAsync();

        if (IsInstalled)
        {
            Open();
            return Task.CompletedTask;
        }

        return InstallAsync();
    }

    private bool CanRunPrimary() => !IsBusy && (IsInstalled || CanInstall);

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void Open()
    {
        if (Installed is not { } installed)
            return;

        try
        {
            _installer.Launch(App, installed);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            ShowError($"Could not open {Name}", ex.Message);
            RefreshInstalled();
        }
    }

    private bool CanOpen() => !IsBusy && IsInstalled;

    [RelayCommand(CanExecute = nameof(CanInstallNow))]
    private Task InstallAsync() => RunInstallerAsync(isUpdate: false);

    /// <summary>Install can run now (also used by "Install all" / "Install selected").</summary>
    public bool CanInstallNow => !IsBusy && !IsInstalled && CanInstall;

    [RelayCommand(CanExecute = nameof(CanUpdateNow))]
    private Task UpdateAsync() => RunInstallerAsync(isUpdate: true);

    /// <summary>Update can run now (also used by "Update all" / "Update selected").</summary>
    public bool CanUpdateNow => !IsBusy && IsUpdateAvailable;

    /// <summary>Installs the latest release over the current one (repairs a broken install).</summary>
    [RelayCommand(CanExecute = nameof(CanReinstall))]
    private Task ReinstallAsync() => RunInstallerAsync(isUpdate: true);

    private bool CanReinstall() => !IsBusy && IsInstalled && CanInstall;

    [RelayCommand(CanExecute = nameof(CanRemoveNow))]
    private Task RemoveAsync() => RemoveCoreAsync(confirm: true);

    /// <summary>Remove can run now (also used by "Remove all" / "Remove selected").</summary>
    public bool CanRemoveNow => !IsBusy && IsInstalled;

    /// <summary>
    /// Removes the app without asking: "Remove all" / "Remove selected" confirm once for the whole batch.
    /// A running app is still skipped with a warning.
    /// </summary>
    public Task RemoveWithoutConfirmationAsync() => CanRemoveNow ? RemoveCoreAsync(confirm: false) : Task.CompletedTask;

    private async Task RemoveCoreAsync(bool confirm)
    {
        if (Installed is not { } installed)
            return;

        if (_installer.IsRunning(App, installed))
        {
            _toasts.Show($"Close {Name} before removing it", NotificationSeverity.Warning);
            return;
        }

        if (confirm && !await _dialogs.ConfirmAsync(
                $"Remove {Name}?",
                $"{Name} will be uninstalled from\n{installed.InstallFolder}\n\nYour saves and settings are not deleted.",
                "Remove",
                isDestructive: true))
            return;

        BeginOperation("Removing…", canCancel: false);
        try
        {
            await _installer.UninstallAsync(App, installed);
            _toasts.Show($"{Name} was removed", NotificationSeverity.Success);
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            Debug.WriteLine($"Remove {App.Id} failed: {ex}");
            ShowError($"Could not remove {Name}", ex.Message);
        }
        finally
        {
            EndOperation();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelOperation))]
    private void Cancel() => _operation?.Cancel();

    private bool CanCancelOperation() => IsBusy && CanCancel;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void OpenFolder()
    {
        if (Installed is { } installed)
            OpenShell(installed.InstallFolder);
    }

    [RelayCommand]
    private void OpenGitHub() => OpenShell(App.RepositoryUrl.AbsoluteUri);

    [RelayCommand]
    private void OpenReleases() => OpenShell((Latest?.PageUrl ?? App.ReleasesUrl).AbsoluteUri);

    // ===== Install / update =====

    private async Task RunInstallerAsync(bool isUpdate)
    {
        if (Latest is not { Installer: not null } release)
        {
            _toasts.Show($"No {PlatformInfo.InstallerKind} is published for {Name} yet", NotificationSeverity.Warning);
            return;
        }

        var current = Installed;
        var version = VersionHelper.Format(release.Version);
        var operation = BeginOperation("Waiting…", canCancel: true);
        var startAfterUpdate = false;

        // The installer reports stages from a background thread: marshal them to the UI thread.
        var ui = SynchronizationContext.Current;
        void OnStage(InstallStage stage) => Post(ui, () => ApplyStage(stage, version));

        // Progress<T> is created on the UI thread, so reports arrive on the UI thread.
        var progress = new System.Progress<DownloadProgress>(p =>
        {
            if (!IsBusy || !CanCancel)
                return;

            Progress = p.Fraction is { } fraction ? fraction * 100 : null;
            BusyText = p.TotalBytes > 0
                ? $"Downloading v{version} · {ToMegabytes(p.BytesReceived):0.0} / {ToMegabytes(p.TotalBytes):0.0} MB"
                : $"Downloading v{version} · {ToMegabytes(p.BytesReceived):0.0} MB";
        });

        try
        {
            await _installer.InstallAsync(App, release, current, progress, OnStage, operation.Token);

            _toasts.Show(
                current is null ? $"{Name} {version} installed" : $"{Name} updated to {version}",
                NotificationSeverity.Success);

            // Read when the update finishes, so a change made in Settings meanwhile is respected.
            startAfterUpdate = current is not null && _settings.Current.StartAfterUpdate;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            _toasts.Show(isUpdate ? $"Update of {Name} cancelled" : $"Installation of {Name} cancelled");
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            Debug.WriteLine($"Install {App.Id} failed: {ex}");
            ShowError(isUpdate ? $"Could not update {Name}" : $"Could not install {Name}", ex.Message);
        }
        finally
        {
            EndOperation();
        }

        // After EndOperation: Installed now points at the new version. The installer itself never starts the app
        // (it gets /RELAUNCH=0), so "Start app after update" is the only thing that does.
        if (startAfterUpdate && Installed is not null)
            Open();
    }

    private void ApplyStage(InstallStage stage, string version)
    {
        if (!IsBusy)
            return;

        switch (stage)
        {
            case InstallStage.Waiting:
                BusyText = "Waiting for another operation…";
                Progress = null;
                break;
            case InstallStage.Downloading:
                BusyText = $"Downloading v{version}…";
                Progress = 0;
                break;
            case InstallStage.Installing:
                BusyText = $"Installing v{version}…";
                Progress = null;
                CanCancel = false;
                CancelCommand.NotifyCanExecuteChanged();
                break;
            case InstallStage.Removing:
                BusyText = "Removing…";
                Progress = null;
                break;
        }
    }

    private CancellationTokenSource BeginOperation(string text, bool canCancel)
    {
        _operation?.Dispose();
        _operation = new CancellationTokenSource();

        BusyText = text;
        Progress = null;
        CanCancel = canCancel;
        IsBusy = true;
        RefreshCommands();

        return _operation;
    }

    private void EndOperation()
    {
        IsBusy = false;
        CanCancel = false;
        Progress = null;
        BusyText = string.Empty;

        _operation?.Dispose();
        _operation = null;

        RefreshInstalled();
        // IsBusy changed: re-evaluate the commands even if the installed state did not.
        RefreshCommands();
        // Installed may not have changed (failed update), but the version may have.
        OnPropertyChanged(nameof(StatusText));
        InstalledStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshCommands()
    {
        PrimaryCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        UpdateCommand.NotifyCanExecuteChanged();
        ReinstallCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
    }

    private void ShowError(string message, string details)
    {
        var toast = _toasts.Show(message, NotificationSeverity.Error, TimeSpan.FromSeconds(10));
        toast.Details = details;
    }

    private void OpenShell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ShowError("Could not open the link", ex.Message);
        }
    }

    private static void Post(SynchronizationContext? context, Action action)
    {
        if (context is null)
            action();
        else
            context.Post(_ => action(), null);
    }

    private static Bitmap? LoadIcon(string uri)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(uri, UriKind.Absolute));
            return new Bitmap(stream);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or ArgumentException
                                       or InvalidOperationException)
        {
            Debug.WriteLine($"Could not load icon {uri}: {ex.Message}");
            return null;
        }
    }

    private static bool IsOperationError(Exception ex) =>
        ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
            or Win32Exception or InstallerFailedException or OperationCanceledException or InvalidOperationException;

    private static double ToMegabytes(long bytes) => bytes / 1024d / 1024d;
}
