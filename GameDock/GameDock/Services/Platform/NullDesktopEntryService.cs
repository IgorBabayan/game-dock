namespace GameDock.Services.Platform;

/// <summary>Windows: the installer registers App Launcher with the system.</summary>
public sealed class NullDesktopEntryService : IDesktopEntryService
{
    public bool IsSupported => false;

    public Task<string> CreateAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<string>(new PlatformNotSupportedException(
            "Desktop files are only used on Linux."));
}
