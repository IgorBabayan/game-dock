using GameDock.Services.GitHub;

namespace GameDock.Services.Updates;

/// <summary>Checks GitHub Releases of App Launcher itself for a newer version and installs it.</summary>
public interface IUpdateService
{
    /// <summary>Version of the running application (Major.Minor.Build).</summary>
    Version CurrentVersion { get; }

    /// <summary>
    /// True when the app can update itself: on Windows a copy installed with Inno Setup (the uninstaller sits next to
    /// the exe), on Linux a copy unpacked from a release archive (<c>install.sh</c> sits next to the executable).
    /// Updates are never applied to development builds.
    /// </summary>
    bool IsInstalled { get; }

    /// <summary>
    /// True where updates cannot be installed automatically (macOS, Linux development builds): a newer release is
    /// only announced, with a link to its download page.
    /// </summary>
    bool CanNotifyOnly { get; }

    /// <summary>Opens the web page of <paramref name="update"/> (or the latest release) in the browser.</summary>
    void OpenReleasePage(ReleaseInfo update);

    /// <summary>Returns the latest release if it is newer than <see cref="CurrentVersion"/>, otherwise <c>null</c>.</summary>
    Task<ReleaseInfo?> CheckForUpdateAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads and verifies the installer (size, SHA-256 and, in builds with the update public key, its signature),
    /// returning the local file path. On Linux the archive is also unpacked and the staged folder is returned.
    /// </summary>
    /// <exception cref="InvalidDataException">The release has no installer, or it failed a check.</exception>
    Task<string> DownloadAsync(ReleaseInfo update, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts the installer silently. The installer closes this app, installs the update and starts the app again,
    /// so the caller must shut the application down right after this returns. On Linux the staged files are swapped in
    /// and the new version is started (it waits for this copy to exit).
    /// </summary>
    /// <param name="installerPath">Installer returned by <see cref="DownloadAsync"/>.</param>
    void LaunchInstaller(string installerPath);

    /// <summary>Removes installers downloaded by previous updates. Never throws.</summary>
    void CleanupDownloads();
}
