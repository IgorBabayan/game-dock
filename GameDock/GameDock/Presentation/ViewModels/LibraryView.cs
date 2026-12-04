using System.Globalization;

namespace GameDock.Presentation.ViewModels;

/// <summary>Sidebar navigation of the library: which apps the main area lists.</summary>
public enum LibrarySection
{
    /// <summary>Installed apps first, then the apps that can be installed.</summary>
    All,

    /// <summary>Installed apps only.</summary>
    Installed,

    /// <summary>Installed apps that have a newer release.</summary>
    Updates
}

/// <summary>State line of an app card ("Up to date", "Update available", ...); also picks its color.</summary>
public enum AppStatus
{
    /// <summary>Installed, but the latest release is not known yet (before the first check).</summary>
    Installed,

    UpToDate,

    UpdateAvailable,

    AvailableToInstall,

    /// <summary>Not installed and cannot be installed: no release, no build for this platform or the check failed.</summary>
    Unavailable
}

/// <summary>How many apps each sidebar entry stands for. Compared by value to skip redundant notifications.</summary>
public readonly record struct LibraryCounts(int All, int Installed, int Updates);

/// <summary>
/// Texts and filtering of the library screen (sidebar, update banner, cards, status bar).
/// Free of UI types so it can be unit tested.
/// </summary>
public static class LibraryView
{
    /// <summary>Dates are shown in English like the rest of the UI ("Dec 4, 2026").</summary>
    private static readonly CultureInfo English = CultureInfo.InvariantCulture;

    /// <summary>Whether an app belongs to <paramref name="section"/>.</summary>
    public static bool Includes(LibrarySection section, bool isInstalled, bool isUpdateAvailable) => section switch
    {
        LibrarySection.Installed => isInstalled,
        LibrarySection.Updates => isUpdateAvailable,
        _ => true
    };

    /// <summary>Tallies the sidebar counters in a single pass.</summary>
    public static LibraryCounts Count<T>(IReadOnlyList<T> items, Func<T, bool> isInstalled, Func<T, bool> isUpdateAvailable)
    {
        int installed = 0, updates = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (isInstalled(items[i]))
                installed++;
            if (isUpdateAvailable(items[i]))
                updates++;
        }

        return new LibraryCounts(items.Count, installed, updates);
    }

    /// <summary>Title of the first list on the page.</summary>
    public static string InstalledHeader(LibrarySection section) =>
        section == LibrarySection.Updates ? "Updates available" : "Installed applications";

    /// <summary>"Showing 6 of 7 installed applications" under the lists; empty when the section has no apps.</summary>
    public static string ShowingText(LibrarySection section, int shown, int total)
    {
        if (total <= 0)
            return string.Empty;

        var noun = section switch
        {
            LibrarySection.Installed => "installed applications",
            LibrarySection.Updates => total == 1 ? "update" : "updates",
            _ => "applications"
        };

        return $"Showing {shown} of {total} {noun}";
    }

    /// <summary>Banner title: "1 update available", "3 updates available".</summary>
    public static string UpdatesTitle(int count) => count == 1 ? "1 update available" : $"{count} updates available";

    /// <summary>
    /// Banner line under the title: "ED Assistant  •  v1.0.48 is ready to install",
    /// "ED Assistant and Exile Lens are ready to update", "ED Assistant, Exile Lens and 2 more are ready to update".
    /// </summary>
    public static string UpdatesDetail(IReadOnlyList<(string Name, string Version)> updates) => updates.Count switch
    {
        0 => string.Empty,
        1 => $"{updates[0].Name}  •  v{updates[0].Version} is ready to install",
        2 => $"{updates[0].Name} and {updates[1].Name} are ready to update",
        _ => $"{updates[0].Name}, {updates[1].Name} and {updates.Count - 2} more are ready to update"
    };

    /// <summary>Right side of the status bar: "7 installed  ·  1 update available".</summary>
    public static string Summary(int installed, int updates)
    {
        var state = updates switch
        {
            0 => "everything up to date",
            1 => "1 update available",
            _ => $"{updates} updates available"
        };

        return $"{installed} installed  ·  {state}";
    }

    /// <summary>Left side of the status bar: "Checked just now", "Checked 5 min ago", ...</summary>
    public static string CheckedText(bool isChecking, DateTimeOffset? lastChecked, DateTimeOffset now)
    {
        if (isChecking)
            return "Checking for updates…";
        if (lastChecked is not { } checkedAt)
            return "Not checked yet";

        var elapsed = now - checkedAt;
        var ago = elapsed.TotalMinutes < 1 ? "just now"
            : elapsed.TotalHours < 1 ? $"{(int)elapsed.TotalMinutes} min ago"
            : elapsed.TotalDays < 1 ? $"{(int)elapsed.TotalHours} h ago"
            : $"{(int)elapsed.TotalDays} d ago";

        return $"Checked {ago}";
    }

    /// <summary>State of a card, in order of importance.</summary>
    public static AppStatus ResolveStatus(bool isInstalled, bool isUpdateAvailable, bool canInstall, bool hasRelease)
    {
        if (isUpdateAvailable)
            return AppStatus.UpdateAvailable;
        if (isInstalled)
            return hasRelease ? AppStatus.UpToDate : AppStatus.Installed;
        return canInstall ? AppStatus.AvailableToInstall : AppStatus.Unavailable;
    }

    /// <param name="missingInstallerText">Shown when the latest release has no build for this platform.</param>
    public static string StatusText(AppStatus status, bool hasReleaseError, bool hasRelease, string missingInstallerText) =>
        status switch
        {
            AppStatus.UpToDate => "Up to date",
            AppStatus.UpdateAvailable => "Update available",
            AppStatus.AvailableToInstall => "Available to install",
            AppStatus.Unavailable when hasReleaseError => "Release info unavailable",
            AppStatus.Unavailable => hasRelease ? missingInstallerText : "No release yet",
            _ => hasReleaseError ? "Release info unavailable" : "Installed"
        };

    /// <summary>Card line "v1.0.47  ·  Dec 4, 2026" (version and release date, each optional).</summary>
    public static string MetaText(string? version, DateTimeOffset? releasedAt)
    {
        var date = releasedAt?.ToString("MMM d, yyyy", English);
        return (version, date) switch
        {
            (not null, not null) => $"v{version}  ·  {date}",
            (not null, null) => $"v{version}",
            (null, not null) => $"Released {date}",
            _ => "Version unknown"
        };
    }

    /// <summary>Main button of a card: "Update to v1.0.48", "Open application" or "Install".</summary>
    public static string PrimaryText(bool isUpdateAvailable, bool isInstalled, string? latestVersion) =>
        isUpdateAvailable && latestVersion is not null ? $"Update to v{latestVersion}"
        : isInstalled ? "Open application"
        : "Install";
}
