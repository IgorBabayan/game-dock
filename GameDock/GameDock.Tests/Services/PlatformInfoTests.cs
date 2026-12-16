using GameDock.Services.Platform;

namespace GameDock.Tests.Services;

public class PlatformInfoTests
{
    [Fact]
    public void RuntimeId_MatchesCurrentOperatingSystem()
    {
        var prefix = OperatingSystem.IsWindows() ? "win-" : "linux-";
        Assert.StartsWith(prefix, PlatformInfo.RuntimeId);
        Assert.Equal(PlatformInfo.RuntimeId.ToLowerInvariant(), PlatformInfo.RuntimeId);
    }

    [Fact]
    public void OsName_And_InstallerKind_AreConsistent()
    {
        Assert.Equal(OperatingSystem.IsWindows() ? "Windows" : "Linux", PlatformInfo.OsName);
        Assert.Equal(
            OperatingSystem.IsWindows() ? "Windows installer" : $"{PlatformInfo.OsName} build",
            PlatformInfo.InstallerKind);
        Assert.Equal($"No {PlatformInfo.InstallerKind}", PlatformInfo.MissingInstallerStatus);
    }

    [Fact]
    public void Folders_AreAbsoluteAndNamedAfterTheApp()
    {
        Assert.True(Path.IsPathRooted(PlatformInfo.SettingsFolder));
        Assert.Equal("GameDock", Path.GetFileName(PlatformInfo.SettingsFolder));
        Assert.Equal(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            Path.GetDirectoryName(PlatformInfo.SettingsFolder));

        Assert.True(Path.IsPathRooted(PlatformInfo.PortableAppsFolder));
        Assert.Equal("Apps", Path.GetFileName(PlatformInfo.PortableAppsFolder));
        Assert.Equal("GameDock", Path.GetFileName(Path.GetDirectoryName(PlatformInfo.PortableAppsFolder)));
    }

    [Theory]
    [InlineData("tar.gz")]
    [InlineData("tgz")]
    [InlineData("zip")]
    [InlineData("TAR.GZ")]
    public void PortableArchivePattern_MatchesArchivesForThisMachine(string extension)
    {
        var pattern = PlatformInfo.PortableArchivePattern("ED.Assistant-");

        Assert.Matches(pattern, $"ED.Assistant-1.0.42-{PlatformInfo.RuntimeId}.{extension}");
    }

    [Theory]
    [InlineData("ED.Assistant-1.0.42-{0}.exe")]          // wrong extension
    [InlineData("ED.Assistant-1.0.42-{0}.tar.gz.sha256")] // checksum sidecar
    [InlineData("EDxAssistant-1.0.42-{0}.tar.gz")]        // "." in the prefix is literal
    [InlineData("Other-1.0.42-{0}.tar.gz")]               // other app
    [InlineData("ED.Assistant-1.0.42-other-rid.tar.gz")]  // other machine
    public void PortableArchivePattern_RejectsOtherFiles(string format)
    {
        var pattern = PlatformInfo.PortableArchivePattern("ED.Assistant-");

        Assert.DoesNotMatch(pattern, string.Format(format, PlatformInfo.RuntimeId));
    }

    [Fact]
    public void AppImageArchitecture_UsesAppImageNames()
    {
        var expected = PlatformInfo.RuntimeId.Split('-')[1] switch
        {
            "x64" => "x86_64",
            "arm64" => "aarch64",
            var other => other
        };

        Assert.Equal(expected, PlatformInfo.AppImageArchitecture);
    }

    [Theory]
    [InlineData("keynova-0.1.0-{0}.AppImage")]
    [InlineData("keynova-0.1.0-{0}.appimage")]
    public void AppImagePattern_MatchesAppImagesForThisMachine(string format)
    {
        var pattern = PlatformInfo.AppImagePattern("keynova-");

        Assert.Matches(pattern, string.Format(format, PlatformInfo.AppImageArchitecture));
    }

    [Theory]
    [InlineData("keynova-0.1.0-{0}.AppImage.zsync")] // update sidecar
    [InlineData("keynova-0.1.0-{0}.tar.gz")]         // not an AppImage
    [InlineData("other-0.1.0-{0}.AppImage")]         // other app
    [InlineData("keynova-0.1.0-riscv64.AppImage")]   // other machine
    public void AppImagePattern_RejectsOtherFiles(string format)
    {
        var pattern = PlatformInfo.AppImagePattern("keynova-");

        Assert.DoesNotMatch(pattern, string.Format(format, PlatformInfo.AppImageArchitecture));
    }

    [Theory]
    [InlineData("ED.Assistant-1.0.86-{0}.tar.gz")]
    [InlineData("ED.Assistant-1.0.86-{0}.tgz")]
    [InlineData("ED.Assistant-1.0.86-{0}.zip")]
    [InlineData("ED.Assistant-1.0.86-{1}.AppImage")]
    [InlineData("ed.assistant-1.0.86-{1}.appimage")]
    public void LinuxBuildPattern_MatchesArchivesAndAppImagesForThisMachine(string format)
    {
        var pattern = PlatformInfo.LinuxBuildPattern("ED.Assistant-");

        Assert.Matches(pattern, string.Format(format, PlatformInfo.RuntimeId, PlatformInfo.AppImageArchitecture));
    }

    [Theory]
    [InlineData("ED.Assistant-1.0.86-{1}.AppImage.sig")]   // signature
    [InlineData("ED.Assistant-1.0.86-{1}.AppImage.zsync")] // update sidecar
    [InlineData("ED.Assistant-1.0.86-{0}.tar.gz.sha256")]
    [InlineData("ED.Assistant-1.0.86-win-x64-setup.exe")]
    [InlineData("ED.Assistant-1.0.86-riscv64.AppImage")]   // other machine
    [InlineData("ED.Assistant-1.0.86-linux-riscv64.tar.gz")]
    [InlineData("Navigator-1.0.3-{1}.AppImage")]           // other app
    [InlineData("Source code (tar.gz)")]
    public void LinuxBuildPattern_RejectsOtherFiles(string format)
    {
        var pattern = PlatformInfo.LinuxBuildPattern("ED.Assistant-");

        Assert.DoesNotMatch(pattern, string.Format(format, PlatformInfo.RuntimeId, PlatformInfo.AppImageArchitecture));
    }

    [Theory]
    [InlineData("/tmp/keynova-0.1.0-x86_64.AppImage", true)]
    [InlineData("keynova-0.1.0-aarch64.appimage", true)]
    [InlineData("keynova-0.1.0-linux-x64.tar.gz", false)]
    [InlineData("keynova-0.1.0-x86_64.AppImage.zsync", false)]
    public void IsAppImage_ChecksTheExtension(string fileName, bool expected)
    {
        Assert.Equal(expected, PlatformInfo.IsAppImage(fileName));
    }
}
