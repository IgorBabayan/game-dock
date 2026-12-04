using GameDock.Presentation.ViewModels;

namespace GameDock.Tests.Presentation;

public class LibraryViewTests
{
    private sealed record Item(bool Installed, bool Update);

    // ===== Includes =====

    [Theory]
    [InlineData(LibrarySection.All, false, false, true)]
    [InlineData(LibrarySection.All, true, false, true)]
    [InlineData(LibrarySection.All, true, true, true)]
    [InlineData(LibrarySection.Installed, false, false, false)]
    [InlineData(LibrarySection.Installed, true, false, true)]
    [InlineData(LibrarySection.Installed, true, true, true)]
    [InlineData(LibrarySection.Updates, false, false, false)]
    [InlineData(LibrarySection.Updates, true, false, false)]
    [InlineData(LibrarySection.Updates, true, true, true)]
    public void Includes_FiltersBySection(LibrarySection section, bool installed, bool update, bool expected)
    {
        Assert.Equal(expected, LibraryView.Includes(section, installed, update));
    }

    // ===== Count =====

    [Fact]
    public void Count_Empty_IsAllZeros()
    {
        Assert.Equal(default(LibraryCounts),
            LibraryView.Count(Array.Empty<Item>(), static i => i.Installed, static i => i.Update));
    }

    [Fact]
    public void Count_TalliesSidebarCounters()
    {
        var items = new[]
        {
            new Item(Installed: true, Update: true),
            new Item(Installed: true, Update: false),
            new Item(Installed: false, Update: false),
            new Item(Installed: true, Update: true)
        };

        Assert.Equal(new LibraryCounts(All: 4, Installed: 3, Updates: 2),
            LibraryView.Count(items, static i => i.Installed, static i => i.Update));
    }

    [Fact]
    public void Counts_AreEqual_WhenNothingChanged()
    {
        // The window relies on value equality to skip redundant notifications.
        Assert.Equal(new LibraryCounts(7, 7, 1), new LibraryCounts(7, 7, 1));
        Assert.NotEqual(new LibraryCounts(7, 7, 1), new LibraryCounts(7, 7, 0));
    }

    // ===== Headers and counters =====

    [Theory]
    [InlineData(LibrarySection.All, "Installed applications")]
    [InlineData(LibrarySection.Installed, "Installed applications")]
    [InlineData(LibrarySection.Updates, "Updates available")]
    public void InstalledHeader_FollowsTheSection(LibrarySection section, string expected)
    {
        Assert.Equal(expected, LibraryView.InstalledHeader(section));
    }

    [Theory]
    [InlineData(LibrarySection.Installed, 6, 7, "Showing 6 of 7 installed applications")]
    [InlineData(LibrarySection.All, 7, 7, "Showing 7 of 7 applications")]
    [InlineData(LibrarySection.Updates, 1, 1, "Showing 1 of 1 update")]
    [InlineData(LibrarySection.Updates, 0, 3, "Showing 0 of 3 updates")]
    [InlineData(LibrarySection.All, 0, 0, "")]
    public void ShowingText_DescribesTheVisibleApps(LibrarySection section, int shown, int total, string expected)
    {
        Assert.Equal(expected, LibraryView.ShowingText(section, shown, total));
    }

    // ===== Update banner =====

    [Theory]
    [InlineData(1, "1 update available")]
    [InlineData(2, "2 updates available")]
    [InlineData(10, "10 updates available")]
    public void UpdatesTitle_UsesSingularAndPlural(int count, string expected)
    {
        Assert.Equal(expected, LibraryView.UpdatesTitle(count));
    }

    [Fact]
    public void UpdatesDetail_NoUpdates_IsEmpty()
    {
        Assert.Equal(string.Empty, LibraryView.UpdatesDetail(Array.Empty<(string, string)>()));
    }

    [Fact]
    public void UpdatesDetail_OneUpdate_NamesAppAndVersion()
    {
        Assert.Equal("ED Assistant  •  v1.0.48 is ready to install",
            LibraryView.UpdatesDetail(new[] { ("ED Assistant", "1.0.48") }));
    }

    [Fact]
    public void UpdatesDetail_TwoUpdates_NamesBoth()
    {
        Assert.Equal("ED Assistant and Exile Lens are ready to update",
            LibraryView.UpdatesDetail(new[] { ("ED Assistant", "1.0.48"), ("Exile Lens", "0.1.19") }));
    }

    [Fact]
    public void UpdatesDetail_ManyUpdates_NamesTwoAndCountsTheRest()
    {
        Assert.Equal("ED Assistant, Exile Lens and 2 more are ready to update",
            LibraryView.UpdatesDetail(new[]
            {
                ("ED Assistant", "1.0.48"), ("Exile Lens", "0.1.19"), ("Navigator", "1.0.27"), ("GD Save Editor", "0.1.12")
            }));
    }

