using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace GameDock.Services.Platform;

/// <summary>The operating system App Launcher runs on, and what that means for installers and data folders.</summary>
public static class PlatformInfo
{
    /// <summary>.NET-style runtime identifier of this machine: <c>win-x64</c>, <c>linux-arm64</c>, <c>osx-arm64</c>...</summary>
    public static string RuntimeId { get; } = $"{OsId}-{ArchitectureId(RuntimeInformation.OSArchitecture)}";

    /// <summary>"Windows", "macOS" or "Linux".</summary>
    public static string OsName { get; } =
        OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";

    /// <summary>What a release must contain to be installable here, e.g. "Windows installer" or "Linux build".</summary>
    public static string InstallerKind { get; } = OperatingSystem.IsWindows() ? "Windows installer" : $"{OsName} build";

    /// <summary>Card status when the latest release has nothing for this platform.</summary>
    public static string MissingInstallerStatus { get; } = $"No {InstallerKind}";

    /// <summary>
    /// Per-user settings folder: <c>%APPDATA%\GameDock</c> on Windows (unchanged from earlier versions),
    /// <c>~/.config/GameDock</c> on Linux and <c>~/Library/Application Support/GameDock</c> on macOS.
    /// </summary>
    public static string SettingsFolder { get; } = Path.Combine(
        GetFolder(OperatingSystem.IsMacOS()
            ? Environment.SpecialFolder.LocalApplicationData
            : Environment.SpecialFolder.ApplicationData),
        "GameDock");

    /// <summary>
    /// Machine-local data App Launcher can rebuild (such as the release cache): <c>%LOCALAPPDATA%\GameDock</c>,
    /// <c>~/.local/share/GameDock</c> or <c>~/Library/Application Support/GameDock</c>.
    /// </summary>
    public static string LocalDataFolder { get; } = Path.Combine(
        GetFolder(Environment.SpecialFolder.LocalApplicationData),
        "GameDock");

    /// <summary>
    /// Where portable (archive) builds of the managed apps are unpacked on Linux and macOS:
    /// <c>~/.local/share/GameDock/Apps</c> or <c>~/Library/Application Support/GameDock/Apps</c>.
    /// </summary>
    public static string PortableAppsFolder { get; } = Path.Combine(
        GetFolder(Environment.SpecialFolder.LocalApplicationData),
        "GameDock",
        "Apps");

    /// <summary>
    /// Matches portable archives for this machine, named <c>&lt;prefix&gt;&lt;version&gt;-&lt;rid&gt;.tar.gz</c>
    /// (or <c>.tgz</c> / <c>.zip</c>), e.g. <c>ED.Assistant-1.0.42-linux-x64.tar.gz</c>.
    /// </summary>
    /// <remarks>Built once per app at startup; interpreted (not compiled) because it runs a handful of times.</remarks>
    public static Regex PortableArchivePattern(string fileNamePrefix) => new(
        $@"^{Regex.Escape(fileNamePrefix)}.*-{Regex.Escape(RuntimeId)}\.(tar\.gz|tgz|zip)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Architecture as AppImage file names spell it: <c>x86_64</c>, <c>aarch64</c> (other architectures unchanged).
    /// </summary>
    public static string AppImageArchitecture { get; } = RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x86_64",
        Architecture.Arm64 => "aarch64",
        var other => ArchitectureId(other)
    };

    /// <summary>
    /// Matches single-file Linux AppImages for this machine, named <c>&lt;prefix&gt;&lt;version&gt;-&lt;arch&gt;.AppImage</c>,
    /// e.g. <c>keynova-0.1.0-x86_64.AppImage</c>.
    /// </summary>
    public static Regex AppImagePattern(string fileNamePrefix) => new(
        $@"^{Regex.Escape(fileNamePrefix)}.*-{Regex.Escape(AppImageArchitecture)}\.AppImage$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Matches any Linux build for this machine: a portable archive (see <see cref="PortableArchivePattern"/>)
    /// or a single-file AppImage (see <see cref="AppImagePattern"/>), e.g. <c>ED.Assistant-1.0.86-linux-x64.tar.gz</c>
    /// or <c>ED.Assistant-1.0.86-x86_64.AppImage</c>. One combined pattern, so the release assets are scanned once.
    /// </summary>
    public static Regex LinuxBuildPattern(string fileNamePrefix) => new(
        $@"^{Regex.Escape(fileNamePrefix)}.*-({Regex.Escape(RuntimeId)}\.(tar\.gz|tgz|zip)|{Regex.Escape(AppImageArchitecture)}\.AppImage)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>An AppImage is installed as is (copied and made executable), not unpacked.</summary>
    public static bool IsAppImage(string fileName) =>
        fileName.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// DoNotVerify: on a fresh Linux account <c>~/.config</c> or <c>~/.local/share</c> may not exist yet, and the
    /// default lookup would then return an empty string (= the current directory). The folders are created on write.
    /// </summary>
    private static string GetFolder(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    private static string OsId =>
        OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";

    private static string ArchitectureId(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        Architecture.Arm => "arm",
        _ => architecture.ToString().ToLowerInvariant()
    };
}
