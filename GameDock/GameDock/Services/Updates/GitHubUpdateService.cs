using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using GameDock.Services.GitHub;
using GameDock.Services.Platform;

namespace GameDock.Services.Updates;

/// <summary>
/// Uses the latest published GitHub Release of <c>IgorBabayan/game-dock</c>
/// (created by <c>.github/workflows/release-installer.yml</c>) as the update source.
/// Windows: the Inno Setup installer is downloaded and run silently. Linux: the portable archive for this machine is
/// downloaded, unpacked next to the running copy and swapped in (see <see cref="PortableSelfUpdate"/>). macOS: the
/// build for this machine is only reported (the user downloads it from the release page).
/// Builds that carry the update public key (all CI builds) only accept installers with a valid
/// <c>&lt;installer&gt;.sig</c> made with the matching private key (<c>UPDATE_SIGNING_KEY</c>).
/// </summary>
public sealed partial class GitHubUpdateService : IUpdateService, IDisposable
{
    public const string Owner = "IgorBabayan";
    public const string Repository = "game-dock";

    /// <summary>Inno Setup always names the uninstaller of the first install like this.</summary>
    private const string UninstallerFileName = "unins000.exe";

    /// <summary>
    /// Windows: <c>GameDock-Setup-0.1.12.exe</c>; Linux / macOS: <c>GameDock-0.1.12-linux-x64.tar.gz</c>,
    /// <c>GameDock-0.1.12-osx-arm64.zip</c>...
    /// </summary>
    private static readonly Regex InstallerPattern = OperatingSystem.IsWindows()
        ? WindowsInstallerPattern()
        : PlatformInfo.PortableArchivePattern("GameDock-");

    private static readonly string DownloadFolder =
        Path.Combine(Path.GetTempPath(), "GameDock", "Updates");

    private readonly IGitHubReleaseClient _releaseClient;

    /// <summary>Folder of the running copy (the one a Linux update replaces).</summary>
    private readonly string _appDirectory;

    /// <summary>Loaded on the first download only: checking for updates never pays for parsing the key.</summary>
    private readonly Lazy<ISignatureVerifier?> _signatureVerifier;

    public GitHubUpdateService(IGitHubReleaseClient releaseClient)
        : this(releaseClient, UpdateSignatureVerifier.LoadEmbedded)
    {
    }

    /// <summary>Tests: a custom key (or none).</summary>
    internal GitHubUpdateService(IGitHubReleaseClient releaseClient, Func<ISignatureVerifier?> signatureVerifierFactory)
        : this(releaseClient, signatureVerifierFactory, AppContext.BaseDirectory, OperatingSystem.IsLinux())
    {
    }

    /// <summary>Tests: a custom app folder, and whether it is updated the Linux way.</summary>
    internal GitHubUpdateService(
        IGitHubReleaseClient releaseClient,
        Func<ISignatureVerifier?> signatureVerifierFactory,
        string appDirectory,
        bool updatesInPlace)
    {
        ArgumentNullException.ThrowIfNull(releaseClient);
        ArgumentNullException.ThrowIfNull(signatureVerifierFactory);
        ArgumentException.ThrowIfNullOrWhiteSpace(appDirectory);

        _releaseClient = releaseClient;
        _appDirectory = appDirectory;
        _signatureVerifier = new Lazy<ISignatureVerifier?>(signatureVerifierFactory);

        var version = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
        CurrentVersion = VersionHelper.Normalize(version);
        UpdatesInPlace = updatesInPlace && PortableSelfUpdate.IsUpdatableCopy(appDirectory);
        IsInstalled = UpdatesInPlace ||
                      (OperatingSystem.IsWindows() && File.Exists(Path.Combine(appDirectory, UninstallerFileName)));
    }

    /// <summary>A Linux release copy: updates are unpacked and swapped in, not run as an installer.</summary>
    internal bool UpdatesInPlace { get; }

    public Version CurrentVersion { get; }

    public bool IsInstalled { get; }

    public bool CanNotifyOnly => !IsInstalled && !OperatingSystem.IsWindows();

