using Avalonia;
using GameDock.Services.Platform;

namespace GameDock;

internal static class Program
{
    /// <summary>
    /// Passed by the installer when it starts the new version after an auto-update: the old version may still be
    /// shutting down, so wait for its single-instance lock instead of just activating it.
    /// </summary>
    internal const string AfterUpdateArgument = "--after-update";

    private static readonly TimeSpan AfterUpdateLockWait = TimeSpan.FromSeconds(30);

    /// <summary>How long a second copy waits for the running one to accept "show your window".</summary>
    private static readonly TimeSpan ActivationTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Single-instance lock of this process; <c>null</c> in the visual designer.</summary>
    internal static SingleInstanceGuard? InstanceGuard { get; private set; }

    /// <summary>
    /// Entry point. Don't use any Avalonia, third-party APIs or any SynchronizationContext-reliant code before
    /// AppMain is called: things aren't initialized yet and stuff might break.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // Checked before Avalonia starts: a second copy exits in milliseconds without creating any UI.
        var wait = args.Contains(AfterUpdateArgument, StringComparer.OrdinalIgnoreCase)
            ? AfterUpdateLockWait
            : TimeSpan.Zero;

        using var guard = SingleInstanceGuard.TryAcquire(PlatformInfo.SettingsFolder, wait);
        if (guard is null)
        {
            SingleInstanceGuard.SignalRunningInstance(PlatformInfo.SettingsFolder, ActivationTimeout);
            return 0;
        }

        InstanceGuard = guard;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Avalonia configuration; also used by the visual designer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Bundled UI font, so the launcher looks the same on Linux and macOS (Segoe UI is used where present).
            .WithInterFont()
            .LogToTrace();
}
