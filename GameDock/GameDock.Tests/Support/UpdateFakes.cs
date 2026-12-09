using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameDock.Presentation.Services;
using GameDock.Presentation.Services.Toasts;
using GameDock.Services.GitHub;
using GameDock.Services.Notifications;
using GameDock.Services.Settings;
using GameDock.Services.Updates;

namespace GameDock.Tests.Support;

/// <summary>In-memory settings.</summary>
internal sealed class FakeSettingsService(AppSettings settings) : ISettingsService
{
    public AppSettings Current { get; private set; } = settings;

    public event EventHandler<AppSettings>? SettingsChanged;

    public void Save(AppSettings value)
    {
        Current = value;
        SettingsChanged?.Invoke(this, value);
    }
}

/// <summary>An installed copy with a newer release available; records how the installer was started.</summary>
internal sealed class FakeUpdateService : IUpdateService
{
    public const string InstallerPath = "/tmp/GameDock-Setup-9.0.0.exe";

    public static ReleaseInfo NewRelease { get; } = new(
        new Version(9, 0, 0), "v9.0.0", DateTimeOffset.UtcNow, null,
        new ReleaseAsset("GameDock-Setup-9.0.0.exe", new Uri("https://example.com/i.exe"), 10, null));

    public Version CurrentVersion { get; init; } = new(1, 0, 0);

    public bool IsInstalled { get; init; } = true;

    public bool CanNotifyOnly { get; init; }

    public ReleaseInfo? Latest { get; init; } = NewRelease;

    /// <summary><c>relaunch</c> of every <see cref="LaunchInstaller"/> call.</summary>
    public List<bool> Launches { get; } = [];

    public void OpenReleasePage(ReleaseInfo update)
    {
    }

    public Task<ReleaseInfo?> CheckForUpdateAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Latest);

    public Task<string> DownloadAsync(
        ReleaseInfo update,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(InstallerPath);

    public void LaunchInstaller(string installerPath, bool relaunch)
    {
        Assert.Equal(InstallerPath, installerPath);
        Launches.Add(relaunch);
    }

    public void CleanupDownloads()
    {
    }
}

/// <summary>Collects toast messages instead of showing them.</summary>
internal sealed class FakeToastService : IToastService
{
    private readonly ObservableCollection<Toast> _toasts = [];

    public FakeToastService() => Toasts = new ReadOnlyObservableCollection<Toast>(_toasts);

    public ReadOnlyObservableCollection<Toast> Toasts { get; }

    public IRelayCommand<Toast> DismissCommand { get; } = new RelayCommand<Toast>(_ => { });

    /// <summary>Every message shown, including later changes of persistent toasts (countdown ticks).</summary>
    public List<string> Messages { get; } = [];

    public Toast Show(string message, NotificationSeverity severity = NotificationSeverity.Info, TimeSpan? duration = null) =>
        Add(message, severity);

    public Toast ShowPersistent(string message, NotificationSeverity severity = NotificationSeverity.Info, bool isClosable = false) =>
        Add(message, severity);

    public void Dismiss(Toast toast) => _toasts.Remove(toast);

    private Toast Add(string message, NotificationSeverity severity)
    {
        var toast = new Toast(message, severity, isClosable: true);
        Messages.Add(message);
        toast.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Toast.Message))
                Messages.Add(toast.Message);
        };
        _toasts.Add(toast);
        return toast;
    }
}

/// <summary>Records <see cref="DownloadAndInstallAsync"/> calls.</summary>
internal sealed class FakeAutoUpdater : IAutoUpdater
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsBusy => false;

    public ReleaseInfo? AvailableUpdate { get; init; }

    public bool CanInstall { get; init; } = true;

    public List<(int? RestartDelaySeconds, bool? StartAfterUpdate)> Installs { get; } = [];

    public Task RunOnStartupAsync() => Task.CompletedTask;

    public Task<bool> CheckForUpdatesAsync() => Task.FromResult(AvailableUpdate is not null);

    public Task DownloadAndInstallAsync(int? restartDelaySeconds = null, bool? startAfterUpdate = null)
    {
        Installs.Add((restartDelaySeconds, startAfterUpdate));
        return Task.CompletedTask;
    }

    public void RaisePropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
