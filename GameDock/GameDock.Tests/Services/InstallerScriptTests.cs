namespace GameDock.Tests.Services;

/// <summary>
/// App Launcher always restarts after its own update, whichever version started the installer: older builds passed
/// /RELAUNCH=0 when "Start app after update" was off.
/// </summary>
public class InstallerScriptTests
{
    private static readonly Lazy<string> Script = new(() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Packaging", "GameDock.iss")).ReplaceLineEndings("\n"));

    private static string RelaunchEntry =>
        Script.Value.Split('\n').Single(line => line.Contains("Check: ShouldRelaunch", StringComparison.Ordinal));

    [Fact]
    public void Relaunch_HappensAfterAnySilentInstall()
    {
        var function = Script.Value[Script.Value.IndexOf("function ShouldRelaunch", StringComparison.Ordinal)..];
        function = function[..(function.IndexOf("end;", StringComparison.Ordinal) + 4)];

        Assert.Contains("Result := WizardSilent;", function);
        // The caller's /RELAUNCH switch must not be able to turn the restart off.
        Assert.DoesNotContain("RELAUNCH", function);
    }

    [Fact]
    public void Relaunch_WaitsForTheOldVersionToExit()
    {
        Assert.Contains($"Parameters: \"{Program.AfterUpdateArgument}\"", RelaunchEntry);
        Assert.Contains("runasoriginaluser", RelaunchEntry);
        Assert.DoesNotContain("postinstall", RelaunchEntry);
    }

    [Fact]
    public void InteractiveLaunchOption_IsSkippedWhenSilent()
    {
        var interactive = Script.Value.Split('\n')
            .Single(line => line.Contains("postinstall", StringComparison.Ordinal));

        // Otherwise a silent update would start a second copy next to the relaunch entry.
        Assert.Contains("skipifsilent", interactive);
    }
}
