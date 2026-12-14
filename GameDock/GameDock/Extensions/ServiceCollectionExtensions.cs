using GameDock.Presentation.Services;
using GameDock.Presentation.Services.Toasts;
using GameDock.Presentation.ViewModels;
using GameDock.Presentation.Views;
using GameDock.Services.GitHub;
using GameDock.Services.Installation;
using GameDock.Services.Platform;
using GameDock.Services.Settings;
using GameDock.Services.Updates;

namespace GameDock.Extensions;

static class ServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddApplicationServices() => services
            .AddInfrastructure()
            .AddPresentation();

        private IServiceCollection AddInfrastructure()
        {
            services.AddSingleton<ISettingsService, JsonSettingsService>();
            services.AddSingleton<IGitHubReleaseClient, GitHubReleaseClient>();

            // App Launcher's own updates
            services.AddSingleton<IUpdateService, GitHubUpdateService>();

            if (OperatingSystem.IsWindows())
            {
                // Managed apps (Inno Setup installers registered under ...\Uninstall\{AppId}_is1)
                services.AddSingleton<IInstalledAppRegistry, InnoSetupRegistry>();
                services.AddSingleton<IAppInstaller, InnoSetupInstaller>();
            }
            else
            {
                // Linux / macOS: portable release archives unpacked into the user's data folder
                services.AddSingleton<IInstalledAppRegistry, PortableAppRegistry>();
                services.AddSingleton<IAppInstaller, PortableAppInstaller>();
            }

            // Application menu entry (.desktop file): Linux only.
            if (OperatingSystem.IsLinux())
                services.AddSingleton<IDesktopEntryService, LinuxDesktopEntryService>();
            else
                services.AddSingleton<IDesktopEntryService, NullDesktopEntryService>();

            return services;
        }

        private IServiceCollection AddPresentation()
        {
            // Services
            services.AddSingleton<IDialogService, DialogService>();
            services.AddSingleton<IToastService, ToastService>();
            services.AddSingleton<IAutoUpdater, AutoUpdater>();

            // Shell
            services.AddSingleton<MainViewModel>();
            services.AddSingleton<MainWindow>();

            // Settings (new instance every time the dialog opens)
            services.AddTransient<SettingsViewModel>();
            services.AddTransient<SettingsWindow>();

            return services;
        }
    }
}
