using System.Text.RegularExpressions;
using GameDock.Services.Platform;

namespace GameDock.Services.Catalog;

/// <summary>
/// Applications managed by App Launcher. AppIds and installer names must match the Inno Setup scripts
/// (<c>installer/*.iss</c>) and release workflows of each repository.
/// On Linux the apps are installed from portable archives named
/// <c>&lt;prefix&gt;&lt;version&gt;-&lt;rid&gt;.tar.gz</c> / <c>.zip</c> or from AppImages
/// (see <see cref="PlatformInfo.LinuxBuildPattern"/>).
/// </summary>
public static partial class AppCatalog
{
    private const string Owner = "IgorBabayan";

    // Source-generated: no Regex parsing or IL compilation at startup (RegexOptions.Compiled cost several ms per pattern).
    private const RegexOptions PatternOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static IReadOnlyList<ManagedApp> All { get; } =
    [
        new ManagedApp
        {
            Id = "ed-assistant",
            Name = "ED Assistant",
            NameAccent = "ED",
            NameRest = " Assistant",
            Tagline = "Elite Dangerous companion",
            Description = "Live journal dashboard for exploration, exobiology, materials and ship locker, with plugins.",
            AccentColor = "#FF8A3D",
            IconUri = "avares://GameDock/Assets/Apps/ed-assistant.png",
            Owner = Owner,
            Repository = "ed-assistant",
            InnoAppId = "{7C3E5A1B-9F24-4D8E-B6A2-3F1D0C8E5B47}",
            ExeName = "ED.Assistant.exe",
            // ED.Assistant-1.0.42-win-x64-setup.exe; Linux: ED.Assistant-1.0.86-x86_64.AppImage
            InstallerAssetPattern = Installer(EdAssistantInstaller, "ED.Assistant-")
        },
        new ManagedApp
        {
            Id = "gd-save-editor",
            Name = "GD Save Editor",
            NameAccent = "GD",
            NameRest = " Save Editor",
            Tagline = "Grim Dawn save editor",
            Description = "Edit attributes, equipment, inventory, stashes, materials, waypoints and factions of offline characters.",
            AccentColor = "#E0B252",
            IconUri = "avares://GameDock/Assets/Apps/gd-save-editor.png",
            Owner = Owner,
            Repository = "gd-save-editor",
            InnoAppId = "{42275AB9-AC65-4528-A7CB-25AEA463B054}",
            ExeName = "GD.SaveEditor.exe",
            // GD.SaveEditor-Setup-0.1.12.exe
            InstallerAssetPattern = Installer(GdSaveEditorInstaller, "GD.SaveEditor-")
        },
        new ManagedApp
        {
            Id = "le-save-editor",
            Name = "LE Save Editor",
            NameAccent = "LE",
            NameRest = " Save Editor",
            Tagline = "Last Epoch save editor",
            Description = "Edit offline characters: equipment, affixes, idols, stash materials, factions, blessings and waypoints.",
            AccentColor = "#A98BFF",
            IconUri = "avares://GameDock/Assets/Apps/le-save-editor.png",
            Owner = Owner,
            Repository = "le-save-editor",
            InnoAppId = "{28148D28-7179-40E4-9552-3F6457201A53}",
            ExeName = "LE.SaveEditor.exe",
            // LE.SaveEditor-Setup-0.1.7.exe
            InstallerAssetPattern = Installer(LeSaveEditorInstaller, "LE.SaveEditor-")
        },
        new ManagedApp
        {
            Id = "scroll-keepers",
            Name = "Scroll Keeper",
            NameAccent = "Scroll",
            NameRest = " Keeper",
            Tagline = "Elder Scrolls Online addon manager",
            Description = "Browse the ESOUI catalog, install addons with their required libraries, and remove them safely.",
            AccentColor = "#4FC9BE",
            IconUri = "avares://GameDock/Assets/Apps/scroll-keepers.png",
            Owner = Owner,
            Repository = "scroll-keepers",
            InnoAppId = "{D7CE39B7-4E58-4D9F-9A5B-C46B7B22708B}",
            ExeName = "ScrollKeeper.exe",
            // ScrollKeeper-Setup-0.1.12.exe
            InstallerAssetPattern = Installer(ScrollKeeperInstaller, "ScrollKeeper-")
        },
        new ManagedApp
        {
            Id = "navigator",
            Name = "Navigator",
            NameAccent = "Nav",
            NameRest = "igator",
            Tagline = "File and folder navigator",
            Description = "Navigate the files and folders of your OS quickly from a single, keyboard-friendly window.",
            AccentColor = "#5AA9FF",
            IconUri = "avares://GameDock/Assets/Apps/navigator.png",
            Owner = Owner,
            Repository = "navigator",
            InnoAppId = "{5B0E3C59-7E3A-4A92-9D7C-2F6A1C4B8E11}",
            ExeName = "Navigator.exe",
            // Navigator-1.0.3-win-x64-setup.exe
            InstallerAssetPattern = Installer(NavigatorInstaller, "Navigator-")
        },
        new ManagedApp
        {
            Id = "exile-lens",
            Name = "Exile Lens",
            NameAccent = "Exile",
            NameRest = " Lens",
            Tagline = "Path of Exile item inspector",
            Description = "Inspect items, check prices and analyse map modifiers for Path of Exile 1 and 2 via an in-game overlay.",
            AccentColor = "#C96442",
            IconUri = "avares://GameDock/Assets/Apps/exile-lens.png",
            Owner = Owner,
            Repository = "exile-lens",
            InnoAppId = "{6E1F2B7C-3A4D-4E8B-9C21-5D7A0E9F4B13}",
            ExeName = "ExileLens.exe",
            // ExileLens-1.2.3-win-x64-setup.exe
            InstallerAssetPattern = Installer(ExileLensInstaller, "ExileLens-")
        },
        new ManagedApp
        {
            Id = "keynova",
            Name = "Keynova",
            NameAccent = "Key",
            NameRest = "nova",
            Tagline = "Keyboard-first app launcher",
            Description = "Fuzzy-search applications, commands and files from a global shortcut, with themes and extensions.",
            AccentColor = "#7C8CF8",
            IconUri = "avares://GameDock/Assets/Apps/keynova.png",
            Owner = Owner,
            Repository = "keynova",
            InnoAppId = "{E20243ED-DBD1-4F67-AE5B-AF2B2456D67A}",
            ExeName = "keynova.exe",
            // keynova-0.1.0-win-x64-setup.exe; Linux: keynova-0.1.0-x86_64.AppImage (no portable archive is published)
            InstallerAssetPattern = Installer(KeynovaInstaller, "keynova-")
        },
        new ManagedApp
        {
            Id = "snipnova",
            Name = "Snipnova",
            NameAccent = "Snip",
            NameRest = "nova",
            Tagline = "Screen capture and annotation",
            Description = "Capture a region, window or the whole screen, then annotate, copy or save it in a few keystrokes.",
            AccentColor = "#7C5CFF",
            IconUri = "avares://GameDock/Assets/Apps/snipnova.png",
            Owner = Owner,
            Repository = "snipnova",
            InnoAppId = "{322D06F2-4DE3-4201-8E92-7F2753A24A71}",
            ExeName = "Snipnova.exe",
            // Snipnova-0.1.0-win-x64-setup.exe; Linux: Snipnova-0.1.0-linux-x64.tar.gz or Snipnova-0.1.0-x86_64.AppImage
            InstallerAssetPattern = Installer(SnipnovaInstaller, "Snipnova-")
        }
    ];

