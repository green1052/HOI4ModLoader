# Development

## Layout
| Path | What |
|---|---|
| `bootstrap/` | `version.dll` proxy: C# compiled with Native AOT (`Boot.cs`: boots .NET 10 through hostfxr just before the game's entry point, the crash log; `Prefetch.cs`: the start-up prefetch and its file recorder), linked with C for what must not run managed code: `native.c` (the export forwarders, the entry point hook, the breadcrumbs and the crash handler), and `perf\*.c` (the loader's own performance parts: the game's heap on mimalloc, its zlib on zlib-ng). |
| `HOI4ModLoader/` | The core: plugin loading, patch API, signature scanning, config, logging, game structures, the settings window's Mods tab, the main menu version label, and `PerfNative.cs` (which turns on `version.dll`'s own parts and finds the game functions they take over). |
| `plugins/<name>/` | One plugin per folder. |
| `plugins/<name>/gui/` | (optional) GUI snippets for `[assembly: GuiPatch]`, embedded in the DLL. |
| `plugins/<name>/localisation/` | (optional) Translations of the plugin's name, description and settings (`english.yml`, `korean.yml`). |
| `tests/Signatures.Tests/` | Checks every `[Signature]` and `[assembly: GuiPatch]` against the installed game (without running it). |

## Building
Requirements: a .NET SDK, version 10 or later (the projects target .NET 10 and no `global.json` pins the SDK; `.github/workflows/release.yml` builds releases with 11.0.101), Visual Studio's "Desktop development with C++" (for `bootstrap`), and the Steam version of HOI4 to deploy into.

