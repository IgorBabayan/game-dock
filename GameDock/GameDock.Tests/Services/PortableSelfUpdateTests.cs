using GameDock.Services.Updates;
using GameDock.Tests.Support;

namespace GameDock.Tests.Services;

public class PortableSelfUpdateTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _app;

    public PortableSelfUpdateTests()
    {
        _app = _temp.Combine("GameDock");
        ReleaseArchive.WriteFiles(_app, new Dictionary<string, string>
        {
            ["GameDock"] = "old exe",
            ["install.sh"] = "old install",
            ["GameDock.dll"] = "old dll",
            ["user-notes.txt"] = "kept"
        });
    }

    public void Dispose() => _temp.Dispose();

    private static Dictionary<string, string> NewVersion => new()
    {
        ["GameDock"] = "new exe",
        ["install.sh"] = "new install",
        ["GameDock.dll"] = "new dll",
        ["runtimes/linux-x64/native/libnew.so"] = "new native"
    };

    [Fact]
    public void IsUpdatableCopy_ReleaseFolder_True()
    {
        Assert.True(PortableSelfUpdate.IsUpdatableCopy(_app));
    }

    [Fact]
    public void IsUpdatableCopy_WithoutInstallScript_False()
    {
        // A development build: dotnet run / publish output has no install.sh.
        File.Delete(Path.Combine(_app, "install.sh"));

        Assert.False(PortableSelfUpdate.IsUpdatableCopy(_app));
    }

    [Fact]
    public void IsUpdatableCopy_WithoutExecutable_False()
    {
        File.Delete(Path.Combine(_app, "GameDock"));

        Assert.False(PortableSelfUpdate.IsUpdatableCopy(_app));
    }

    [Fact]
    public void Stage_UnpacksNextToTheAppWithoutTouchingIt()
    {
        var archive = ReleaseArchive.Create(_temp, _temp.Combine("u.tar.gz"), NewVersion);

        var staged = PortableSelfUpdate.Stage(archive, _app);

        Assert.Equal(Path.Combine(PortableSelfUpdate.GetStagingFolder(_app), "GameDock"), staged);
        Assert.Equal("new exe", File.ReadAllText(Path.Combine(staged, "GameDock")));
        Assert.Equal("old exe", File.ReadAllText(Path.Combine(_app, "GameDock")));
    }

    [Fact]
    public void Stage_ArchiveWithoutRootFolder_UsesTheStagingFolder()
    {
        var archive = ReleaseArchive.Create(_temp, _temp.Combine("u.tar.gz"), NewVersion, withRootFolder: false);

        var staged = PortableSelfUpdate.Stage(archive, _app);

        Assert.Equal(PortableSelfUpdate.GetStagingFolder(_app), staged);
    }

    [Fact]
    public void Stage_ArchiveWithoutApp_ThrowsAndLeavesNothingBehind()
    {
        var archive = ReleaseArchive.Create(_temp, _temp.Combine("u.tar.gz"),
            new Dictionary<string, string> { ["readme.txt"] = "x" });

        Assert.Throws<InvalidDataException>(() => PortableSelfUpdate.Stage(archive, _app));
        Assert.False(Directory.Exists(PortableSelfUpdate.GetStagingFolder(_app)));
    }

    [Fact]
    public void Stage_ReplacesAnEarlierStagedUpdate()
    {
        var leftover = Path.Combine(PortableSelfUpdate.GetStagingFolder(_app), "GameDock", "stale.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        File.WriteAllText(leftover, "stale");
        var archive = ReleaseArchive.Create(_temp, _temp.Combine("u.tar.gz"), NewVersion);

        PortableSelfUpdate.Stage(archive, _app);

        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public void Stage_MakesTheExecutableRunnable()
    {
        if (OperatingSystem.IsWindows())
            return;

        var archive = ReleaseArchive.Create(_temp, _temp.Combine("u.tar.gz"), NewVersion);
        var staged = PortableSelfUpdate.Stage(archive, _app);

        Assert.True((File.GetUnixFileMode(Path.Combine(staged, "GameDock")) & UnixFileMode.UserExecute) != 0);
    }

    [Fact]
    public void Apply_ReplacesFilesAddsNewOnesAndKeepsOthers()
    {
        var archive = ReleaseArchive.Create(_temp, _temp.Combine("u.tar.gz"), NewVersion);
        var staged = PortableSelfUpdate.Stage(archive, _app);

        var executable = PortableSelfUpdate.Apply(staged, _app);

        Assert.Equal(Path.Combine(Path.GetFullPath(_app), "GameDock"), executable);
        Assert.Equal("new exe", File.ReadAllText(executable));
        Assert.Equal("new dll", File.ReadAllText(Path.Combine(_app, "GameDock.dll")));
        Assert.Equal("new install", File.ReadAllText(Path.Combine(_app, "install.sh")));
        Assert.Equal("new native", File.ReadAllText(Path.Combine(_app, "runtimes", "linux-x64", "native", "libnew.so")));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(_app, "user-notes.txt")));
        Assert.False(Directory.Exists(PortableSelfUpdate.GetStagingFolder(_app)));
    }

    [Fact]
    public void Apply_ReplacesAnOpenFile()
    {
        if (OperatingSystem.IsWindows())
            return;

        var archive = ReleaseArchive.Create(_temp, _temp.Combine("u.tar.gz"), NewVersion);
        var staged = PortableSelfUpdate.Stage(archive, _app);

        // Like the running executable / loaded libraries: a rename works while the old file is open.
        using var open = File.OpenRead(Path.Combine(_app, "GameDock.dll"));
        PortableSelfUpdate.Apply(staged, _app);

        Assert.Equal("new dll", File.ReadAllText(Path.Combine(_app, "GameDock.dll")));
    }

    [Fact]
    public void Apply_FolderOutsideStaging_Throws()
    {
        var elsewhere = _temp.Combine("elsewhere");
        ReleaseArchive.WriteFiles(elsewhere, NewVersion);

        Assert.Throws<ArgumentException>(() => PortableSelfUpdate.Apply(elsewhere, _app));
        Assert.Equal("old exe", File.ReadAllText(Path.Combine(_app, "GameDock")));
    }

    [Fact]
    public void Apply_StagingWithoutExecutable_Throws()
    {
        var staged = Path.Combine(PortableSelfUpdate.GetStagingFolder(_app), "GameDock");
        ReleaseArchive.WriteFiles(staged, new Dictionary<string, string> { ["GameDock.dll"] = "new dll" });

        Assert.Throws<InvalidDataException>(() => PortableSelfUpdate.Apply(staged, _app));
        Assert.Equal("old dll", File.ReadAllText(Path.Combine(_app, "GameDock.dll")));
    }

    [Fact]
    public void DeleteStaging_NothingStaged_DoesNotThrow()
    {
        PortableSelfUpdate.DeleteStaging(_app);
        PortableSelfUpdate.DeleteStaging(_temp.Combine("missing"));
    }
}
