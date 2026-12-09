using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Avalonia.Threading;
using GameDock.Presentation.Services;
using GameDock.Presentation.Services.Toasts;
using GameDock.Services.Catalog;
using GameDock.Services.GitHub;
using GameDock.Services.Installation;
using GameDock.Services.Notifications;
using GameDock.Services.Settings;
using GameDock.Services.Updates;

namespace GameDock.Presentation.ViewModels;

/// <summary>Launcher window: sidebar sections, update banner, app cards, search / sort / view mode and the release check.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private static readonly TimeSpan ReleaseCheckTimeout = TimeSpan.FromSeconds(20);

    private readonly IGitHubReleaseClient _releaseClient;
    private readonly ISettingsService _settingsService;
    private readonly IDialogService _dialogs;
    private readonly IToastService _toasts;
    private readonly IAutoUpdater _autoUpdater;
    private readonly IAppInstaller _installer;
    private readonly IReadOnlyList<AppCardViewModel> _apps;
    private readonly DispatcherTimer _clock;

    private DateTimeOffset? _lastChecked;

    /// <summary>Last counts behind the batch buttons; notifications are raised only when they change.</summary>
    private BatchCounts _batch;

    /// <summary>Last sidebar counters; notifications are raised only when they change.</summary>
    private LibraryCounts _counts;

    /// <summary>Apps of the current section before the search filter (for "Showing N of M").</summary>
    private int _sectionTotal;

    /// <summary>The lists were built at least once.</summary>
    private bool _hasView;

    /// <summary>
    /// &gt; 0 while many cards change at once (refresh, activation): their InstalledStateChanged events are folded into
    /// a single <see cref="ApplyView"/> at the end instead of one rebuild per card.
    /// </summary>
    private int _viewUpdateSuspensions;

    /// <summary>A card moved between the sections while view updates were suspended.</summary>
    private bool _isViewDirty;

    public MainViewModel(
        IGitHubReleaseClient releaseClient,
        IInstalledAppRegistry registry,
        IAppInstaller installer,
        ISettingsService settingsService,
        IUpdateService updateService,
        IDialogService dialogs,
        IToastService toasts,
        IAutoUpdater autoUpdater)
    {
        _releaseClient = releaseClient;
        _settingsService = settingsService;
        _dialogs = dialogs;
        _toasts = toasts;
        _autoUpdater = autoUpdater;
        _installer = installer;

        _apps = AppCatalog.All
            .Select(app => new AppCardViewModel(app, installer, registry, toasts, dialogs, settingsService))
            .ToList();

        foreach (var app in _apps)
        {
            app.InstalledStateChanged += (_, _) =>
            {
                if (_viewUpdateSuspensions == 0)
                    ApplyView();
                else
                    _isViewDirty = true;
            };
            app.PropertyChanged += OnAppPropertyChanged;
        }

        SortOptions =
        [
            new SortOption(AppSortMode.NameAscending, "Name (A–Z)"),
            new SortOption(AppSortMode.NameDescending, "Name (Z–A)"),
            new SortOption(AppSortMode.RecentlyUpdated, "Recently updated")
        ];

        // Restore the saved view without triggering the change handlers (which would save it again).
        var settings = settingsService.Current;
#pragma warning disable MVVMTK0034
        _selectedSort = SortOptions.FirstOrDefault(o => o.Mode == settings.SortMode) ?? SortOptions[0];
        _isListView = settings.ViewMode == AppViewMode.List;
#pragma warning restore MVVMTK0034

        LauncherVersionText = $"App Launcher v{VersionHelper.Format(updateService.CurrentVersion)}";

        // Keeps "Checked N min ago" current.
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _clock.Tick += (_, _) =>
        {
            if (_lastChecked is not null)
                OnPropertyChanged(nameof(LastCheckedText));
        };
        _clock.Start();

        _autoUpdater.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IAutoUpdater.AvailableUpdate))
                OnPropertyChanged(nameof(HasLauncherUpdate));
        };

        RefreshInstalledState();
    }

    /// <summary>Installed apps, filtered and sorted.</summary>
    public ObservableCollection<AppCardViewModel> InstalledApps { get; } = [];

    /// <summary>Apps that are not installed yet, filtered and sorted.</summary>
    public ObservableCollection<AppCardViewModel> AvailableApps { get; } = [];

    public IReadOnlyList<SortOption> SortOptions { get; }

    [ObservableProperty]
    private SortOption _selectedSort;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGridView))]
    private bool _isListView;

    public bool IsGridView => !IsListView;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyPropertyChangedFor(nameof(LastCheckedText), nameof(IsCheckedOk))]
    private bool _isRefreshing;

    // ===== Sidebar =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllSection), nameof(IsInstalledSection), nameof(IsUpdatesSection),
        nameof(InstalledHeader))]
    private LibrarySection _selectedSection;

    public bool IsAllSection => SelectedSection == LibrarySection.All;

    public bool IsInstalledSection => SelectedSection == LibrarySection.Installed;

    public bool IsUpdatesSection => SelectedSection == LibrarySection.Updates;

    public int AllCount => _counts.All;

    public int InstalledCount => _counts.Installed;

    /// <summary>Installed apps with a newer release (sidebar "Updates").</summary>
    public int UpdatesCount => _counts.Updates;

    // ===== Lists =====

    /// <summary>Title of the first list: "Installed applications" or "Updates available".</summary>
    public string InstalledHeader => LibraryView.InstalledHeader(SelectedSection);

    public bool HasInstalledApps => InstalledApps.Count > 0;

    public bool HasAvailableApps => AvailableApps.Count > 0;

    public bool HasNoMatches => InstalledApps.Count == 0 && AvailableApps.Count == 0;

    /// <summary>Both lists are shown (spacing between them).</summary>
    public bool HasBothLists => InstalledApps.Count > 0 && AvailableApps.Count > 0;

    /// <summary>Shown instead of the lists when nothing is visible.</summary>
    public string EmptyText => _sectionTotal > 0
        ? "No applications match your search."
        : SelectedSection switch
        {
            LibrarySection.Updates => "Everything is up to date.",
            LibrarySection.Installed => "No applications are installed yet.",
            _ => "No applications yet."
        };

    /// <summary>"Showing 6 of 7 installed applications".</summary>
    public string ShowingText => LibraryView.ShowingText(SelectedSection, InstalledApps.Count + AvailableApps.Count, _sectionTotal);

    // ===== Manage (multi-selection) =====

    /// <summary>Cards show check boxes and the batch bar is visible.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManageText))]
    private bool _isManaging;

    public string ManageText => IsManaging ? "Done" : "Manage";

    /// <summary>"Select all", or "Clear selection" once every visible app is checked.</summary>
    public string SelectAllText => AreAllVisibleSelected() ? "Clear selection" : "Select all";

    public string SelectionText => _batch.Selected switch
    {
        0 => "Select applications to install, update or remove them together.",
        1 => "1 selected",
        var n => $"{n} selected"
    };

    /// <summary>A batch (Install all / Update all / Install selected / Update selected) is running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallAllCommand), nameof(UpdateAllCommand), nameof(RemoveAllCommand),
        nameof(InstallSelectedCommand), nameof(UpdateSelectedCommand), nameof(RemoveSelectedCommand))]
    private bool _isBatchRunning;

    public int InstallableCount => _batch.Installable;

    public bool HasInstallable => _batch.CanInstallAll;

    public string InstallAllText => AppBatch.Label("Install all", _batch.Installable);

    /// <summary>Updates that can start now (the banner and "Update all").</summary>
    public int UpdateCount => _batch.Updatable;

    public bool HasUpdates => _batch.CanUpdateAll;

    public string UpdatesTitle => LibraryView.UpdatesTitle(_batch.Updatable);

    /// <summary>"ED Assistant  •  v1.0.48 is ready to install".</summary>
    public string UpdatesDetail => LibraryView.UpdatesDetail(_apps
        .Where(static a => a.CanUpdateNow)
        .Select(static a => (a.Name, a.LatestVersionText ?? string.Empty))
        .ToList());

    public bool HasRemovable => _batch.CanRemoveAll;

    public string RemoveAllText => AppBatch.Label("Remove all", _batch.Removable);

    /// <summary>Two or more apps are selected and at least one of them can be installed.</summary>
    public bool HasInstallableSelection => _batch.CanInstallSelected;

    public string InstallSelectedText => AppBatch.Label("Install selected", _batch.SelectedInstallable);

    /// <summary>Two or more apps are selected and at least one of them has an update.</summary>
    public bool HasUpdatableSelection => _batch.CanUpdateSelected;

    public string UpdateSelectedText => AppBatch.Label("Update selected", _batch.SelectedUpdatable);

    /// <summary>Two or more apps are selected and at least one of them is installed.</summary>
    public bool HasRemovableSelection => _batch.CanRemoveSelected;

    public string RemoveSelectedText => AppBatch.Label("Remove selected", _batch.SelectedRemovable);

    public bool HasLauncherUpdate => _autoUpdater.AvailableUpdate is not null;

    public string LauncherVersionText { get; }

    public Uri ReleasesUrl { get; } =
        new($"https://github.com/{GitHubUpdateService.Owner}/{GitHubUpdateService.Repository}/releases");

    /// <summary>Status bar: "Checked just now".</summary>
    public string LastCheckedText => LibraryView.CheckedText(IsRefreshing, _lastChecked, DateTimeOffset.Now);

    /// <summary>Green status dot: the last release check finished.</summary>
    public bool IsCheckedOk => !IsRefreshing && _lastChecked is not null;

    /// <summary>Status bar: "7 installed  ·  1 update available".</summary>
    public string SummaryText => LibraryView.Summary(_counts.Installed, _counts.Updates);

    /// <summary>
    /// Called once the window is shown: checks GitHub for the latest releases and, off the UI thread, removes
    /// installers / archives left in the temp folder by earlier runs (skipped if an operation already started).
    /// </summary>
    public Task InitializeAsync()
    {
        _ = Task.Run(_installer.CleanupDownloads);
        return RefreshAsync();
    }

    /// <summary>Re-reads the registry (e.g. an app was installed or removed outside of App Launcher).</summary>
    public void RefreshInstalledState()
    {
        _isViewDirty = false;
        _viewUpdateSuspensions++;
        try
        {
            foreach (var app in _apps)
                app.RefreshInstalled();
        }
        finally
        {
            _viewUpdateSuspensions--;
        }

        // Usually nothing changed (this runs on window activation): then there is nothing to rebuild.
        if (_isViewDirty || !_hasView)
            ApplyView();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsRefreshing = true;
        try
        {
            using var timeout = new CancellationTokenSource(ReleaseCheckTimeout);
            var results = await Task.WhenAll(_apps.Select(app => FetchAsync(app.App, timeout.Token)));

            _viewUpdateSuspensions++;
            try
            {
                for (var i = 0; i < _apps.Count; i++)
                    _apps[i].SetRelease(results[i].Release, results[i].Error);

                foreach (var app in _apps)
                    app.RefreshInstalled();
            }
            finally
            {
                _viewUpdateSuspensions--;
            }

            _lastChecked = DateTimeOffset.Now;

            var failed = results.FirstOrDefault(r => r.Error is not null);
            if (failed.Error is not null)
            {
                var toast = _toasts.Show("Could not check some releases", NotificationSeverity.Warning);
                toast.Details = failed.Error;
            }
        }
        finally
        {
            IsRefreshing = false;
            ApplyView();
        }
    }

    private bool CanRefresh() => !IsRefreshing;

    /// <summary>Installs every app that is not installed yet, one after another.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallAll))]
    private Task InstallAllAsync() =>
        RunBatchAsync(_apps, static a => a.CanInstallNow, static a => a.InstallCommand.ExecuteAsync(null),
            clearSelection: false);

    private bool CanInstallAll() => !IsBatchRunning && _batch.CanInstallAll;

    /// <summary>Updates every app that has a newer release, one after another.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateAll))]
    private Task UpdateAllAsync() =>
        RunBatchAsync(_apps, static a => a.CanUpdateNow, static a => a.UpdateCommand.ExecuteAsync(null),
            clearSelection: false);

    private bool CanUpdateAll() => !IsBatchRunning && _batch.CanUpdateAll;

    /// <summary>Installs the selected apps that are not installed yet, one after another.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallSelected))]
    private Task InstallSelectedAsync() =>
        RunBatchAsync(_apps.Where(static a => a.IsSelected), static a => a.CanInstallNow,
            static a => a.InstallCommand.ExecuteAsync(null), clearSelection: true);

    private bool CanInstallSelected() => !IsBatchRunning && _batch.CanInstallSelected;

    /// <summary>Updates the selected apps that have a newer release, one after another.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateSelected))]
    private Task UpdateSelectedAsync() =>
        RunBatchAsync(_apps.Where(static a => a.IsSelected), static a => a.CanUpdateNow,
            static a => a.UpdateCommand.ExecuteAsync(null), clearSelection: true);

    private bool CanUpdateSelected() => !IsBatchRunning && _batch.CanUpdateSelected;

    /// <summary>Removes every installed app, one after another, after a single confirmation.</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveAll))]
    private Task RemoveAllAsync() => RemoveBatchAsync(_apps, clearSelection: false);

    private bool CanRemoveAll() => !IsBatchRunning && _batch.CanRemoveAll;

    /// <summary>Removes the selected installed apps, one after another, after a single confirmation.</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveSelected))]
    private Task RemoveSelectedAsync() =>
        RemoveBatchAsync(_apps.Where(static a => a.IsSelected), clearSelection: true);

    private bool CanRemoveSelected() => !IsBatchRunning && _batch.CanRemoveSelected;

    private async Task RemoveBatchAsync(IEnumerable<AppCardViewModel> apps, bool clearSelection)
    {
        var targets = apps.Where(static a => a.CanRemoveNow).ToList();
        if (targets.Count == 0)
            return;

        // Guard while the dialog is open, so the buttons cannot start another batch behind it.
        IsBatchRunning = true;
        bool confirmed;
        try
        {
            var (title, message) = AppBatch.RemoveConfirmation(targets.Select(static a => a.Name).ToList());
            confirmed = await _dialogs.ConfirmAsync(title, message, "Remove", isDestructive: true);
        }
        finally
        {
            IsBatchRunning = false;
        }

        if (confirmed)
        {
            await RunBatchAsync(targets, static a => a.CanRemoveNow, static a => a.RemoveWithoutConfirmationAsync(),
                clearSelection);
        }
    }

    /// <param name="clearSelection">Unchecks each app once its operation finished.</param>
    private async Task RunBatchAsync(
        IEnumerable<AppCardViewModel> apps,
        Func<AppCardViewModel, bool> canRun,
        Func<AppCardViewModel, Task> run,
        bool clearSelection)
    {
        IsBatchRunning = true;
        try
        {
            Action<AppCardViewModel>? onCompleted = clearSelection ? static a => a.IsSelected = false : null;
            await AppBatch.RunAsync(apps, canRun, run, onCompleted);
        }
        finally
        {
            IsBatchRunning = false;
        }
    }

    [RelayCommand]
    private Task OpenSettingsAsync() => _dialogs.ShowSettingsAsync();

    [RelayCommand]
    private void ShowAllApps() => SelectedSection = LibrarySection.All;

    [RelayCommand]
    private void ShowInstalledApps() => SelectedSection = LibrarySection.Installed;

    [RelayCommand]
    private void ShowUpdates() => SelectedSection = LibrarySection.Updates;

    [RelayCommand]
    private void ToggleManage() => IsManaging = !IsManaging;

    /// <summary>Checks every visible app (and turns on Manage), or clears the selection if all are checked already.</summary>
    [RelayCommand]
    private void SelectAll()
    {
        var select = !AreAllVisibleSelected();
        foreach (var app in InstalledApps)
            app.IsSelected = select;
        foreach (var app in AvailableApps)
            app.IsSelected = select;

        if (select)
            IsManaging = true;
    }

    [RelayCommand]
    private void ShowGrid() => IsListView = false;

    [RelayCommand]
    private void ShowList() => IsListView = true;

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void OpenReleases() => OpenUrl(ReleasesUrl);

    private static void OpenUrl(Uri url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url.AbsoluteUri, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Debug.WriteLine($"Could not open {url}: {ex.Message}");
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyView();

    partial void OnSelectedSectionChanged(LibrarySection value) => ApplyView();

    /// <summary>Leaving Manage drops the selection, so hidden check boxes never drive a batch.</summary>
    partial void OnIsManagingChanged(bool value)
    {
        if (value)
            return;

        foreach (var app in _apps)
            app.IsSelected = false;
    }

    partial void OnSelectedSortChanged(SortOption value)
    {
        ApplyView();
        SaveViewSettings();
    }

    partial void OnIsListViewChanged(bool value) => SaveViewSettings();

    private async Task<(ReleaseInfo? Release, string? Error)> FetchAsync(ManagedApp app, CancellationToken cancellationToken)
    {
        try
        {
            var release = await _releaseClient.GetLatestReleaseAsync(
                app.Owner, app.Repository, app.InstallerAssetPattern, cancellationToken);
            return (release, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            Debug.WriteLine($"Release check of {app.Id} failed: {ex.Message}");
            var message = ex is OperationCanceledException ? "GitHub did not respond in time." : ex.Message;
            return (null, message);
        }
    }

    /// <summary>Rebuilds both lists from the current section, search text and sort order.</summary>
    private void ApplyView()
    {
        var section = SelectedSection;
        var inSection = _apps.Where(a => LibraryView.Includes(section, a.IsInstalled, a.IsUpdateAvailable)).ToList();
        _sectionTotal = inSection.Count;

        var query = SearchText.Trim();
        var visible = inSection.Where(a => query.Length == 0
                                           || a.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                                           || a.Tagline.Contains(query, StringComparison.OrdinalIgnoreCase)
                                           || a.Description.Contains(query, StringComparison.OrdinalIgnoreCase));

        visible = SelectedSort.Mode switch
        {
            AppSortMode.NameDescending => visible.OrderByDescending(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
            AppSortMode.RecentlyUpdated => visible
                .OrderByDescending(a => a.UpdatedAt ?? DateTimeOffset.MinValue)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => visible.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
        };

        var list = visible.ToList();
        Sync(InstalledApps, list.Where(a => a.IsInstalled).ToList());
        Sync(AvailableApps, list.Where(a => !a.IsInstalled).ToList());

        _hasView = true;

        OnPropertyChanged(nameof(HasInstalledApps));
        OnPropertyChanged(nameof(HasAvailableApps));
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(HasBothLists));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ShowingText));
        OnPropertyChanged(nameof(SelectAllText));
        OnUpdatesChanged();
        // Which apps have updates may change without the count changing (e.g. after a release check).
        OnPropertyChanged(nameof(UpdatesDetail));
    }

    /// <summary>
    /// Brings <paramref name="target"/> to the order of <paramref name="items"/> with the fewest changes: cards that
    /// stay visible are moved, not removed and re-added, so their (expensive) visuals are kept instead of re-created.
    /// </summary>
    private static void Sync(ObservableCollection<AppCardViewModel> target, IReadOnlyList<AppCardViewModel> items)
    {
        // Drop cards that are no longer visible here.
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!items.Contains(target[i]))
                target.RemoveAt(i);
        }

        // Insert new cards and move the others into place.
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (i < target.Count && ReferenceEquals(target[i], item))
                continue;

            var current = target.IndexOf(item);
            if (current < 0)
                target.Insert(i, item);
            else
                target.Move(current, i);
        }
    }

    private void OnAppPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Download progress raises PropertyChanged many times a second: react only to what the batch buttons use.
        switch (e.PropertyName)
        {
            case nameof(AppCardViewModel.IsUpdateAvailable):
                // An app that was just updated leaves the Updates section (one rebuild at the end while suspended).
                if (SelectedSection != LibrarySection.Updates)
                    OnUpdatesChanged();
                else if (_viewUpdateSuspensions == 0)
                    ApplyView();
                else
                    _isViewDirty = true;
                break;
            case nameof(AppCardViewModel.IsInstalled):
            case nameof(AppCardViewModel.CanInstall):
            case nameof(AppCardViewModel.IsBusy):
                OnUpdatesChanged();
                break;
            case nameof(AppCardViewModel.IsSelected):
                OnUpdatesChanged();
                OnPropertyChanged(nameof(SelectAllText));
                break;
        }
    }

    private bool AreAllVisibleSelected()
    {
        if (InstalledApps.Count + AvailableApps.Count == 0)
            return false;

        foreach (var app in InstalledApps)
        {
            if (!app.IsSelected)
                return false;
        }

        foreach (var app in AvailableApps)
        {
            if (!app.IsSelected)
                return false;
        }

        return true;
    }

    /// <summary>Recounts the sidebar and the batch buttons; raises notifications only if a count changed.</summary>
    private void OnUpdatesChanged()
    {
        var counts = LibraryView.Count(_apps, static a => a.IsInstalled, static a => a.IsUpdateAvailable);
        if (counts != _counts)
        {
            _counts = counts;
            OnPropertyChanged(nameof(AllCount));
            OnPropertyChanged(nameof(InstalledCount));
            OnPropertyChanged(nameof(UpdatesCount));
            OnPropertyChanged(nameof(SummaryText));
        }

        var batch = AppBatch.Count(
            _apps,
            static a => a.IsSelected,
            static a => a.CanInstallNow,
            static a => a.CanUpdateNow,
            static a => a.CanRemoveNow);

        if (batch == _batch)
            return;

        _batch = batch;

        OnPropertyChanged(nameof(InstallableCount));
        OnPropertyChanged(nameof(HasInstallable));
        OnPropertyChanged(nameof(InstallAllText));
        OnPropertyChanged(nameof(UpdateCount));
        OnPropertyChanged(nameof(HasUpdates));
        OnPropertyChanged(nameof(UpdatesTitle));
        OnPropertyChanged(nameof(UpdatesDetail));
        OnPropertyChanged(nameof(HasRemovable));
        OnPropertyChanged(nameof(RemoveAllText));
        OnPropertyChanged(nameof(HasInstallableSelection));
        OnPropertyChanged(nameof(InstallSelectedText));
        OnPropertyChanged(nameof(HasUpdatableSelection));
        OnPropertyChanged(nameof(UpdateSelectedText));
        OnPropertyChanged(nameof(HasRemovableSelection));
        OnPropertyChanged(nameof(RemoveSelectedText));
        OnPropertyChanged(nameof(SelectionText));

        InstallAllCommand.NotifyCanExecuteChanged();
        UpdateAllCommand.NotifyCanExecuteChanged();
        RemoveAllCommand.NotifyCanExecuteChanged();
        InstallSelectedCommand.NotifyCanExecuteChanged();
        UpdateSelectedCommand.NotifyCanExecuteChanged();
        RemoveSelectedCommand.NotifyCanExecuteChanged();
    }

    private void SaveViewSettings()
    {
        var current = _settingsService.Current;
        var viewMode = IsListView ? AppViewMode.List : AppViewMode.Grid;
        if (current.ViewMode == viewMode && current.SortMode == SelectedSort.Mode)
            return;

        try
        {
            _settingsService.Save(current with { ViewMode = viewMode, SortMode = SelectedSort.Mode });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Remembering the view is a convenience; never fail because of it.
            Debug.WriteLine($"Could not save view settings: {ex.Message}");
        }
    }
}

/// <summary>An entry of the Sort combo box.</summary>
public sealed record SortOption(AppSortMode Mode, string Label)
{
    public override string ToString() => Label;
}
