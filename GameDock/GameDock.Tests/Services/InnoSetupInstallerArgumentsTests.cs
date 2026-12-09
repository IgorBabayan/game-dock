using GameDock.Services.Installation;

namespace GameDock.Tests.Services;

public class InnoSetupInstallerArgumentsTests
{
    private const string LogPath = @"C:\My Temp\install.log";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuildInstallArguments_NeverLetsTheInstallerStartTheApp(bool allUsers)
    {
        var arguments = InnoSetupInstaller.BuildInstallArguments(allUsers, LogPath);

        // Starting the app after an update is decided by App Launcher ("Start app after update").
        Assert.Contains("/RELAUNCH=0", arguments);
        Assert.Contains("/NORESTARTAPPLICATIONS", arguments);
        Assert.DoesNotContain("/RELAUNCH=1", arguments);
    }

    [Fact]
    public void BuildInstallArguments_IsSilent()
    {
        var arguments = InnoSetupInstaller.BuildInstallArguments(allUsers: false, LogPath);

        Assert.Contains("/VERYSILENT", arguments);
        Assert.Contains("/SUPPRESSMSGBOXES", arguments);
        Assert.Contains("/CLOSEAPPLICATIONS", arguments);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void BuildInstallArguments_KeepsAllUsersInstallsInPlace(bool allUsers, bool expected)
    {
        var arguments = InnoSetupInstaller.BuildInstallArguments(allUsers, LogPath);

        Assert.Equal(expected, arguments.Contains("/ALLUSERS", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildInstallArguments_LogsToQuotedPath()
    {
        Assert.EndsWith("/LOG=\"C:\\My Temp\\install.log\"", InnoSetupInstaller.BuildInstallArguments(false, LogPath));
    }
}
