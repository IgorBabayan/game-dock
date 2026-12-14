namespace GameDock.Services.Platform;

/// <summary>
/// Adds App Launcher to the desktop's application menu: a freedesktop.org <c>.desktop</c> file plus its icon
/// (same entry as <c>packaging/linux/install.sh</c>, so either one replaces the other).
/// </summary>
public interface IDesktopEntryService
{
    /// <summary>True where application menu entries are made from <c>.desktop</c> files (Linux).</summary>
    bool IsSupported { get; }

    /// <summary>Writes (or replaces) the menu entry and its icon for the running copy.</summary>
    /// <returns>Full path of the written <c>.desktop</c> file.</returns>
    /// <exception cref="PlatformNotSupportedException">When <see cref="IsSupported"/> is <c>false</c>.</exception>
    Task<string> CreateAsync(CancellationToken cancellationToken = default);
}
