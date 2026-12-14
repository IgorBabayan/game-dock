using System.Text;
using Avalonia.Platform;

namespace GameDock.Services.Platform;

/// <summary>
/// Linux: writes <c>$XDG_DATA_HOME/applications/app-launcher.desktop</c> and
/// <c>$XDG_DATA_HOME/icons/hicolor/256x256/apps/app-launcher.png</c> (per user, no root needed), pointing at the running
/// copy. Adopted from ED Assistant's DesktopService; the entry matches <c>packaging/linux/install.sh</c>.
/// </summary>
/// <remarks>
/// Menus watch the applications folder, so no helper process (<c>update-desktop-database</c>) is started. Both files are
/// written to a temporary name and renamed, so a menu never reads a half-written entry.
/// </remarks>
public sealed class LinuxDesktopEntryService : IDesktopEntryService
{
    internal const string DesktopFileName = "app-launcher.desktop";
    internal const string IconName = "app-launcher";

    /// <summary>The apphost of a release / published build (Avalonia's WM class is the same name).</summary>
    internal const string ExecutableName = "GameDock";

    private static readonly Uri IconAsset = new("avares://GameDock/Assets/logo.png");

    /// <summary>No BOM: some desktop environments refuse entries that start with one.</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _dataHome;
    private readonly Func<string> _getExecutablePath;
    private readonly Func<Stream> _openIcon;