    public async Task<ReleaseInfo?> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        var release = await _releaseClient
            .GetLatestReleaseAsync(Owner, Repository, InstallerPattern, cancellationToken)
            .ConfigureAwait(false);

        return release is { Installer: not null } && release.Version > CurrentVersion ? release : null;
    }

    public async Task<string> DownloadAsync(
        ReleaseInfo update,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        var installer = update.Installer
                        ?? throw new InvalidDataException($"The release has no {PlatformInfo.InstallerKind}.");

        // null only for local builds without an embedded key: those have nothing to verify against.
        var signatureVerifier = _signatureVerifier.Value;
        if (signatureVerifier is null)
            Debug.WriteLine("No update public key is built in: the installer signature is not checked.");

        var downloaded = await _releaseClient
            .DownloadAsync(installer, DownloadFolder, progress, signatureVerifier, cancellationToken)
            .ConfigureAwait(false);

        if (!UpdatesInPlace)
            return downloaded;

        // Unpacked off the UI thread now, so the restart after the countdown only renames files.
        return await Task.Run(() => PortableSelfUpdate.Stage(downloaded, _appDirectory, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    public void LaunchInstaller(string installerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installerPath);

        if (UpdatesInPlace)
        {
            StartUpdatedCopy(PortableSelfUpdate.Apply(installerPath, _appDirectory));
            return;
        }

        // Only the start matters (the app exits right after): release the process handle immediately.
        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = BuildInstallerArguments(Path.Combine(DownloadFolder, "install.log")),
            // Shell execute lets Windows show the UAC prompt if the app was installed for all users.
            UseShellExecute = true,
            WorkingDirectory = DownloadFolder
        })?.Dispose();
    }

    /// <summary>
    /// Starts the new version, which waits for this copy's single-instance lock (<c>--after-update</c>) instead of
    /// just activating it.
    /// </summary>
    private void StartUpdatedCopy(string executable)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            WorkingDirectory = _appDirectory
        };
        startInfo.ArgumentList.Add(Program.AfterUpdateArgument);

        // Only the start matters (the app exits right after): release the process handle immediately.
        Process.Start(startInfo)?.Dispose();
    }

    /// <summary>Command line of the silent update installer.</summary>
    /// <remarks>
    /// /VERYSILENT              no wizard and no progress window
    /// /CLOSEAPPLICATIONS       close this app if it is still running when files are replaced
    /// /NORESTARTAPPLICATIONS   do not let Restart Manager start it again...
    /// /RELAUNCH=1              ...because the installer script starts it itself after installation (it does so after
    ///                          any silent install; the switch is kept for installers built before that change)
    /// </remarks>
    internal static string BuildInstallerArguments(string logPath) =>
        $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /NORESTARTAPPLICATIONS /RELAUNCH=1 /LOG=\"{logPath}\"";

    public void OpenReleasePage(ReleaseInfo update)
    {
        ArgumentNullException.ThrowIfNull(update);

        var page = update.PageUrl ?? new Uri($"https://github.com/{Owner}/{Repository}/releases/latest");
        try
        {
            Process.Start(new ProcessStartInfo { FileName = page.AbsoluteUri, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Debug.WriteLine($"Could not open {page}: {ex.Message}");
        }
    }

    public void CleanupDownloads()
    {
        try
        {
            if (Directory.Exists(DownloadFolder))
                Directory.Delete(DownloadFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file may still be locked by a finishing installer; it will be removed next time.
            Debug.WriteLine($"Update cleanup failed: {ex.Message}");
        }

        // An update staged before a cancelled restart.
        if (UpdatesInPlace)
            PortableSelfUpdate.DeleteStaging(_appDirectory);
    }

    /// <summary>Releases the update public key (a native crypto handle), if it was ever loaded.</summary>
    public void Dispose()
    {
        // IsValueCreated is false when the key was never needed or failed to load: nothing to release then.
        if (_signatureVerifier.IsValueCreated && _signatureVerifier.Value is IDisposable verifier)
            verifier.Dispose();
    }

    [GeneratedRegex(@"^GameDock-Setup.*\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsInstallerPattern();
}
