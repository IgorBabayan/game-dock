using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GameDock.Extensions;
using GameDock.Presentation.Services;
using GameDock.Presentation.Views;
using GameDock.Services.Updates;

namespace GameDock;

/// <summary>
/// Composition root: builds the DI container and creates the main window from it.
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _services;

    /// <summary>Root service provider. Prefer constructor injection; use this only where XAML creates objects for you.</summary>
    public static IServiceProvider Services =>
        (Current as App)?._services ?? throw new InvalidOperationException("Services are not initialized yet.");

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        _services = new ServiceCollection()
            .AddApplicationServices()
            .BuildServiceProvider(new ServiceProviderOptions
            {
#if DEBUG
                // Walks every registration on build: useful while developing, pure startup cost in release builds.
                ValidateOnBuild = true,
                ValidateScopes = true
#endif
            });

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = _services.GetRequiredService<MainWindow>();
            desktop.MainWindow = mainWindow;
            desktop.Exit += (_, _) => _services.Dispose();

            // Auto-update runs in the background once the window is on screen and reports through toasts:
            // download progress, then a countdown before the launcher restarts into the new version.
            mainWindow.Opened += OnMainWindowOpened;

            // Another copy was started: it exits right away and asks this one to show its window instead.
            Program.InstanceGuard?.StartListening(() => Dispatcher.UIThread.Post(BringMainWindowToFront));
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void OnMainWindowOpened(object? sender, EventArgs e)
    {
        if (sender is MainWindow window)
            window.Opened -= OnMainWindowOpened;

        if (_services is not null)
            _ = RunAutoUpdateAsync(_services);

        // A copy that updated itself from a release before Native AOT still has the old .NET runtime next to it.
        // Off the UI thread, after the window is on screen; one stat call when there is nothing to remove.
        if (OperatingSystem.IsLinux())
            _ = Task.Run(ManagedRuntimeCleanup.Run);
    }

    private static void BringMainWindowToFront()
    {
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow window })
            window.BringToFront();
    }

    private static async Task RunAutoUpdateAsync(IServiceProvider services)
    {
        try
        {
            await services.GetRequiredService<IAutoUpdater>().RunOnStartupAsync();
        }
        catch (Exception ex)
        {
            // An update problem must never take the launcher down.
            System.Diagnostics.Debug.WriteLine($"Auto-update failed: {ex}");
        }
    }
}
