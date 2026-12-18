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

    // Versions before Native AOT shipped the .NET runtime next to the exe; an upgrade must not leave it behind.
    private static string[] RuntimeCleanupEntries =>
        Script.Value.Split('\n')
            .Where(line => line.StartsWith("Type: files;", StringComparison.Ordinal) &&
                           line.Contains("{app}\\", StringComparison.Ordinal))
            .ToArray();

    [Fact]
    public void Upgrade_RemovesTheDotNetRuntimeOfOlderVersions()
    {
        var names = RuntimeCleanupEntries
            .Select(line => line.Split('"')[1])
            .ToArray();

        Assert.Equal(
            [@"{app}\GameDock.deps.json", @"{app}\GameDock.runtimeconfig.json", @"{app}\createdump.exe", @"{app}\*.dll"],
            names);

        var section = Script.Value[Script.Value.IndexOf("\n[InstallDelete]\n", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("\n[Icons]\n", StringComparison.Ordinal)];
        Assert.All(RuntimeCleanupEntries, entry => Assert.Contains(entry, section));
    }

    [Fact]
    public void RuntimeCleanup_OnlyTouchesAFolderWithAManagedVersion()
    {
        // Never delete *.dll from a folder that doesn't hold an old App Launcher (a custom, shared install folder).
        Assert.All(RuntimeCleanupEntries, entry => Assert.EndsWith("; Check: HasManagedRuntime", entry));

        var function = Script.Value[Script.Value.IndexOf("function HasManagedRuntime", StringComparison.Ordinal)..];
        function = function[..(function.IndexOf("end;", StringComparison.Ordinal) + 4)];
        Assert.Contains(@"Result := FileExists(ExpandConstant('{app}\GameDock.dll'));", function);
    }

    [Fact]
    public void RuntimeCleanup_DeletesTheCheckedFileLast()
    {
        // Every entry's check looks for GameDock.dll, which the *.dll entry deletes.
        Assert.Equal(@"{app}\*.dll", RuntimeCleanupEntries[^1].Split('"')[1]);
    }

    [Fact]
    public void RuntimeCleanup_StaysInsideTheInstallFolder()
    {
        Assert.All(RuntimeCleanupEntries, entry =>
        {
            var name = entry.Split('"')[1];
            Assert.StartsWith(@"{app}\", name);
            Assert.DoesNotContain('\\', name[@"{app}\".Length..]);
            Assert.DoesNotContain("filesandordirs", entry);
        });
    }
}