    /// <summary>Windows: the Inno Setup installer; Linux: the portable archive or the AppImage for this machine.</summary>
    private static Regex Installer(Func<Regex> windowsInstaller, string fileNamePrefix) =>
        OperatingSystem.IsWindows() ? windowsInstaller() : PlatformInfo.LinuxBuildPattern(fileNamePrefix);

    [GeneratedRegex(@"^ED\.Assistant-.*win-x64-setup\.exe$", PatternOptions)]
    private static partial Regex EdAssistantInstaller();

    [GeneratedRegex(@"^GD\.SaveEditor-Setup.*\.exe$", PatternOptions)]
    private static partial Regex GdSaveEditorInstaller();

    [GeneratedRegex(@"^LE\.SaveEditor-Setup.*\.exe$", PatternOptions)]
    private static partial Regex LeSaveEditorInstaller();

    [GeneratedRegex(@"^ScrollKeeper-Setup.*\.exe$", PatternOptions)]
    private static partial Regex ScrollKeeperInstaller();

    [GeneratedRegex(@"^Navigator-.*win-x64-setup\.exe$", PatternOptions)]
    private static partial Regex NavigatorInstaller();

    [GeneratedRegex(@"^ExileLens-.*win-x64-setup\.exe$", PatternOptions)]
    private static partial Regex ExileLensInstaller();

    [GeneratedRegex(@"^keynova-.*-win-x64-setup\.exe$", PatternOptions)]
    private static partial Regex KeynovaInstaller();

    [GeneratedRegex(@"^Snipnova-.*-win-x64-setup\.exe$", PatternOptions)]
    private static partial Regex SnipnovaInstaller();
}
