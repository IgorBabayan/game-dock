<div align="center">

# Game Dock — Open-Source Gaming Companion App Launcher

**A free, cross-platform application manager for gaming companion apps, save editors, addon managers, and utilities.**

![Windows](https://img.shields.io/badge/Windows-x64-0078D4?logo=windows&logoColor=white)
![Linux](https://img.shields.io/badge/Linux-x64%20%7C%20ARM64-FCC624?logo=linux&logoColor=black)
![macOS](https://img.shields.io/badge/macOS-Intel%20%7C%20Apple%20Silicon-000000?logo=apple&logoColor=white)
[![Latest release](https://img.shields.io/github/v/release/IgorBabayan/game-dock)](https://github.com/IgorBabayan/game-dock/releases/latest)
[![MIT License](https://img.shields.io/badge/License-MIT-green)](LICENSE)
![Updates](https://img.shields.io/badge/Updates-GitHub%20Releases-181717?logo=github)
![UI](https://img.shields.io/badge/UI-Dark%20Mode-222222)

Install, launch, update, and manage your gaming tools on Windows, Linux, and macOS from one place.

[**Download Game Dock**](https://github.com/IgorBabayan/game-dock/releases/latest) · [Supported applications](#supported-applications) · [Report an issue](https://github.com/IgorBabayan/game-dock/issues)

</div>

## Overview

Game Dock is an open-source gaming companion app launcher and updater for Windows, Linux, and macOS. It brings standalone gaming utilities, game save editors, and addon managers together in a single desktop application.

Instead of manually visiting multiple GitHub repositories to download and update your tools, use Game Dock to manage installations, track versions, browse release notes, and launch supported applications through one unified interface powered by GitHub Releases.

Game Dock focuses on gaming companion software rather than launching games themselves.

## Screenshots

### Application dashboard

Browse installed applications, view their versions and descriptions, search and sort your collection, and switch between grid and list layouts.

![Game Dock gaming companion application launcher dashboard](docs/screenshots/dashboard.png)

### Application management

| Application actions | Update settings |
| :---: | :---: |
| ![Game Dock application context menu](docs/screenshots/app-menu.png) | ![Game Dock automatic update settings](docs/screenshots/settings.png) |

## Features

- **Cross-platform desktop application** — packages for Windows, Linux, and macOS.
- **Unified application launcher** — open your gaming utilities directly from Game Dock.
- **Application installation and management** — install, update, reinstall, and remove supported applications.
- **GitHub Releases integration** — check for available releases and access their release notes.
- **Automatic self-updates** — optionally update Game Dock automatically on startup.
- **Signed launcher updates** — the updater verifies detached release signatures before installing launcher updates.
- **Configurable restart countdown** — choose a delay between 0 and 300 seconds before restarting after a Game Dock update.
- **Grid and list views** — switch between visual application cards and a compact list.
- **Search and sorting** — quickly find applications and organize your collection.
- **Version tracking** — view application versions and last updated dates.
- **Quick access** — open installation folders and visit application repositories.
- **Dark interface** — a consistent, minimal desktop design.

## Supported applications

| Application | Game | Description |
| --- | --- | --- |
| [ED Assistant](https://github.com/IgorBabayan/ed-assistant) | Elite Dangerous | Live journal dashboard for exploration, exobiology, materials, and ship locker, with plugin support. |
| [GD Save Editor](https://github.com/IgorBabayan/gd-save-editor) | Grim Dawn | Edit offline character attributes, equipment, inventory, stashes, materials, waypoints, and factions. |
| [LE Save Editor](https://github.com/IgorBabayan/le-save-editor) | Last Epoch | Edit offline characters, equipment, affixes, idols, stash materials, factions, blessings, and waypoints. |
| [ScrollKeeper](https://github.com/IgorBabayan/scroll-keepers) | The Elder Scrolls Online | Browse the ESOUI catalog, install addons and required libraries, and safely remove addons. |

Each application is maintained independently. Visit its repository for documentation, compatibility information, and issue reporting. Individual applications may support different operating systems.

## Download and installation

Download the latest version from [GitHub Releases](https://github.com/IgorBabayan/game-dock/releases/latest).

| Operating system | Architecture | Release asset |
| --- | --- | --- |
| Windows | x64 | `GameDock-Setup-<version>.exe` |
| Linux | x64 | `GameDock-<version>-linux-x64.tar.gz` |
| Linux | ARM64 | `GameDock-<version>-linux-arm64.tar.gz` |
| macOS | Apple Silicon (ARM64) | `GameDock-<version>-osx-arm64.zip` |
| macOS | Intel (x64) | `GameDock-<version>-osx-x64.zip` |

### Windows

1. Download the Windows installer from the latest release.
2. Run the installer and follow the installation wizard.
3. Launch Game Dock.

### Linux

1. Download the `.tar.gz` archive matching your CPU architecture.
2. Extract it to a directory you own.
3. Launch the included application executable. If necessary, grant it executable permissions using `chmod +x`.

### macOS

1. Download the `.zip` archive matching your Mac's processor.
2. Extract the archive.
3. Move the included application bundle to your Applications folder and launch it from Finder.

### System requirements

- A compatible 64-bit Windows, Linux, or macOS environment matching one of the available release packages.
- An internet connection for downloading applications, retrieving release information, and checking for updates.
- Sufficient disk space and permission to install the selected applications.

Game Dock is distributed as a self-contained application, so a separate .NET SDK installation is not required. Minimum operating system versions and hardware requirements are not specified here. Managed applications may have additional requirements.

## Getting started

### Managing applications

Use the application dashboard to browse and launch your tools. Open the three-dot menu on an application card to access additional actions:

| Action | Description |
| --- | --- |
| Open | Launch the installed application. |
| Update | Install a newer version when one is available. |
| Reinstall latest version | Reinstall the latest available release. |
| Open install folder | Access the application's installation directory. |
| Release notes | View information about the release. |
| View on GitHub | Open the application's GitHub repository. |
| Remove | Remove the installed application. |

## Automatic updates

Game Dock uses GitHub Releases to check for updates to the launcher itself.

To configure automatic updates:

1. Open **Settings** using the gear icon in the title bar.
2. Enable **Update Game Dock automatically on start**.
3. Set **Seconds before restart** to your preferred value (0–300 seconds).
4. Click **Save**.

When automatic updates are enabled, Game Dock checks for a newer release on startup, downloads it when available, verifies its signature, and restarts into the new version after the configured countdown.

You can also use **Check for updates** in Settings to initiate a manual check. Updates for managed applications can be accessed through their individual application menus.

## Frequently asked questions

### Is Game Dock free and open source?

Yes. Game Dock is distributed under the [MIT License](LICENSE).

### Is Game Dock a replacement for Steam or other game launchers?

No. Game Dock focuses on managing gaming companion applications, save editors, addon managers, and utilities rather than managing or launching games themselves.

### Does Game Dock support Linux and macOS?

Yes. Release packages are available for Linux and macOS as well as Windows. Availability of individual managed applications depends on their own platform support.

### Does Game Dock automatically update applications?

Game Dock supports automatic updates of the launcher itself on startup. Updates for managed applications can be accessed through their individual application menus.

### Where can I download Game Dock?

Download the appropriate package for your operating system from the [latest GitHub release](https://github.com/IgorBabayan/game-dock/releases/latest).

### Where can I report bugs or request new features?

Use [GitHub Issues](https://github.com/IgorBabayan/game-dock/issues). For problems specific to a managed application, use that application's repository.

## Feedback and contributions

Bug reports, feature requests, and suggestions are welcome. Please use the [Issues](https://github.com/IgorBabayan/game-dock/issues) section of this repository and include your Game Dock version, operating system, steps to reproduce the problem, and relevant screenshots or error messages when applicable.

If an issue is specific to a managed application, please report it in that application's repository.

## License

Game Dock is licensed under the [MIT License](LICENSE).

## Disclaimer

Game Dock and its managed utilities are independent community projects and are not affiliated with or endorsed by the publishers or developers of the games they support. All game names and trademarks belong to their respective owners.

Save editors modify game data. Always back up your save files before making changes and follow the relevant game's rules and terms of service.

---

<div align="center">

Developed by [IgorBabayan](https://github.com/IgorBabayan).

If you find Game Dock useful, consider giving this repository a star!

</div>
