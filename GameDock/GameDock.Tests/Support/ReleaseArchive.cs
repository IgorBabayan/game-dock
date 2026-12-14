using System.Formats.Tar;
using System.IO.Compression;

namespace GameDock.Tests.Support;

/// <summary>Builds Linux release archives of App Launcher (<c>GameDock/</c> folder, like <c>build-linux.sh</c>).</summary>
internal static class ReleaseArchive
{
    /// <summary>A shell script that records its arguments in <c>started</c> next to itself and exits.</summary>
    public const string RecordingExecutable = "#!/bin/sh\nprintf '%s' \"$*\" > \"$(dirname \"$0\")/started\"\n";

    /// <summary>
    /// Writes <paramref name="files"/> (relative path → content) under a <c>GameDock/</c> folder into a
    /// <c>.tar.gz</c> at <paramref name="archivePath"/>; the <c>GameDock</c> file is made executable.
    /// </summary>
    public static string Create(TempDirectory temp, string archivePath, IReadOnlyDictionary<string, string> files,
        bool withRootFolder = true)
    {
        var source = temp.Combine("archive-source-" + Guid.NewGuid().ToString("N"));
        var root = withRootFolder ? Path.Combine(source, "GameDock") : source;
        WriteFiles(root, files);

        using (var file = File.Create(archivePath))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        {
            TarFile.CreateFromDirectory(source, gzip, includeBaseDirectory: false);
        }

        Directory.Delete(source, recursive: true);
        return archivePath;
    }

    /// <summary>Writes files into <paramref name="folder"/>; the <c>GameDock</c> file is made executable.</summary>
    public static void WriteFiles(string folder, IReadOnlyDictionary<string, string> files)
    {
        foreach (var (relative, content) in files)
        {
            var path = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);

            if (!OperatingSystem.IsWindows() && relative == "GameDock")
                File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101);
        }
    }
}
