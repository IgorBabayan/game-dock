using System.Runtime.CompilerServices;

namespace GameDock.Services.Updates;

/// <summary>
/// Removes the .NET runtime that older Linux releases shipped next to the executable (about 220 files, 110 MB).
/// App Launcher is now one native executable, and <see cref="PortableSelfUpdate.Apply"/> leaves files the new
/// version no longer ships alone, so a copy that updated itself would keep them forever.
/// </summary>
/// <remarks>
/// Windows needs nothing here: the installer removes the same files (<c>[InstallDelete]</c> in
/// <c>installer/GameDock.iss</c>).
/// </remarks>
internal static class ManagedRuntimeCleanup
{
    /// <summary>
    /// The managed app itself: only releases before Native AOT have it. Removed last, so a cleanup that was
    /// interrupted starts again on the next launch.
    /// </summary>
    internal const string MarkerFileName = "GameDock.dll";

    /// <summary>
    /// Everything a self-contained .NET publish put in the folder besides <c>*.dll</c>. An exact list: the native
    /// libraries the app still needs (Skia, HarfBuzz, whatever a later version adds) must never match.
    /// </summary>
    internal static readonly string[] RuntimeFiles =
    [
        "GameDock.deps.json",
        "GameDock.runtimeconfig.json",
        "createdump",
        "libclrgc.so",
        "libclrgcexp.so",
        "libclrjit.so",
        "libcoreclr.so",
        "libcoreclrtraceptprovider.so",
        "libhostfxr.so",
        "libhostpolicy.so",
        "libmscordaccore.so",
        "libmscordbi.so",
        "libSystem.Globalization.Native.so",
        "libSystem.IO.Compression.Native.so",
        "libSystem.Native.so",
        "libSystem.Net.Security.Native.so",
        "libSystem.Security.Cryptography.Native.OpenSsl.so"
    ];

    /// <summary>
    /// True in the Native AOT build only. A build that runs on the .NET runtime (development, tests) needs every
    /// one of these files.
    /// </summary>
    internal static bool IsNativeBuild => !RuntimeFeature.IsDynamicCodeSupported;

    /// <summary>Cleans the folder of the running copy. Never throws; safe to call on every start.</summary>
    public static int Run() => Run(AppContext.BaseDirectory, IsNativeBuild);

    /// <summary>
    /// Removes the old runtime from <paramref name="appDirectory"/> when it is a release copy
    /// (<see cref="PortableSelfUpdate.IsUpdatableCopy"/>) that still has it. Only files directly in the folder are
    /// touched. A start with nothing to clean costs one stat call.
    /// </summary>
    /// <returns>Number of files removed.</returns>
    internal static int Run(string appDirectory, bool isNativeBuild)
    {
        if (!isNativeBuild || string.IsNullOrWhiteSpace(appDirectory))
            return 0;

        var removed = 0;
        try
        {
            var marker = Path.Combine(appDirectory, MarkerFileName);
            if (!File.Exists(marker) || !PortableSelfUpdate.IsUpdatableCopy(appDirectory))
                return 0;

            var complete = true;
            foreach (var file in Directory.EnumerateFiles(appDirectory, "*.dll"))
            {
                // Windows matches "*.dll" against short 8.3 names too; an exact check costs nothing.
                if (!file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(file), MarkerFileName, StringComparison.Ordinal))
                    continue;

                if (TryDelete(file))
                    removed++;
                else
                    complete = false;
            }

            foreach (var name in RuntimeFiles)
            {
                var file = Path.Combine(appDirectory, name);
                if (!File.Exists(file))
                    continue;

                if (TryDelete(file))
                    removed++;
                else
                    complete = false;
            }

            // Kept while anything is left, so the next start tries again.
            if (complete && TryDelete(marker))
                removed++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not clean {appDirectory}: {ex.Message}");
        }

        return removed;
    }

    private static bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not remove {file}: {ex.Message}");
            return false;
        }
    }
}