    // ===== Status bar =====

    [Theory]
    [InlineData(7, 1, "7 installed  ·  1 update available")]
    [InlineData(7, 3, "7 installed  ·  3 updates available")]
    [InlineData(4, 0, "4 installed  ·  everything up to date")]
    [InlineData(0, 0, "0 installed  ·  everything up to date")]
    public void Summary_CountsInstalledAppsAndUpdates(int installed, int updates, string expected)
    {
        Assert.Equal(expected, LibraryView.Summary(installed, updates));
    }

    [Fact]
    public void CheckedText_WhileChecking_SaysSo()
    {
        var now = DateTimeOffset.Now;
        Assert.Equal("Checking for updates…", LibraryView.CheckedText(isChecking: true, now, now));
        Assert.Equal("Checking for updates…", LibraryView.CheckedText(isChecking: true, null, now));
    }

    [Fact]
    public void CheckedText_NeverChecked()
    {
        Assert.Equal("Not checked yet", LibraryView.CheckedText(isChecking: false, null, DateTimeOffset.Now));
    }

    [Theory]
    [InlineData(0, "Checked just now")]
    [InlineData(59, "Checked just now")]
    [InlineData(60, "Checked 1 min ago")]
    [InlineData(59 * 60, "Checked 59 min ago")]
    [InlineData(2 * 3600 + 5, "Checked 2 h ago")]
    [InlineData(3 * 86400, "Checked 3 d ago")]
    [InlineData(-30, "Checked just now")] // clock moved backwards
    public void CheckedText_ShowsElapsedTime(int secondsAgo, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, LibraryView.CheckedText(isChecking: false, now.AddSeconds(-secondsAgo), now));
    }

    // ===== Card =====

    [Theory]
    [InlineData(true, true, true, true, AppStatus.UpdateAvailable)]
    [InlineData(true, false, true, true, AppStatus.UpToDate)]
    [InlineData(true, false, false, true, AppStatus.UpToDate)]
    [InlineData(true, false, false, false, AppStatus.Installed)]
    [InlineData(false, false, true, true, AppStatus.AvailableToInstall)]
    [InlineData(false, false, false, true, AppStatus.Unavailable)]
    [InlineData(false, false, false, false, AppStatus.Unavailable)]
    public void ResolveStatus_PicksTheMostImportantState(
        bool installed, bool update, bool canInstall, bool hasRelease, AppStatus expected)
    {
        Assert.Equal(expected, LibraryView.ResolveStatus(installed, update, canInstall, hasRelease));
    }

    [Theory]
    [InlineData(AppStatus.UpToDate, false, true, "Up to date")]
    [InlineData(AppStatus.UpdateAvailable, false, true, "Update available")]
    [InlineData(AppStatus.AvailableToInstall, false, true, "Available to install")]
    [InlineData(AppStatus.Unavailable, true, false, "Release info unavailable")]
    [InlineData(AppStatus.Unavailable, true, true, "Release info unavailable")]
    [InlineData(AppStatus.Unavailable, false, false, "No release yet")]
    [InlineData(AppStatus.Unavailable, false, true, "No Linux build")]
    [InlineData(AppStatus.Installed, false, false, "Installed")]
    [InlineData(AppStatus.Installed, true, false, "Release info unavailable")]
    public void StatusText_DescribesTheState(AppStatus status, bool hasError, bool hasRelease, string expected)
    {
        Assert.Equal(expected, LibraryView.StatusText(status, hasError, hasRelease, "No Linux build"));
    }

    [Fact]
    public void MetaText_VersionAndDate()
    {
        var released = new DateTimeOffset(2026, 12, 4, 10, 30, 0, TimeSpan.Zero);

        Assert.Equal("v1.0.47  ·  Dec 4, 2026", LibraryView.MetaText("1.0.47", released));
        Assert.Equal("v1.0.47", LibraryView.MetaText("1.0.47", null));
        Assert.Equal("Released Dec 4, 2026", LibraryView.MetaText(null, released));
        Assert.Equal("Version unknown", LibraryView.MetaText(null, null));
    }

    [Theory]
    [InlineData(true, true, "1.0.48", "Update to v1.0.48")]
    [InlineData(false, true, "1.0.47", "Open application")]
    [InlineData(false, false, "0.1.12", "Install")]
    [InlineData(false, false, null, "Install")]
    [InlineData(true, true, null, "Open application")]
    public void PrimaryText_FollowsTheMainAction(bool update, bool installed, string? latest, string expected)
    {
        Assert.Equal(expected, LibraryView.PrimaryText(update, installed, latest));
    }
}
