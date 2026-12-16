using GameDock.Services.Catalog;
using GameDock.Services.Platform;

namespace GameDock.Tests.Services;

public class AppCatalogTests
{
    [Fact]
    public void All_IsNotEmpty()
    {
        Assert.NotEmpty(AppCatalog.All);
    }

    [Fact]
    public void All_HasUniqueIdsRepositoriesAndInnoAppIds()
    {
        Assert.Equal(AppCatalog.All.Count, AppCatalog.All.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(AppCatalog.All.Count, AppCatalog.All.Select(a => a.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(AppCatalog.All.Count, AppCatalog.All.Select(a => a.InnoAppId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void All_HasValidMetadata()
    {
        foreach (var app in AppCatalog.All)
        {
            Assert.Equal(app.Name, app.NameAccent + app.NameRest);
            Assert.Matches("^#[0-9A-Fa-f]{6}$", app.AccentColor);
            Assert.StartsWith("avares://GameDock/Assets/Apps/", app.IconUri);
            Assert.EndsWith(".exe", app.ExeName);
            Assert.False(string.IsNullOrWhiteSpace(app.Tagline));
            Assert.False(string.IsNullOrWhiteSpace(app.Description));

            // Inno Setup AppId: a braced GUID ({{...} in the .iss file).
            Assert.StartsWith("{", app.InnoAppId);
            Assert.EndsWith("}", app.InnoAppId);
            Assert.True(Guid.TryParse(app.InnoAppId, out _), $"{app.Id}: invalid InnoAppId {app.InnoAppId}");
        }
    }

    [Fact]
    public void Icons_AreEmbeddedInTheAppAssets()
    {
        // The test output does not contain the source tree; find the repository from the test assembly folder.
        var assets = FindAssetsFolder();
        if (assets is null)
            return;

        foreach (var app in AppCatalog.All)
        {
            var file = Path.Combine(assets, Path.GetFileName(app.IconUri));
            Assert.True(File.Exists(file), $"{app.Id}: missing icon {file}");
        }
    }

    [Fact]
    public void Urls_PointToTheGitHubRepository()
    {
        foreach (var app in AppCatalog.All)
        {
            Assert.Equal($"https://github.com/{app.Owner}/{app.Repository}", app.RepositoryUrl.AbsoluteUri);
            Assert.Equal($"https://github.com/{app.Owner}/{app.Repository}/releases", app.ReleasesUrl.AbsoluteUri);
        }
    }

    /// <summary>Real asset names published by each app's release workflow, for this platform.</summary>
    private static IEnumerable<(string Id, string Asset)> PublishedAssets()
    {
        var rid = PlatformInfo.RuntimeId;
        var windows = OperatingSystem.IsWindows();
        yield return ("ed-assistant", windows ? "ED.Assistant-1.0.42-win-x64-setup.exe" : $"ED.Assistant-1.0.42-{rid}.tar.gz");
        yield return ("gd-save-editor", windows ? "GD.SaveEditor-Setup-0.1.12.exe" : $"GD.SaveEditor-0.1.12-{rid}.tar.gz");
        yield return ("le-save-editor", windows ? "LE.SaveEditor-Setup-0.1.7.exe" : $"LE.SaveEditor-0.1.7-{rid}.zip");
        yield return ("scroll-keepers", windows ? "ScrollKeeper-Setup-0.1.12.exe" : $"ScrollKeeper-0.1.12-{rid}.tgz");
        yield return ("navigator", windows ? "Navigator-1.0.3-win-x64-setup.exe" : $"Navigator-1.0.3-{rid}.tar.gz");
        yield return ("exile-lens", windows ? "ExileLens-1.2.3-win-x64-setup.exe" : $"ExileLens-1.2.3-{rid}.zip");
        // Keynova publishes only AppImages for Linux.
        yield return ("keynova", windows ? "keynova-0.1.0-win-x64-setup.exe"
            : $"keynova-0.1.0-{PlatformInfo.AppImageArchitecture}.AppImage");
        yield return ("snipnova", windows ? "Snipnova-0.1.0-win-x64-setup.exe" : $"Snipnova-0.1.0-{rid}.tar.gz");
    }

    public static TheoryData<string, string> InstallerNames()
    {
        var data = new TheoryData<string, string>();
        foreach (var (id, asset) in PublishedAssets())
            data.Add(id, asset);
        return data;
    }

    [Fact]
    public void PublishedAssets_CoverTheWholeCatalog()
    {
        Assert.Equal(
            AppCatalog.All.Select(a => a.Id).Order(),
            PublishedAssets().Select(a => a.Id).Order());
    }

    [Theory]
    [MemberData(nameof(InstallerNames))]
    public void InstallerAssetPattern_MatchesThePublishedAssetForThisPlatform(string id, string assetName)
    {
        var app = Assert.Single(AppCatalog.All, a => a.Id == id);

        Assert.Matches(app.InstallerAssetPattern, assetName);
    }

    [Fact]
    public void InstallerAssetPattern_DoesNotMatchOtherAppsAssets()
    {
        foreach (var app in AppCatalog.All)
        foreach (var (id, asset) in PublishedAssets().Where(a => a.Id != app.Id))
            Assert.False(app.InstallerAssetPattern.IsMatch(asset), $"{app.Id} matches the asset of {id}: {asset}");
    }

    [Theory]
    [InlineData("osx-arm64")]
    [InlineData("osx-x64")]
    public void InstallerAssetPattern_IgnoresMacOsBuilds(string rid)
    {
        // The managed apps may still publish them: App Launcher itself supports Windows and Linux only.
        foreach (var app in AppCatalog.All)
        {
            var prefix = Path.GetFileNameWithoutExtension(app.ExeName);
            Assert.DoesNotMatch(app.InstallerAssetPattern, $"{prefix}-1.0.0-{rid}.zip");
            Assert.DoesNotMatch(app.InstallerAssetPattern, $"{prefix}-1.0.0-{rid}.tar.gz");
        }
    }

    [Fact]
    public void Keynova_IsInTheCatalog()
    {
        var app = Assert.Single(AppCatalog.All, a => a.Id == "keynova");

        Assert.Equal("Keynova", app.Name);
        Assert.Equal("https://github.com/IgorBabayan/keynova", app.RepositoryUrl.AbsoluteUri);
        // Must match the AppId of Keynova's Inno Setup script (tools/Keynova.Packaging/WindowsPackaging.cs).
        Assert.Equal("{E20243ED-DBD1-4F67-AE5B-AF2B2456D67A}", app.InnoAppId);
        Assert.Equal("keynova.exe", app.ExeName);
    }

    [Theory]
    [InlineData("keynova-0.1.0-win-x64.zip")]         // Windows portable zip: the installer is used instead
    [InlineData("keynova-0.1.0-win-arm64-setup.exe")] // other Windows architecture
    [InlineData("keynova_0.1.0_amd64.deb")]
    [InlineData("keynova-0.1.0-1.x86_64.rpm")]
    [InlineData("keynova-0.1.0-macos-arm64.dmg")]
    [InlineData("keynova-0.1.0-x86_64.AppImage.zsync")]
    [InlineData("SHA256SUMS.txt")]
    public void Keynova_IgnoresItsOtherReleaseFiles(string assetName)
    {
        var app = Assert.Single(AppCatalog.All, a => a.Id == "keynova");

        Assert.DoesNotMatch(app.InstallerAssetPattern, assetName);
    }

    [Fact]
    public void Snipnova_IsInTheCatalog()
    {
        var app = Assert.Single(AppCatalog.All, a => a.Id == "snipnova");

        Assert.Equal("Snipnova", app.Name);
        Assert.Equal("https://github.com/IgorBabayan/snipnova", app.RepositoryUrl.AbsoluteUri);
        // Must match the AppId of Snipnova's Inno Setup script.
        Assert.Equal("{322D06F2-4DE3-4201-8E92-7F2753A24A71}", app.InnoAppId);
        // AssemblyName of src/Snipnova.Desktop.
        Assert.Equal("Snipnova.exe", app.ExeName);
        Assert.Equal("avares://GameDock/Assets/Apps/snipnova.png", app.IconUri);
    }

    [Theory]
    [InlineData("Snipnova-0.1.0-win-x64.zip")]         // Windows portable zip: the installer is used instead
    [InlineData("Snipnova-0.1.0-win-arm64-setup.exe")] // other Windows architecture
    [InlineData("snipnova_0.1.0_amd64.deb")]
    [InlineData("Snipnova-0.1.0-x86_64.AppImage.zsync")]
    [InlineData("Snipnova-0.1.0-win-x64-setup.exe.sig")]
    [InlineData("SHA256SUMS.txt")]
    public void Snipnova_IgnoresItsOtherReleaseFiles(string assetName)
    {
        var app = Assert.Single(AppCatalog.All, a => a.Id == "snipnova");

        Assert.DoesNotMatch(app.InstallerAssetPattern, assetName);
    }

    /// <summary>Every app accepts an AppImage on Linux, not only apps that publish nothing else (e.g. ED Assistant 1.0.86).</summary>
    public static TheoryData<string, string> AppImageNames()
    {
        var arch = PlatformInfo.AppImageArchitecture;
        return new TheoryData<string, string>
        {
            { "ed-assistant", $"ED.Assistant-1.0.86-{arch}.AppImage" },
            { "gd-save-editor", $"GD.SaveEditor-0.1.12-{arch}.AppImage" },
            { "le-save-editor", $"LE.SaveEditor-0.1.7-{arch}.AppImage" },
            { "scroll-keepers", $"ScrollKeeper-0.1.12-{arch}.AppImage" },
            { "navigator", $"Navigator-1.0.3-{arch}.AppImage" },
            { "exile-lens", $"ExileLens-1.2.3-{arch}.AppImage" },
            { "keynova", $"keynova-0.1.0-{arch}.AppImage" },
            { "snipnova", $"Snipnova-0.1.0-{arch}.AppImage" }
        };
    }

    [Theory]
    [MemberData(nameof(AppImageNames))]
    public void InstallerAssetPattern_AcceptsAppImagesOnLinuxOnly(string id, string assetName)
    {
        var app = Assert.Single(AppCatalog.All, a => a.Id == id);

        Assert.Equal(OperatingSystem.IsLinux(), app.InstallerAssetPattern.IsMatch(assetName));
        Assert.DoesNotMatch(app.InstallerAssetPattern, assetName + ".sig");
    }

    [Fact]
    public void AppImageNames_CoverTheWholeCatalog()
    {
        Assert.Equal(
            AppCatalog.All.Select(a => a.Id).Order(),
            AppImageNames().Select(row => (string)row[0]).Order());
    }

    [Fact]
    public void SrSaveEditor_IsNoLongerInTheCatalog()
    {
        Assert.DoesNotContain(AppCatalog.All, a => a.Id == "sr-save-editor");
    }

    [Fact]
    public void InstallerAssetPattern_IgnoresSourceArchives()
    {
        foreach (var app in AppCatalog.All)
        {
            Assert.DoesNotMatch(app.InstallerAssetPattern, "Source code (zip)");
            Assert.DoesNotMatch(app.InstallerAssetPattern, "Source code (tar.gz)");
        }
    }

    private static string? FindAssetsFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "GameDock", "Assets", "Apps");
            if (Directory.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
