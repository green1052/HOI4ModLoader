# HOI4ModLoader

A C# plugin loader for Hearts of Iron IV, in the spirit of BepInEx. It changes no game files: everything happens in memory while the game runs.

The bundled plugins add quality-of-life features: national focus and research queues, auto construction, air wings for field marshals and more. The Performance plugin makes the game itself faster: by how its task threads are run, how its parallel loops are shared out, how few frames it draws, how the map is drawn, how it loads, and how saves are written and sent in multiplayer; the loader itself serves the game's own allocations from mimalloc and compresses with zlib-ng.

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
- **Settings → Mods tab:** turn plugins on or off and change their settings. Hover a plugin for its description. A change takes effect at the next start.
- **Main menu version label:** hover it for the list of loaded plugins.
- Each plugin's settings file is created in `HOI4ModLoader\config\` on first start.
- To try it: **Shift+click** a national focus or a technology to reserve it, and in the construction tab **Shift+click** a building to raise its auto construction target. What every plugin does is on the wiki: [Plugins](https://github.com/green1052/HOI4ModLoader/wiki/Plugins).

## Performance settings
All of them are on by default. Change them in Settings → Mods → Performance (they take effect at the next start), or in `HOI4ModLoader\config\com.green1052.perf.cfg`.
- `[ThreadPool]`: `TaskWaitBackoff` waits for a task with a short spin before giving up the thread; `WorkerScoutYield` has workers pick up queued work sooner and wake others only while more is queued; `WorkerSpinHoldUs` is how long a worker with no work spins for more (0: off); `NormalWorkerCap` and `LowWorkerCap` are the most workers of a lane (0: automatic, -1: no limit); `PinHybridCores` keeps the main thread and the first workers on a hybrid CPU's fast cores; `WorkerWakeNFix` bounds how many workers one wake-up reaches; `WorkerWakeStormFix` wakes one worker at a time; `WorkerWakeCascade` has a worker that takes work wake up to two more; `AntiBgThrottle` keeps Windows from slowing the game down in the background; `LptStaticShadowSteal` has each worker work through its planned share of a parallel loop first.
- `[Frames]`: `Speed5Decouple` draws fewer frames at speed 5, one every `Speed5RenderMs` (16) milliseconds; `IdleGraceMs` (200) is how long the player must be idle before one is dropped; `BackgroundRenderMs` (350) is the time between two frames in the background; `StartupNoVsync` turns vertical sync off while loading and at speed 5; `MenuFpsCap` (60) caps the frame rate in the main menu (0: uncapped).
- `[Map]`: `FrustumCullSimd` checks four camera planes at a time when deciding what of the map to draw; `ParallelRenderSort` sorts what the map draws with a faster sort, on several threads for long lists.
- `[Sim]`: `TriggerJit` evaluates and, nor and or triggers that are met often with generated code, looking their simple parts up without a call; `FormulaJit` evaluates scripted value formulas that are met often with generated code, folding their constant multipliers and addends into it; `FlagIndex` looks a flag up in an index of its container instead of walking it from the start; `IdeaScan` looks for a has_idea trigger's idea in the country's ideas four at a time; `OpenListQueue` moves the pathfinder's open list on without a division at each step; `EquipStockpile` reads a country's equipment stockpile two entries at a time when asked what is in it; `HeapSift` moves a heap's entries up over the one sifting down once, instead of swapping it down level by level; `HashedStrings` looks a hashed string up in an index of its table, kept on the thread that asks; `SupplySeries` adds up a supply score's falling steps at once; `SupplyMotorization` looks for a country's motorization four entries at a time; `OrderGroupSeqlock` reads an order's root group and parent group without their lock while nobody writes them; `TokenStringSeqlock` reads a lexer token's string from the table without its lock while nobody grows the table; `FixedSqrtMemo` remembers the fixed-point square root of an input on the thread that asked; `GuiCleanupShield` passes over what is not there when the GUI sweeps its widgets marked for deletion; `StatAccumulation` adds a unit's statistics four shares at a time; `FastFill` fills the supply's 0xFFFF words a byte at a time with one rep stosb; `TradeRelation` reads whether two countries can trade from their relation directly; `OverlordChain` walks the overlords' chains of two countries from the stack; `AddToModifier` adds a country's dynamic modifiers to its modifier without building a tooltip text for each when none is shown; `TechSharing` counts a technology sharing group's researched members by walking the game's tables instead of asking the game for each; `Diplomacy` looks for a special relation through the tag table directly, and says no at once to access and war goal questions whose lists are empty; `VariableNames` builds a variable's name, its prefix and its index included, in one string on the stack instead of five; `TheatreBundle` runs an event fired at once, a chosen event option and a peace conference's handovers of provinces in the game's theatre bundle, so its theatres are rebuilt once; `EffectChain` runs an effect's usual scope checks inline and a list of effects straight through, skipping the profile region and the scope check's call; `SupplySearch` runs the supply search over a table of hubs and naval routes grouped by sea region, with the game's own results; `SupplyWitness` writes a country's last supply search out again when everything that search read is still the same; `SupplyScore` works a supply score out in one go: its nodes' values summed, the falling series, the days and the bonus; `NavalAStar` searches a fleet's way over the sea with what the thread keeps from the last search; `StateAStar` searches a way from state to state with what the thread keeps from the last search; `NavalPathOpt` refuses a fleet's way at once when its waters do not touch or its goal cannot be entered; `NavalPathMemo` takes a fleet's way found this hour again while its ports are there; `StatePathOpt` refuses a way from state to state at once when the start lies on other land than the goal's; `NavalSpotting` skips a naval mission's hourly spotting while its kind has none to spot; `TaskForceWeather` skips a task force's second modifier lookup when the first one is zero; `AttritionDraws` works an army's attrition out with a random draw only where it can change what is lost; `AreaRebuild` looks a province up in an area two at a time, matches new areas' entries to the existing ones through an index, and finds a shared pair through one; `TradeCoalescer` updates each state's trade once at the end of a loop of offsite building effects, not after every level; `SupplyMemo` reads a province's supply distance from its memo without changing the map; `SupplyHelpers` puts a new entry into a supply map, or onto the end of a supply list, without the game's further work when its place is free; `SupplyListResize` fills the added entries of a supply list made longer all at once; `VariableMapLookup` finds a variable in a variable map, asks whether it is there and reads it with one probe of the map's buckets instead of the game's walk; `LeafBypass` answers a tag's index and country, a cached trade influence and a supply entry without the checks around them; `ControllerMatch` says whether a state's owner is in a sorted list of controllers, and whether two tags name one country, the same way; `FlipDir` turns the direction across a border around the same way; `BlockingOrder` says whether a unit's orders block it without the checks around its country lookup; `AirBaseCount` adds up the planes in a country's air bases in one pass instead of asking each wing group; `StateValues` finds a tag's modifier value and a resource's base amount in a state without the game's calls; `ActiveResource` says whether a state has an active resource item the same way; `BuildingHealth` works a building's health out without the game's division instruction.
- `[Loading]`: `StartupVfsCache` answers a file's attributes from one listing of its folder while loading; `StartupSeqReadHint` gives a file opened for reading Windows' read-ahead hint, and does not open one known to be missing; `StartupFindFirstAccel` fails a folder listing of a missing folder at once and reads the others with fewer Windows calls; `PhysfsAdaptiveBuffer` gives a file opened for reading no larger a buffer than the file itself; `BufferedFileLogger` writes the game's log file through a 64 KB buffer, flushed at most every 300 milliseconds; `ShaderDiskCache` keeps what the shader compiler made, so a shader seen before is not compiled again; `ShaderLookupCache` finds a shader asked for again instead of loading it; `TextureNegativeCache` does not search again for a texture file that is not there.
- `[Saving]`: `AsyncSaveSpool` writes saves in the background, so the game does not wait for the disk.
- `[MpTransfer]`: `Accelerated` sends a save to a joining player with more chunks in flight, `InitialInFlightChunks` (32) at first and `MaxInFlightChunks` (48) at most; `ImmediateAckRefill` sends more as soon as one was acknowledged; `Pacing` sends them evenly; `RetransmitTimeoutSec` (10) is when unacknowledged chunks are sent again.
- The loader's own, in `HOI4ModLoader\config\HOI4ModLoader.cfg`: `[Memory] Mimalloc` serves the game's own allocations up to 16 MB from mimalloc; `[Compression] ZlibNg` compresses and decompresses with zlib-ng, and `DeflateLevelCap` (0: no cap) caps the compression level the game may ask for.

## Documentation
- [Home](https://github.com/green1052/HOI4ModLoader/wiki/Home)
- [Installation](https://github.com/green1052/HOI4ModLoader/wiki/Installation): requirements, update, uninstall, usage
- [Plugins](https://github.com/green1052/HOI4ModLoader/wiki/Plugins): what each bundled plugin does
  - [Front Line](https://github.com/green1052/HOI4ModLoader/wiki/FrontLine)
  - [Army Support](https://github.com/green1052/HOI4ModLoader/wiki/ArmySupport)
  - [AI Assist](https://github.com/green1052/HOI4ModLoader/wiki/AiAssist)
  - [Performance](https://github.com/green1052/HOI4ModLoader/wiki/Plugins#performance)
- [Multiplayer](https://github.com/green1052/HOI4ModLoader/wiki/Multiplayer)
- [Start-up speed](https://github.com/green1052/HOI4ModLoader/wiki/Start-up-speed)
- [Game fixes](https://github.com/green1052/HOI4ModLoader/wiki/Game-fixes)
- [Troubleshooting](https://github.com/green1052/HOI4ModLoader/wiki/Troubleshooting)
- [Development](docs/development.md): building and writing plugins
- [License and disclaimer](https://github.com/green1052/HOI4ModLoader/wiki/License-and-disclaimer)

## License
HOI4ModLoader is free software under the [GNU Lesser General Public License v3.0](LICENSE). The components it ships with keep their own licenses: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