    public LinuxDesktopEntryService()
        : this(
            GetDataHome(Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
                    Environment.SpecialFolderOption.DoNotVerify)),
            // Resolved on use: a copy whose path cannot be determined still opens Settings.
            () => ResolveExecutablePath(Environment.GetEnvironmentVariable("APPIMAGE"), Environment.ProcessPath,
                AppContext.BaseDirectory),
            () => AssetLoader.Open(IconAsset))
    {
    }

    /// <summary>Tests: a custom data folder, executable and icon.</summary>
    internal LinuxDesktopEntryService(string dataHome, Func<string> getExecutablePath, Func<Stream> openIcon)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataHome);
        ArgumentNullException.ThrowIfNull(getExecutablePath);
        ArgumentNullException.ThrowIfNull(openIcon);

        _dataHome = dataHome;
        _getExecutablePath = getExecutablePath;
        _openIcon = openIcon;
    }

    public bool IsSupported => true;

    internal string DesktopFilePath => Path.Combine(_dataHome, "applications", DesktopFileName);

    internal string IconPath => Path.Combine(_dataHome, "icons", "hicolor", "256x256", "apps", IconName + ".png");

    public async Task<string> CreateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Built first: an unusable path fails before anything is written.
        var content = Build(_getExecutablePath());

        var iconPath = IconPath;
        var desktopPath = DesktopFilePath;
        var iconTemp = iconPath + ".tmp";
        var desktopTemp = desktopPath + ".tmp";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(iconPath)!);
            await using (var source = _openIcon())
            await using (var target = new FileStream(iconTemp, FileMode.Create, FileAccess.Write, FileShare.None,
                             bufferSize: 16 * 1024, useAsync: true))
            {
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(desktopPath)!);
            await File.WriteAllTextAsync(desktopTemp, content, Utf8NoBom, cancellationToken).ConfigureAwait(false);

            // rwxr-xr-x like ED Assistant: some desktops only launch entries that are marked executable.
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(desktopTemp,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            // Icon first, so the menu never shows the new entry without its icon.
            File.Move(iconTemp, iconPath, overwrite: true);
            File.Move(desktopTemp, desktopPath, overwrite: true);
            return desktopPath;
        }
        catch
        {
            TryDelete(iconTemp);
            TryDelete(desktopTemp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover .tmp file is replaced by the next attempt.
        }
    }

    /// <summary>Contents of the <c>.desktop</c> file that starts <paramref name="executablePath"/>.</summary>
    /// <exception cref="ArgumentException">The path contains a line break (a desktop entry cannot hold it).</exception>
    internal static string Build(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (executablePath.AsSpan().ContainsAny('\n', '\r'))
            throw new ArgumentException("The application path contains a line break.", nameof(executablePath));

        var workingDirectory = GetPosixDirectory(executablePath);

        return new StringBuilder(512)
            .Append("[Desktop Entry]\n")
            .Append("Type=Application\n")
            .Append("Name=App Launcher\n")
            .Append("Comment=Launcher and updater for gaming tools and companion applications\n")
            .Append("Exec=").Append(QuoteExecArgument(executablePath)).Append('\n')
            .Append("Path=").Append(EscapeString(workingDirectory)).Append('\n')
            .Append("Icon=").Append(IconName).Append('\n')
            .Append("Terminal=false\n")
            .Append("Categories=Game;Utility;\n")
            .Append("StartupWMClass=").Append(ExecutableName).Append('\n')
            .ToString();
    }

    /// <summary>
    /// One quoted <c>Exec</c> argument. The quoting rule escapes <c>" ` $ \</c> with a backslash, then the general
    /// string rule doubles every backslash, so e.g. <c>$</c> becomes <c>\\$</c> and <c>\</c> becomes <c>\\\\</c>
    /// (the unambiguous forms of the Desktop Entry Specification). <c>%</c> becomes <c>%%</c> (not a field code).
    /// </summary>
    internal static string QuoteExecArgument(string value)
    {
        var builder = new StringBuilder(value.Length + 8).Append('"');

        foreach (var c in value)
        {
            switch (c)
            {
                case '"' or '`' or '$':
                    builder.Append(@"\\").Append(c);
                    break;
                case '\\':
                    builder.Append(@"\\\\");
                    break;
                case '%':
                    builder.Append("%%");
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }

        return builder.Append('"').ToString();
    }

    /// <summary>General string escaping for values such as <c>Path</c>: a backslash is written as <c>\\</c>.</summary>
    internal static string EscapeString(string value) => value.Replace(@"\", @"\\", StringComparison.Ordinal);

    /// <summary>
    /// Folder of a Linux path, split on <c>/</c> only. <see cref="Path.GetDirectoryName(string)"/> is not used: it
    /// follows the OS the code runs on (on Windows it treats <c>\</c> as a separator and rewrites <c>/</c>).
    /// </summary>
    internal static string GetPosixDirectory(string path)
    {
        var separator = path.TrimEnd('/').LastIndexOf('/');
        return separator <= 0 ? "/" : path[..separator];
    }

    /// <summary>
    /// <c>$XDG_DATA_HOME</c> when it is set to an absolute path (relative values are invalid by the XDG spec),
    /// otherwise <c>~/.local/share</c>. Linux paths: joined with <c>/</c> whatever OS the code runs on.
    /// </summary>
    internal static string GetDataHome(string? xdgDataHome, string userProfile) =>
        !string.IsNullOrWhiteSpace(xdgDataHome) && xdgDataHome.StartsWith('/')
            ? xdgDataHome
            : userProfile.TrimEnd('/') + "/.local/share";

    /// <summary>
    /// The file the menu entry starts: the AppImage when running from one (<c>$APPIMAGE</c>; the process itself runs
    /// from a temporary mount), otherwise the running executable. When started as <c>dotnet GameDock.dll</c> the
    /// apphost next to the assembly is used instead of the shared <c>dotnet</c> host.
    /// </summary>
    /// <exception cref="InvalidOperationException">No executable could be determined.</exception>
    internal static string ResolveExecutablePath(string? appImage, string? processPath, string baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(appImage))
            return appImage;

        if (!string.IsNullOrWhiteSpace(processPath) &&
            !string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.Ordinal))
            return processPath;

        var appHost = Path.Combine(baseDirectory, ExecutableName);
        return File.Exists(appHost)
            ? appHost
            : throw new InvalidOperationException("Cannot determine the App Launcher executable.");
    }
}
