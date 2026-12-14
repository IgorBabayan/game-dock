using System.Formats.Tar;
using System.IO.Compression;

namespace GameDock.Services.Updates;

/// <summary>
/// Updates an unpacked Linux release of App Launcher (<c>GameDock-&lt;version&gt;-linux-&lt;arch&gt;.tar.gz</c>, which holds
/// a <c>GameDock/</c> folder) in place, so the application menu entry made by <c>install.sh</c> keeps working.
/// </summary>
/// <remarks>
/// Two steps, so the slow part never runs on the UI thread and never touches the running copy before the user's
/// restart countdown has finished:
/// <list type="number">
/// <item><see cref="Stage"/> unpacks the archive into <c>&lt;app&gt;/.update</c> (same file system as the app, so the
/// next step only renames).</item>
/// <item><see cref="Apply"/> renames every new file over the old one. A rename never fails on a running executable or
/// a loaded library (the process keeps the old inode open), so this takes milliseconds and needs no helper process.</item>
/// </list>
/// </remarks>
internal static class PortableSelfUpdate
{
    /// <summary>The app's executable in the release folder.</summary>
    internal const string ExecutableName = "GameDock";

    /// <summary>Shipped only in release archives (<c>packaging/build-linux.sh</c>): marks a copy that may update itself.</summary>
    internal const string MarkerFileName = "install.sh";

    internal const string StagingFolderName = ".update";

    /// <summary>Top-level folder of the release archive.</summary>
    private const string ArchiveRootName = "GameDock";

    /// <summary>
    /// True for a copy unpacked from a release archive. Development builds (no <c>install.sh</c>) are never updated.
    /// Two stat calls: cheap enough for startup.
    /// </summary>
    public static bool IsUpdatableCopy(string appDirectory) =>
        File.Exists(Path.Combine(appDirectory, ExecutableName)) &&
        File.Exists(Path.Combine(appDirectory, MarkerFileName));

    public static string GetStagingFolder(string appDirectory) => Path.Combine(appDirectory, StagingFolderName);

    /// <summary>Unpacks <paramref name="archivePath"/> next to the running copy.</summary>
    /// <returns>The folder holding the new files, to pass to <see cref="Apply"/>.</returns>
    /// <exception cref="InvalidDataException">The archive has no App Launcher executable.</exception>
    public static string Stage(string archivePath, string appDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(appDirectory);

        var staging = GetStagingFolder(appDirectory);
        DeleteStaging(appDirectory);
        Directory.CreateDirectory(staging);

        try
        {
            Extract(archivePath, staging, cancellationToken);

            var root = Path.Combine(staging, ArchiveRootName);
            if (!File.Exists(Path.Combine(root, ExecutableName)))
            {
                root = staging;
                if (!File.Exists(Path.Combine(root, ExecutableName)))
                    throw new InvalidDataException("The update archive does not contain App Launcher.");
            }

            EnsureExecutable(Path.Combine(root, ExecutableName));
            return root;
        }
        catch
        {
            DeleteStaging(appDirectory);
            throw;
        }
    }

    /// <summary>
    /// Moves every file staged by <see cref="Stage"/> over the running copy (the executable last) and removes the
    /// staging folder. Files the new version no longer ships are left alone.
    /// </summary>
    /// <returns>Path of the new executable.</returns>
    public static string Apply(string stagedRoot, string appDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(appDirectory);

        var app = Path.GetFullPath(appDirectory);
        var source = Path.GetFullPath(stagedRoot);
        var staging = Path.GetFullPath(GetStagingFolder(app));

        // Only ever move files that Stage put there.
        if (!IsSameOrInside(source, staging))
            throw new ArgumentException("The update was not staged for this copy of App Launcher.", nameof(stagedRoot));

        var newExecutable = Path.Combine(source, ExecutableName);
        if (!File.Exists(newExecutable))
            throw new InvalidDataException("The staged update does not contain App Launcher.");

        var createdFolders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(source, "*", new EnumerationOptions
                 {
                     RecurseSubdirectories = true,
                     AttributesToSkip = 0
                 }))
        {
            if (string.Equals(file, newExecutable, StringComparison.Ordinal))
                continue;

            MoveInto(file, Path.Combine(app, Path.GetRelativePath(source, file)), createdFolders);
        }

        // Last: until here the old executable is still the one that starts.
        var executable = Path.Combine(app, ExecutableName);
        File.Move(newExecutable, executable, overwrite: true);

        DeleteStaging(app);
        return executable;
    }

    /// <summary>Removes a staged update (cancelled restart or failed update). Never throws.</summary>
    public static void DeleteStaging(string appDirectory)
    {
        var staging = GetStagingFolder(appDirectory);
        try
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not remove {staging}: {ex.Message}");
        }
    }

    private static void MoveInto(string file, string target, HashSet<string> createdFolders)
    {
        var folder = Path.GetDirectoryName(target)!;
        if (createdFolders.Add(folder))
            Directory.CreateDirectory(folder);

        File.Move(file, target, overwrite: true);
    }

    private static void Extract(string archive, string destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ZipFile.ExtractToDirectory(archive, destination, overwriteFiles: true);
            return;
        }

        using var file = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.SequentialScan);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        // Keeps file modes; rejects entries that would land outside the folder.
        TarFile.ExtractToDirectory(gzip, destination, overwriteFiles: true);
    }

    private static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return;

        var mode = File.GetUnixFileMode(path);
        if ((mode & UnixFileMode.UserExecute) == 0)
            File.SetUnixFileMode(path,
                mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var root = Path.TrimEndingDirectorySeparator(folder);
        return string.Equals(trimmed, root, StringComparison.Ordinal) ||
               trimmed.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