```
dotnet build
```
- Every build deploys into the game folder (found through Steam's registry entry, or `-p:HOI4Dir=`).
- With the game running, locked files only warn; rebuilt plugins load at the next start.
- `bootstrap` is published (`dotnet publish bootstrap`, Native AOT) when its sources or headers change; it needs the Visual Studio C++ tools for the C compiler and the linker. The static libraries `perf\*.c` use come from vcpkg, the one Visual Studio ships: the `InstallVcpkg` target builds them once into `bootstrap\vcpkg_installed` from `bootstrap\vcpkg.json`, and the first build that publishes `bootstrap` downloads their sources from GitHub, so it needs a network connection.

A release folder (`out\`, relative to the repository). Release builds leave out the `.pdb` symbols (`-p:DeploySymbols=true` keeps them):
```
dotnet build -c Release -p:DeployDir=out
```

## Releases
The loader's version is `<Version>` in `HOI4ModLoader/HOI4ModLoader.csproj`. Raise it and push to `master`: `.github/workflows/release.yml` builds on a Windows runner, zips `out\` (`version.dll`, `HOI4ModLoader\`) and publishes release `v<Version>` with its tag and generated notes. A push that leaves the version as it is releases nothing (the release already exists); the workflow can also be run by hand from the Actions tab.

The runner has no game, so the signature tests don't run there: run `dotnet test tests/Signatures.Tests` locally first.

## Writing a plugin
```csharp
public static class Signatures   // the tests check every [Signature] here
{
    [Signature] public const string Foo = "48 89 5C 24 ? 57 48 83 EC 20";
    [Signature(Anchor = "Some engine string")] public const string Bar = "85 C0 0F 94 ?? E8"; // only inside functions using that string
}

[Plugin("com.green1052.myplugin", "My Plugin", "1.0.0", GameVersion = "1.20.2.1", AffectsGameState = true)]
[Dependency("com.green1052.other")]                // (optional) load after this plugin
public class MyPlugin : Plugin
{
    [Function(CallingConventions.Microsoft)] public delegate int FooFn(nint a);
    private IHook<FooFn>? _foo;

    public override void Load()                    // throwing reverts all of this plugin's patches
    {
        var foo = Sig.Find(Signatures.Foo);        // throws on 0 or 2+ matches
        var enabled = Config.Bind("Features", "Foo", true, "Description");
        Patches.Bytes(foo + 10, "74", "EB");       // throws if the expected bytes differ
        _foo = Patches.Hook<FooFn>(foo, a => _foo!.OriginalFunction(a) + 1);
        Patches.Asm(foo + 20, 10, "use64", "nop"); // replaces [at, +10) with assembly
        MainThread.Every(TimeSpan.FromSeconds(1), () => Log.Info("tick"));
    }
}
```
- `GameVersion`: the plugin is skipped on other game versions (struct offsets may have moved). Its config's `IgnoreGameVersion` overrides that.
- `Sig.Find` throws on 0 or 2+ matches. To find a hook point from what the code does rather than where it is: `Sig.Function(at)` is the function an address lies in (a function split in chained unwind parts counts as one), `Sig.Callers(target)` every direct call to a function, `Sig.References(text)` every instruction that takes a string's address, and `Sig.Pointer(at)` reads a pointer out of the game's data.
- `AffectsGameState`: the plugin changes game rules. It is switched off in multiplayer.
- A plugin with a multiplayer-safe way of doing its job (vanilla commands only) leaves `AffectsGameState` off and branches on `Multiplayer` in `Load()`; every plugin reloads when the mode changes. Make that fallback a setting (e.g. ArmySupport's `FieldMarshal`: attach in single player, spread over the armies in multiplayer), not a second plugin.
- `Config.Bind` settings in any section but `[General]` show in the Mods tab (true/false as checkboxes, numbers with arrows), in the order they're bound; clamp numbers to a sane range.
- Bind every setting in `Load()`, unconditionally (even a switched-off feature's, before anything that can throw): after a successful load the loader deletes the entries the plugin didn't bind, as settings a newer version dropped. At startup it also deletes `config\com.green1052.*.cfg` files whose plugin is no longer in `plugins\`.
- Register patches and `MainThread.Every` timers in `Load()`, so a reload cleans them up.
- Plugins load before the game's CRT has made its heap: `Allocator.Alloc` / `Commands.New` throw in `Load()`. To get the heap functions found before an AI thread needs them, call `Allocator.Resolve()` there.
- Hooks that run every frame or for every UI item must not allocate (a Gen0 GC stops the main thread, which is the game's speed at speed 5): early-out before anything that captures, and use `Log.Guard(what, (this, x), static s => ...)` rather than a closure.
- Send game actions with `Commands.New` / `TryPost`: they are the game's own commands, the same the UI sends, so multiplayer stays in sync. Ready-made: `Commands.Move`, `Unassign`, `NewOrderCommand` (battle plan play/stop, order delete...).
- Game structures more than one plugin reads live in the core, with their offsets and signatures: `Game` (countries, `Hour`, `AtWar`/`Allied`, `StrategicAir`, supply flow and network), `Province` (fields, terrain, forts, enemy/friendly, pockets, supply starvation, railways, key ground and break-ins), `State`, `Buildings`, `Construction` (free levels, lines, the construction command), `Division` (CArmy, its order group member, low supply), `LandCombat`, `Order` (COrder), `OrdersGroup`, `ProductionLine`, `AirRegions` (strategic regions, air combat and superiority in them), `GroundCrews` (More Ground Crews), `Native.Token` (lexer token names); `Gui.HotkeyPressed` (Ctrl+Alt+key) and `Gui.Selection`. Their game functions resolve on first use and are safe on the game's AI threads. Add a layout there once a second plugin needs it.
- Plugin ids look like `com.green1052.<name>`.

### Performance plugin
`plugins\Performance` speeds up the game's own code, not the plugins'. It changes when work is done, never what: no game rule, nothing other players see. Every part installs on its own in `Load()` (`Part.Try`), so one that fails is logged off and the others stay on. Hooks go in through `Patches.Hook<T>`, and offsets are read from the game's code (`FieldAfter`, `Frames.VsyncOffset`), not hardcoded. One file per part:
- `Performance.cs`: the plugin; binds every setting and installs the parts.
- `TaskThreads.cs`: how the game's task threads are run: no more workers than the CPU can use, wake-ups that reach only the workers needed, a wait that spins before it gives up the thread. `TaskThreads.Waits.cs` has the task waits.
- `Lpt.cs`: the schedule of one parallel-for site, its items ranked by what each cost the time before.
- `ParallelFor.cs`: finds the game's parallel-for drivers (countries, AI, supply, trade) and hooks their workers' lambdas to take the items in that order.
- `Frames.cs`: how few frames are drawn (at speed 5, in the background, in the main menu) and when vertical sync comes off. `Governor.cs` is what that is decided from: the clock, the player's input, how long frames and ticks took.
- `MapRender.cs`: the hooks of the map's frustum culling and of the sort of its render keys. `MapRender.Frustum.cs` tests four camera planes at a time; `MapRender.Sort.cs` is a radix sort, which `SortThreads.cs` runs in four parts at once for long lists.
- `StartupCaches.cs`: while the game loads, a shader asked for again is found instead of loaded again, and a texture file known to be missing is not searched for again. `ShaderDiskCache.cs` keeps what the shader compiler made, in a pack file under `HOI4ModLoader\cache\hoi4_shader_cache`.
- `SaveSpool.cs`: a save goes to memory first and a thread of the plugin's own writes it, to a temporary file that is then moved over the save. `SaveSpool.Files.cs` is the disk side: which paths are saves, the file calls and the queue.
- `TransferWindow.cs`: the host's side of a multiplayer save transfer keeps more chunks in flight than the game's eight. `TransferWindow.Control.cs` is the window's bookkeeping, with no game memory in it.
- `Signatures.cs`, `Signatures.Save.cs`, `Signatures.Transfer.cs`, `Signatures.Jit.cs`, `Signatures.Flags.cs`, `Signatures.Queue.cs`, `Signatures.Stockpile.cs`, `Signatures.Heaps.cs`, `Signatures.HashedStrings.cs`, `Signatures.SupplyMath.cs`, `Signatures.OrderGroup.cs`, `Signatures.TokenString.cs`, `Signatures.Sqrt.cs`, `Signatures.GuiCleanup.cs`, `Signatures.Stats.cs`, `Signatures.FastFill.cs`, `Signatures.TradeRelation.cs`, `Signatures.Overlord.cs`, `Signatures.AddToModifier.cs`, `Signatures.TechSharing.cs`, `Signatures.Diplomacy.cs`, `Signatures.VariableName.cs`, `Signatures.Theatre.cs`, `Signatures.Effect.cs`, `Signatures.SupplySearch.cs`, `Signatures.SupplyWitness.cs`, `Signatures.Pathfind.cs`, `Signatures.NavalMission.cs`, `Signatures.Attrition.cs`, `Signatures.Areas.cs`: the byte patterns of all of them, checked by the tests.
- `TriggerJit.cs`, `TriggerJit.Compile.cs`, `TriggerJit.Fold.cs`: an and, nor or or trigger met ten times in a row is compiled once into machine code that gives what the game's loop gives: blocks of the same kind under it are unrolled, a scripted trigger is its inner trigger, eight read-only leaves (tag, original tag, neighbour, war, major, government, technology, idea) are looked up without a call, and among read-only parts the dearer ones are asked later. A trigger built on the stack, under the profiler or the trigger log, inside a meta trigger (five guarded virtuals) or on a thread without the game's context, and every lookup whose ground is missing, is left to the game. The compiled triggers live in a table (16384 sets, 4 ways) under a session epoch that is forgotten when the game world changes (`Poll`, called from every frame and tick). `FormulaJit.cs` does the same for scripted value formulas (base, then trigger, multiplier and addend per node, in fixed point of 100000): the hot threshold is sixteen.
- `JitCode.cs`: executable memory for generated code that is never writable and executable through one address (W^X): each slab is a page-file mapping with a writable view and an execute-and-read view, and every function gets unwind information through a growable function table. `X64Writer` is the small x64 assembler the two JITs write with. `JitLayout.cs` reads from the game's code what the generated code refers to (addresses and field offsets).
- `FlagIndex.cs`: a flag container with 16 or more flags is asked through an index on the thread that asks (a hash table of its ids with twice as many places as entries and a 256-bit filter over them), used again until a flag is added to or removed from any container; smaller ones are walked as the game does.
- `IdeaScan.cs`: the has_idea trigger, asked outside the compiled triggers, looks a static idea up in the country's ideas four entries at a time; what kind of idea a trigger names is remembered per thread until the game world changes (`Poll`, called from the frames). It takes the compiled triggers' layout and hooks the evaluation that layout is read from, so it is installed after them.
- `OpenListQueue.cs`: the pathfinder's open list moves its two ring indices on by one and wraps at the capacity, in place of a signed remainder, at five places written over the game's expected bytes.
- `EquipStockpile.cs`: a country's equipment stockpile (pairs of an archetype and an amount) is read two pairs at a time when asked whether it is all zero and how much of an equipment it holds; the archetype's field is read from the game's own lookup.
- `HeapSift.cs`: four of the game's binary heaps (two supply heaps of 32-byte entries in two orders of the same keys, an eight-byte heap by its low 32 bits, the pathfinder's 32-byte heap by its cost) sift an entry down by moving the children up over it once instead of swapping it down level by level; the orders are the game's own comparators, so the heaps come out the same.
- `HashedStrings.cs`: a lookup of a hashed string in a table of 16 or more keys goes through an index of the table on the thread that asks (each text's first key by its hash, in eight places for the tables asked about most recently), used again while the table is the same and still shows five of its hashes; it is made over when the table changes or grows past its room, and no index is used again once the game world changes (`Poll`, called from the frames). It takes the compiled triggers' layout for the game state, so it is installed after them.
- `SupplyMath.cs`: a supply score's falling series is added up at once (the full steps as a triangle, the last partial step alone; a huge rate, a step of 0 or less, or a count above 100000 is the game's own loop), with its three globals read from the game's code; and a country's motorization mode is looked for four (country, mode) pairs at a time instead of twice one by one, the country's index from the tag table and the scale from a global; and `CSupplyScore::Evaluate` is worked out in one go around the series (the hub nodes' values summed, the series of it and of a fixed point 1, the days since the score's day times a global, the bonus, at least 0, times the score's part of its total), the day and the day scale read from the game's code.
- `OrderRoot.cs`: an order's root group and parent group are read without the order's locks while the order is up to date, no writer holds the lock and nobody refreshes an order of its stripe (64 version counters by address); else the game's write lock, update and unlock are called as before.
- `TokenString.cs`: a lexer token's string is read from the token table without the lock while a version counter (made odd around the table's grower, which is hooked) is even and the lock has no writer; the game's read otherwise, and before the table is set up.
- `SqrtMemo.cs`: the game's fixed-point square root (its first estimate and steps, worked out as the game does) is remembered per thread in 2048 places of two entries each; `Div` is the game's division by 100000 through its multiplier.
- `GuiCleanup.cs`: the GUI's sweep of its widgets marked for deletion compacts the two lists and destroys the marked widgets of the second, passing over a list that is not there, a place that is not there and a widget without a destructor; the call after the sweep is read from the game's code.
- `StatAccumulation.cs`: a unit's shares are added into a division's statistics (or the larger kept), each through the modifier and the two scales with the game's exceptions for the 3E, the one before it, the 45th, the 16th and the 41st; the shares are read four at a time and a group that is all zero is passed over.
- `FastFill.cs`: three fills of 0xFFFF words in the supply's naval base check are written over with a byte count twice as long and one `rep stosb`.
- `TradeRelation.cs`: whether two countries can trade is read from their relation directly (embargo, blocks, a war that has begun, then the owner's influence on the target's country), the cheap asks first.
- `OverlordChain.cs`: who up a country's chain of overlords is at war with, or allied to, the other side's chain: the other side's chain is gathered on the stack (64 at most, else the game is asked) and this side's chain is walked against it, the war test read from the relations and the alliance test through the game's slow one.
- `AddToModifier.cs`: a country's dynamic modifiers are added to its modifier (each entry's trigger asked under a scope bound to the entry's target, its fixed part added, its values evaluated into its cache) without the localisation string and the temporary modifier the game makes for every entry; when the destination wants a breakdown (its +0xBC), the game's own code runs for one entry at a time. What each helper is (scope constructor, setters, destructor, modifier checks and adds, a value's evaluation) is a signature, checked against the calls the game's function makes.
- `TechSharing.cs`: how many members of a technology sharing group researched a technology is walked straight through the game state's tag and country tables and each country's technology list (the entry at its definition's maximum counts; one blocked by every exclusion, or missing, does not; between the two the game's status is never 4), where the game looks each up through three calls. The twelve fields come from the game's own function and its three callees; an entry without a definition is the game's to judge.
- `Diplomacy.cs`: a diplomacy's special relations (12-byte entries of a reason and a tag, sorted) are searched with a branchless lower bound through the game state's tag table, the allies' too when asked; an empty access list or an access manager with five empty lists is no at once. A tag outside the table, a missing table, or anything not empty goes to the game's own function. The fields are checked against the game's two functions' bytes and callees.
- `VariableName.cs`: a variable's name (its own text, what its prefix evaluates to, a caret and its index or "num") is written on the stack and goes into the result once, on the game's heap, where the game makes a string per part and appends them. A prefix is a country's tag (resolved through the tag manager's map and table, in lower case from the game state's tag strings, only while that country is there), a state's number, or a number with its fraction after an underscore; a base longer than 192 bytes, any other prefix or a name of 4000 bytes or more goes to the game's own function. The fields come from the game's own function, its callees and the string copy's `operator new`.
- `TheatreBatch.cs`: an event fired at once, an event option chosen, and a peace conference's handovers of provinces (an occupation returned between two countries, a state's occupation returned, a state's controller set) run inside the game's theatre bundle (`CTheatreManager::BeginBundle`/`EndBundle`), so the theatres are rebuilt once at its end instead of after every change; on the main thread only, with the game state there and both of the manager's counters in range and unlocked, and never from inside EndBundle. The two counters are read from EndBundle's and BeginBundle's code. The reference's enemies-area rebuild coalescer that rides on these scopes is not ported: its rebuild function is not found in 1.20.2.1 by the reference's rules.
- `EffectChain.cs`: `CEffect::Execute` (0x586430) names a profile region after the effect, asks the game state (its +0xA3A) whether effects may run, checks the scope against the effect's wanted scopes through a call, and makes and destroys a scope guard around the effect's own execution (vtable slot 13). The common path is shorter: the three wanted scope kinds most effects name (a state, a country, any object: the wanted scopes' bits 2, 4 and 0x40, from vtable slot 19) are looked at in the scope itself and anything else goes to the game's check; a guard is made only when the thread's context (+0x28 of its local storage) has none; a guard with nothing to write back is dropped by clearing that flag. Under the profiler or the effect log, while the game state forbids effects, or without the game state or the thread's storage index, the game's own code runs. `CScriptedEffectList::Execute` runs each child's vtable slot 12 directly. The scope check, the guard's constructor (the formulas' scope guard) and the effect log's flag are read from `CEffect::Execute`'s code. The reference's calls into the trade coalescer (its deferred flush and offsite-building guard around these hooks) are left out: that coalescer is not merged.
- `SupplySearch.cs`: the game's two supply searches (the same but for whether a node's flag or its distance comes first in the heap) run as one engine with the game's every step in the game's order: reached provinces are told by a stamp instead of a cleared array, a province's hub is found through a table instead of three binary searches, and the naval routes are grouped by sea region once per search instead of both lists being walked for every port reached. The heap stays the game's binary heap with every entry it keeps, so two equal entries of one province come out in the game's order and the predecessor the map keeps is the game's; the node's order is three words compared as such, with every bit of the distances kept. The four game functions the search calls (the hub's cost, the list's push, the two maps' insertions) and the six globals it reads are found in its code. Nothing given, a start node beyond the provinces or no room for the scratch is the game's own function.
- `SupplyWitness.cs`: what one search of a country read and wrote is kept, and the next search of that country with the same start node writes it again when every read is as it was: the hubs' records and costs, the rail maps' content (hashed as the game makes each of them over, and hashed again from memory at the replay), the requirements' allowances, the ports' zones, the sea distances and the five globals. The maps must start empty with the room they had, and nothing is kept when a rail map was made over or the supply was reset while the search ran; anything else is the game's search again, so a replay is never anything but the game's result. It is keyed by the country's supply system and needs the `RebuildHubRailGraph` hook; `CSupplySystem::UpdateSupply` without the incremental byte, or with another system, counts as a reset.
- `Pathfind.cs`, `Pathfind.Naval.cs`, `Pathfind.State.cs`: the navy's and the states' pathfinders search on what the thread that asks keeps between searches (a stamp per place, the nodes and the heap). The navy's searches a compact graph of the map made over when the map changes, refuses at once waters that do not touch, a goal that cannot be entered and a region the start's cannot reach, and takes a path found this hour again while its ports are there; the states' leaves out starts on other land than the target's and makes the game's passes check itself, each country's answer kept for the search, and answers that check for its other callers too. The refusals and the memory are three settings of their own (`NavalPathOpt`, `NavalPathMemo`, `StatePathOpt`): without them every canal and every step is asked of the game, and nothing is refused before a search or taken again. Their helpers and globals are read from the game's code, the game world is watched from the frames (`Poll`) and the hour counted from the ticks; the states' takes the compiled triggers' layout for the game state, so it is installed after them.
- `NavalSpotting.cs`: two places of a naval mission's hourly update (`Patches.Asm`, the game's own bytes checked first) jump over the block that works the spotting out while the mission's kind has none (the byte at 0x30, the type at 0x14, a combat's count at the mission's 0x1B4), with the block's constant in r13 and rdi and rdx 0 as it leaves them; with the out-of-sync log's three flags (read from the log's code: an assert's, and the first two compared with 0) on, the game's code runs.
- `TaskForceWeather.cs`: a task force's modifier value (`Patches.Asm`) jumps from right after the first modifier was read over the lookup of the second and its sum (add [rsi],rdx) when the first is 0.
- `AttritionLoss.cs`: `CArmy::ApplyAttrition` replaced by the game's own computation with the per-slot draws taken only where they can change the loss (the counter moves on by one either way, so every later draw is the same); the tracker is found through the manager's entries (the theatre's handle at 0xE0) before the game's lookup. Its globals, the nine functions it calls, the two reliability offsets and the draw's counter and seed are read from the game's code (`Read`), anchored on the bytes before each call.
- `AreaRebuild.cs`: three of the theatre manager's areas. `CArea::AddProvince` looks the province up in the area's list two at a time before it registers and pushes it (the two callees and the change flag's guard read from the code); the matching of new areas' entries (0xC0 bytes, keyed by their first 16) to the existing ones (keyed by the qword at 0x70) goes through a per-thread open-addressing index of the entries instead of every entry against every area (16 entries or fewer, or a nested call: the game's own), with the key's other resolution (read from the code) tried when the key itself is not among the entries; `HasCommonPair16` asks the shorter list's index for every pair of the longer one.
- `Cpu.cs`, `Kernel.cs`, `Instructions.cs`, `Part.cs`: shared helpers (the CPU layout and the worker numbers derived from it, Windows calls the runtime has no wrapper for, four instructions it has no intrinsic for: `rdtsc`, `umonitor`, `umwait` and the thread environment block, and `Part.Try`).

The decisions that can be made on paper (which workers a wake-up reaches, how many workers a CPU gets, when a frame is dropped, how a parallel loop is ranked and shared, the transfer window, the flags' index, the idea scan, the open list's wrap, the stockpile's reads, the orders' groups, the token strings, the square root's memo, the GUI's sweep, the statistics' accumulation, the trade relation, the overlords' chains, the supply search and its replay) are unit-tested in `tests\Signatures.Tests\Perf`, as is the shape of every hook delegate against a native function and where every parallel-for site is in the installed game. `SupplySearchTests` holds a C# model of the game's own supply search, written from its disassembly, that the engine's every byte is compared with over random worlds (land, rails, ports, ties, unreachable provinces, duplicate hubs) and that the replay is compared with after each input is changed one at a time. The generated code itself runs against made-up triggers and formulas in `JitCodeTests`, `TriggerJitTests` and `FormulaJitTests`. A test class that calls `Patches.Hook` must carry `[Collection("Patches")]`: xunit runs test classes in parallel, and they share the patch bookkeeping (`Patches.Owner`, `Patches.Record`), which would be corrupted.

Its settings are the plugin's own, in `config\com.green1052.perf.cfg`: `[ThreadPool]`, `[Frames]`, `[Map]`, `[Loading]`, `[Saving]`, `[MpTransfer]` and `[Sim]`, all on by default.

The loader itself has two native parts, compiled into `version.dll`: `bootstrap\perf\perf_heap.c` serves the game's own allocations (up to 16 MB) from mimalloc, and `bootstrap\perf\perf_zlib.c` puts zlib-ng in place of the game's zlib. `PerfNative.cs` finds the game functions they take over and turns them on as the core config (`config\HOI4ModLoader.cfg`) asks: `[Memory] Mimalloc` and `[Compression] ZlibNg`, with `DeflateLevelCap` the most compression level the game may ask for (0: no cap). Their static libraries come from vcpkg (see Building).

### Translations
Files in `localisation/<language>.yml` (the game's format, UTF-8 with BOM) are embedded in the DLL.

| Key | What |
|---|---|
| `<id>.name` | Plugin name (English comes from `[Plugin]`) |
| `<id>.desc` | Plugin description (the Mods tab tooltip) |
| `<id>.<setting key>`, `<id>.<setting key>.desc` | A setting's name and description |

Read them with `Loc.Get(key, fallback)`: the game's language, else English, else `fallback`.

### Game files (GUI)
Plugins change vanilla interface files without shipping copies of them: declare the change and the loader builds the file from the installed game at startup into `HOI4ModLoader\ui`, which it mounts in front of the game's virtual file system (PhysFS, exported by `hoi4.exe`). Players install no mod. Files of disabled plugins are left out.
```csharp
[assembly: GuiPatch("interface/countryconstructionsview.gui", "gui/auto_construction_target.gui",
    After = @"(?s)name = ""start_construction_entry"".*?(?=\n\t\})")]   // or Replace = regex, with ${1} etc. in the snippet
```
If a pattern stops matching after a game update, the loader leaves the vanilla file and logs an error; the signature tests catch it first. Keep to `interface/` and `localisation/`: anything in the checksum (`common`, `events`, `history`, `map`) would break multiplayer and achievements.

### Map arrows
`MapArrows` draws arrows with the game's own map arrow manager, in the supply map's style, tinted, in any map mode; nothing is sent, so other players see nothing. The manager is caught from the game's first arrow in each game (`Ready`). `Make(r, g, b)` gives an arrow to keep for the game, `Draw(arrow, points)` shows it along map positions (`Position(province)`) with its head on the last, `Hide(arrow)` hides it. `Flash(fromId, toId, r, g, b)` shows an arrow between two provinces for about 8 seconds, from a small reused pool, only with `[Debug] AiActionArrows` on: the AI plugins mark what they just did with it. Main thread only.

## Debugging
- Set `WaitForDebugger = True` in `config\HOI4ModLoader.cfg`, start the game and attach a debugger to `hoi4.exe`: it stops before `Load()`.
- Plugins load once per start: restart the game to try a rebuilt one.
- `HOI4ModLoader\crash.log` (kept across starts, deleted at start once past 1 MB): native faults on a thread inside a hook or timer (the label names the hook the thread is under; the faulting `module+offset` says whose code it was, so a hook's label also covers the game original it calls), faults outside every module (hook stubs), and .NET's own fatal errors with the managed stack.

## Measuring speed
At speed 5 the game runs one hourly tick per frame on the main thread, so the main thread's time per frame is the game's speed.
- Compare changes by restarting the game on the same save for each variant and reading the game clock (`Game.Hour`) over a fixed time at speed 5: a save replays the same, so 1-2 % differences show. Guesses from a profile alone were often wrong.
- dotnet-trace's thread-time sampling exaggerates hooks (its suspensions land on their native/managed transitions): use it to find managed code, not to rank it.

## Multiplayer detection
A session whose server is a `CNetworkServer` (host) or `CProxyServer` (client) is multiplayer. Joining a lobby unloads `AffectsGameState` plugins; returning to single player loads them again.

## After a game update
1. Run `dotnet test tests/Signatures.Tests` to find broken patterns and GUI patches.
2. Fix the patterns and struct offsets.
3. Raise the plugins' `GameVersion`.
