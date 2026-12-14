using GameDock.Services.Platform;
using GameDock.Tests.Support;

namespace GameDock.Tests.Services;

public class LinuxDesktopEntryServiceTests
{
    private static readonly byte[] IconBytes = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    private static LinuxDesktopEntryService Create(string dataHome, string executable = "/opt/GameDock/GameDock") =>
        new(dataHome, () => executable, () => new MemoryStream(IconBytes));

    [Fact]
    public void Build_WritesTheSameEntryAsInstallSh()
    {
        var content = LinuxDesktopEntryService.Build("/opt/GameDock/GameDock");

        Assert.Equal(
            "[Desktop Entry]\n" +
            "Type=Application\n" +
            "Name=App Launcher\n" +
            "Comment=Launcher and updater for gaming tools and companion applications\n" +
            "Exec=\"/opt/GameDock/GameDock\"\n" +
            "Path=/opt/GameDock\n" +
            "Icon=app-launcher\n" +
            "Terminal=false\n" +
            "Categories=Game;Utility;\n" +
            "StartupWMClass=GameDock\n",
            content);
    }

    [Theory]
    [InlineData("/home/me/My Apps/GameDock", "\"/home/me/My Apps/GameDock\"")]
    [InlineData("/a/50%/GameDock", "\"/a/50%%/GameDock\"")]
    [InlineData("/a/$HOME/GameDock", "\"/a/\\\\$HOME/GameDock\"")]
    [InlineData("/a/\"q\"/GameDock", "\"/a/\\\\\"q\\\\\"/GameDock\"")]
    [InlineData("/a/`x`/GameDock", "\"/a/\\\\`x\\\\`/GameDock\"")]
    [InlineData("/a/b\\c/GameDock", "\"/a/b\\\\\\\\c/GameDock\"")]
    public void QuoteExecArgument_UsesTheUnambiguousSpecForms(string path, string expected)
    {
        Assert.Equal(expected, LinuxDesktopEntryService.QuoteExecArgument(path));
    }

    [Fact]
    public void Build_PathWithBackslash_EscapesTheWorkingDirectory()
    {
        var content = LinuxDesktopEntryService.Build("/a/b\\c/GameDock");

        Assert.Contains("\nPath=/a/b\\\\c\n", content);
    }

    [Theory]
    [InlineData("/a/b\n[Desktop Entry]/GameDock")]
    [InlineData("/a/b\r/GameDock")]
    public void Build_LineBreakInPath_Throws(string path)
    {
        Assert.Throws<ArgumentException>(() => LinuxDesktopEntryService.Build(path));
    }

    [Theory]
    [InlineData("/opt/GameDock/GameDock", "/opt/GameDock")]
    [InlineData("/a/b\\c/GameDock", "/a/b\\c")]
    [InlineData("/GameDock", "/")]
    [InlineData("GameDock", "/")]
    public void GetPosixDirectory_SplitsOnSlashOnly(string path, string expected)
    {
        // Same result on every OS: a backslash is part of a Linux file name, not a separator.
        Assert.Equal(expected, LinuxDesktopEntryService.GetPosixDirectory(path));
    }

    [Theory]
    [InlineData("/xdg/data", "/home/me/", "/xdg/data")]
    [InlineData(null, "/home/me/", "/home/me/.local/share")]
    [InlineData("C:\\data", "/home/me", "/home/me/.local/share")]
    [InlineData("/xdg/data", "/home/me", "/xdg/data")]
    [InlineData(null, "/home/me", "/home/me/.local/share")]
    [InlineData("", "/home/me", "/home/me/.local/share")]
    [InlineData("relative/data", "/home/me", "/home/me/.local/share")]
    public void GetDataHome_FollowsXdgRules(string? xdgDataHome, string profile, string expected)
    {
        Assert.Equal(expected, LinuxDesktopEntryService.GetDataHome(xdgDataHome, profile));
    }

    [Fact]
    public void ResolveExecutablePath_PrefersTheAppImage()
    {
        Assert.Equal("/home/me/AppLauncher.AppImage",
            LinuxDesktopEntryService.ResolveExecutablePath("/home/me/AppLauncher.AppImage", "/tmp/.mount_x/GameDock", "/x"));
    }

    [Fact]
    public void ResolveExecutablePath_UsesTheRunningExecutable()
    {
        Assert.Equal("/opt/GameDock/GameDock",
            LinuxDesktopEntryService.ResolveExecutablePath(null, "/opt/GameDock/GameDock", "/opt/GameDock/"));
    }

    [Fact]
    public void ResolveExecutablePath_StartedByDotnet_UsesTheAppHost()
    {
        using var temp = new TempDirectory();
        var appHost = temp.Combine(LinuxDesktopEntryService.ExecutableName);
        File.WriteAllText(appHost, string.Empty);

        Assert.Equal(appHost, LinuxDesktopEntryService.ResolveExecutablePath(null, "/usr/bin/dotnet", temp.Path));
    }

    [Fact]
    public void ResolveExecutablePath_NothingUsable_Throws()
    {
        using var temp = new TempDirectory();

        Assert.Throws<InvalidOperationException>(() =>
            LinuxDesktopEntryService.ResolveExecutablePath(null, "/usr/bin/dotnet", temp.Path));
    }

    [Fact]
    public async Task CreateAsync_WritesTheEntryAndTheIcon()
    {
        using var temp = new TempDirectory();
        var service = Create(temp.Path);

        var path = await service.CreateAsync();

        Assert.Equal(temp.Combine("applications", "app-launcher.desktop"), path);
        Assert.Equal(LinuxDesktopEntryService.Build("/opt/GameDock/GameDock"), await File.ReadAllTextAsync(path));
        Assert.Equal(IconBytes,
            await File.ReadAllBytesAsync(temp.Combine("icons", "hicolor", "256x256", "apps", "app-launcher.png")));

        // No BOM and no temporary files left behind.
        Assert.Equal((byte)'[', (await File.ReadAllBytesAsync(path))[0]);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CreateAsync_IsExecutableForTheDesktop()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var temp = new TempDirectory();
        var path = await Create(temp.Path).CreateAsync();

        Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public async Task CreateAsync_Again_ReplacesTheOldEntry()
    {
        using var temp = new TempDirectory();
        await Create(temp.Path, "/old/GameDock/GameDock").CreateAsync();

        var path = await Create(temp.Path, "/new/GameDock/GameDock").CreateAsync();

        var content = await File.ReadAllTextAsync(path);
        Assert.Contains("Exec=\"/new/GameDock/GameDock\"", content);
        Assert.DoesNotContain("/old/", content);
    }

    [Fact]
    public async Task CreateAsync_UnusablePath_WritesNothing()
    {
        using var temp = new TempDirectory();
        var service = new LinuxDesktopEntryService(temp.Path, () => throw new InvalidOperationException("no path"),
            () => new MemoryStream(IconBytes));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync());

        Assert.Empty(Directory.GetFileSystemEntries(temp.Path));
    }

    [Fact]
    public async Task CreateAsync_Cancelled_Throws()
    {
        using var temp = new TempDirectory();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(temp.Path).CreateAsync(cancellation.Token));
    }

    [Fact]
    public async Task NullService_IsNotSupported()
    {
        var service = new NullDesktopEntryService();

        Assert.False(service.IsSupported);
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => service.CreateAsync());
    }
}
