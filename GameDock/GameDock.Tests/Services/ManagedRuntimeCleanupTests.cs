using GameDock.Services.Updates;
using GameDock.Tests.Support;

namespace GameDock.Tests.Services;

/// <summary>
/// A copy that updated itself from a release before Native AOT keeps the .NET runtime of that release: the native
/// build removes it on start.
/// </summary>
public class ManagedRuntimeCleanupTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _app;

    public ManagedRuntimeCleanupTests()
    {
        // A release before Native AOT, after the native version was moved over it.
        _app = _temp.Combine("GameDock");
        ReleaseArchive.WriteFiles(_app, new Dictionary<string, string>
        {
            ["GameDock"] = "native exe",
            ["install.sh"] = "install",
            ["app-launcher.png"] = "icon",
            ["libSkiaSharp.so"] = "skia",
            ["libHarfBuzzSharp.so"] = "harfbuzz",
            ["GameDock.dll"] = "old app",
            ["Avalonia.Base.dll"] = "old assembly",
            ["System.Private.CoreLib.dll"] = "old assembly",
            ["GameDock.deps.json"] = "{}",
            ["GameDock.runtimeconfig.json"] = "{}",
            ["createdump"] = "old tool",
            ["libcoreclr.so"] = "old runtime",
            ["libclrjit.so"] = "old runtime",
            ["libhostfxr.so"] = "old runtime",
            ["libSystem.Native.so"] = "old runtime",
            ["user-notes.txt"] = "kept",
            ["plugins/Extra.dll"] = "kept"
        });
    }

    public void Dispose() => _temp.Dispose();

    private string[] Files() =>
        Directory.EnumerateFiles(_app, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(_app, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void Run_NativeBuild_RemovesOldRuntimeAndKeepsEverythingElse()
    {
        var removed = ManagedRuntimeCleanup.Run(_app, isNativeBuild: true);

        Assert.Equal(10, removed);
        Assert.Equal(
            [
                "GameDock", "app-launcher.png", "install.sh", "libHarfBuzzSharp.so", "libSkiaSharp.so",
                "plugins/Extra.dll", "user-notes.txt"
            ],
            Files());
    }

    [Fact]
    public void Run_NativeBuild_SecondRunHasNothingToDo()
    {
        ManagedRuntimeCleanup.Run(_app, isNativeBuild: true);
        var files = Files();

        Assert.Equal(0, ManagedRuntimeCleanup.Run(_app, isNativeBuild: true));
        Assert.Equal(files, Files());
    }

    [Fact]
    public void Run_BuildOnDotNetRuntime_RemovesNothing()
    {
        // Development and test builds need every one of these files.
        var files = Files();

        Assert.Equal(0, ManagedRuntimeCleanup.Run(_app, isNativeBuild: false));
        Assert.Equal(files, Files());
    }

    [Fact]
    public void Run_FolderThatIsNotAReleaseCopy_RemovesNothing()
    {
        File.Delete(Path.Combine(_app, PortableSelfUpdate.MarkerFileName));
        var files = Files();

        Assert.Equal(0, ManagedRuntimeCleanup.Run(_app, isNativeBuild: true));
        Assert.Equal(files, Files());
    }

    [Fact]
    public void Run_NativeCopyWithoutOldRuntime_RemovesNothing()
    {
        // No GameDock.dll: a fresh native install. A library that only looks like the old runtime stays.
        File.Delete(Path.Combine(_app, ManagedRuntimeCleanup.MarkerFileName));
        var files = Files();

        Assert.Equal(0, ManagedRuntimeCleanup.Run(_app, isNativeBuild: true));
        Assert.Equal(files, Files());
    }

    [Fact]
    public void Run_NeverRemovesNativeLibrariesTheAppStillShips()
    {
        File.WriteAllText(Path.Combine(_app, "libFutureNative.so"), "new native library");

        ManagedRuntimeCleanup.Run(_app, isNativeBuild: true);

        Assert.True(File.Exists(Path.Combine(_app, "libFutureNative.so")));
        Assert.DoesNotContain("libSkiaSharp.so", ManagedRuntimeCleanup.RuntimeFiles);
        Assert.DoesNotContain("libHarfBuzzSharp.so", ManagedRuntimeCleanup.RuntimeFiles);
        Assert.DoesNotContain(PortableSelfUpdate.ExecutableName, ManagedRuntimeCleanup.RuntimeFiles);
        Assert.DoesNotContain(PortableSelfUpdate.MarkerFileName, ManagedRuntimeCleanup.RuntimeFiles);
    }

    [Fact]
    public void Run_FileThatCannotBeRemoved_KeepsTheMarkerSoTheNextStartRetries()
    {
        var marker = Path.Combine(_app, ManagedRuntimeCleanup.MarkerFileName);

        if (OperatingSystem.IsWindows())
        {
            // An open file can't be deleted on Windows.
            using (File.Open(Path.Combine(_app, "Avalonia.Base.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Equal(8, ManagedRuntimeCleanup.Run(_app, isNativeBuild: true));

            Assert.True(File.Exists(marker));
            Assert.Equal(2, ManagedRuntimeCleanup.Run(_app, isNativeBuild: true));
        }
        else
        {
            // root deletes from read-only folders too: nothing to simulate there.
            if (Environment.IsPrivilegedProcess)
                return;

            var mode = File.GetUnixFileMode(_app);
            File.SetUnixFileMode(_app, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                Assert.Equal(0, ManagedRuntimeCleanup.Run(_app, isNativeBuild: true));
            }
            finally
            {
                File.SetUnixFileMode(_app, mode);
            }

            Assert.True(File.Exists(marker));
            Assert.Equal(10, ManagedRuntimeCleanup.Run(_app, isNativeBuild: true));
        }

        Assert.False(File.Exists(marker));
        Assert.False(File.Exists(Path.Combine(_app, "Avalonia.Base.dll")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Run_NoFolder_DoesNothing(string folder)
    {
        Assert.Equal(0, ManagedRuntimeCleanup.Run(folder, isNativeBuild: true));
    }

    [Fact]
    public void Run_MissingFolder_DoesNotThrow()
    {
        Assert.Equal(0, ManagedRuntimeCleanup.Run(_temp.Combine("missing"), isNativeBuild: true));
    }

    [Fact]
    public void Run_OnTheTestRuntime_IsNotANativeBuild()
    {
        // The tests run on the .NET runtime, where the real entry point must never delete anything.
        Assert.False(ManagedRuntimeCleanup.IsNativeBuild);
        Assert.Equal(0, ManagedRuntimeCleanup.Run());
    }

    [Fact]
    public void RuntimeFiles_AreExactNamesInTheAppFolder()
    {
        Assert.All(ManagedRuntimeCleanup.RuntimeFiles, name =>
        {
            Assert.Equal(Path.GetFileName(name), name);
            Assert.DoesNotContain('*', name);
            Assert.DoesNotContain('?', name);
        });
        Assert.Equal(ManagedRuntimeCleanup.RuntimeFiles.Length,
            ManagedRuntimeCleanup.RuntimeFiles.Distinct(StringComparer.Ordinal).Count());
    }
}
