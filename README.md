# HOI4ModLoader

A C# plugin loader for Hearts of Iron IV, in the spirit of BepInEx. It changes no game files: everything happens in memory while the game runs.

The bundled plugins add quality-of-life features: national focus and research queues, auto construction, air wings for field marshals and more.

The full documentation is on the [wiki](https://github.com/green1052/HOI4ModLoader/wiki).

## Requirements
- Hearts of Iron IV **1.20.2.1** (Steam, Windows 64-bit)
- [.NET 10 Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)

## Installation
1. Install the [.NET 10 Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Download the latest zip from [Releases](../../releases) and extract it.
3. Put `version.dll` and the `HOI4ModLoader` folder in the game folder (where `hoi4.exe` is).
   - Steam library → right-click Hearts of Iron IV → Manage → Browse local files
4. Start the game: the main menu's version label shows `HOI4ModLoader <version>` under the game version.

There is no mod to enable in the launcher. The few interface files the plugins change are rebuilt from your installed game at each start, so they keep up with game updates.

### Update
- **Automatic:** at startup and every 6 hours the loader installs a newer GitHub release in the background. It takes effect at the next start; the main menu version tooltip says when one is waiting.
  - `[Update] CheckHours` in `HOI4ModLoader\config\HOI4ModLoader.cfg` sets the interval (0: only at startup, -1: off).
- **By hand:** delete the old `HOI4ModLoader\plugins` folder first (plugins get merged or renamed between versions), then install as above. Your settings in `HOI4ModLoader\config` stay.

### Uninstall
Delete `version.dll` and the `HOI4ModLoader` folder from the game folder.

## Quick start
- **Settings → Mods tab:** turn plugins on or off and change their settings. Hover a plugin for its description. In a game, a change loads once the game is left.
- **Main menu version label:** hover it for the list of loaded plugins.
- Each plugin's settings file is created in `HOI4ModLoader\config\` on first start.
- To try it: **Shift+click** a national focus or a technology to reserve it, and in the construction tab **Shift+click** a building to raise its auto construction target. What every plugin does is on the wiki: [Plugins](https://github.com/green1052/HOI4ModLoader/wiki/Plugins).

## Performance engine
Speed-ups for the game itself, ported from [HOI4-MT](https://github.com/YuKiHipper/HOI4-MT) and built into the loader, so the game folder gets no extra files. On by default, except the wake-count change (`WakeAllFix`) and thread pinning (`ThreadAffinity`), which are opt-in (an existing config file keeps the values it stores); the parts that change the order things run in are single player only. The memory allocator (`Mimalloc`) is on by default, with a caveat: mimalloc once turned a use-after-free in the game into a crash in the graphics driver (October 2026), so freed pages are now never purged and nothing is collected at exit, and the crash dump of 2026-12-27 did not blame it; it was measured 2.5 % slower than the Windows heap at speed 5. Set `Mimalloc = False` if the game crashes inside the graphics driver; an existing config file that stores `Mimalloc = false` keeps it off until that line is set to `True`. Its settings are the `[Perf]` section of `HOI4ModLoader\config\HOI4ModLoader.cfg`, by hand and at the next start. If the game crashes or misbehaves with it on, `Enabled = False` there turns the whole engine off, to see whether it is the cause. Details: [Performance engine](https://github.com/green1052/HOI4ModLoader/wiki/Performance-engine).

## Documentation
- [Home](https://github.com/green1052/HOI4ModLoader/wiki/Home)
- [Installation](https://github.com/green1052/HOI4ModLoader/wiki/Installation): requirements, update, uninstall, usage
- [Plugins](https://github.com/green1052/HOI4ModLoader/wiki/Plugins): what each bundled plugin does
  - [Front Line](https://github.com/green1052/HOI4ModLoader/wiki/FrontLine)
  - [Army Support](https://github.com/green1052/HOI4ModLoader/wiki/ArmySupport)
  - [AI Assist](https://github.com/green1052/HOI4ModLoader/wiki/AiAssist)
- [Multiplayer](https://github.com/green1052/HOI4ModLoader/wiki/Multiplayer)
- [Performance engine](https://github.com/green1052/HOI4ModLoader/wiki/Performance-engine)
- [Start-up speed](https://github.com/green1052/HOI4ModLoader/wiki/Start-up-speed)
- [Game fixes](https://github.com/green1052/HOI4ModLoader/wiki/Game-fixes)
- [Troubleshooting](https://github.com/green1052/HOI4ModLoader/wiki/Troubleshooting)
- [Development](docs/development.md): building and writing plugins
- [License and disclaimer](https://github.com/green1052/HOI4ModLoader/wiki/License-and-disclaimer)

## License
HOI4ModLoader is free software under the [GNU Lesser General Public License v3.0](LICENSE). The components it ships with keep their own licenses: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
