# Development

## Layout
| Path | What |
|---|---|
| `bootstrap/` | `version.dll` proxy: C# compiled with Native AOT (`Boot.cs`: boots .NET 10 through hostfxr just before the game's entry point; the profiler and start-up prefetch) linked with C for what runs on the game's threads: `native.c` (the export forwarders, the entry point hook and the crash handler), `profiler.c` and `prefetch.c`, and the performance engine's native part (`perf/perf.c`, `perf/perf_alloc.c`, `perf/perf_threads.c`, `perf/perf.h`, `perf/perf_hook.h`: the mimalloc heap takeover and the task workers' thread entry). Its third-party libraries come from vcpkg (`vcpkg.json`). |
| `bootstrap/vcpkg.json` | The vcpkg manifest: `minhook`, `mimalloc` and `zlib-ng` for `version.dll`, installed into the untracked `bootstrap/vcpkg_installed/`. |
| `HOI4ModLoader/` | The core: plugin loading, patch API, signature scanning, config, logging, game structures, the settings window's Mods tab, the main menu version label, and the performance engine (`Perf/Perf*.cs`, its struct offsets in `Perf/PerfOffsets.cs`). |
| `plugins/<name>/` | One plugin per folder. |
| `plugins/<name>/gui/` | (optional) GUI snippets for `[assembly: GuiPatch]`, embedded in the DLL. |
| `plugins/<name>/localisation/` | (optional) Translations of the plugin's name, description and settings (`english.yml`, `korean.yml`). |
| `tests/Signatures.Tests/` | Checks every `[Signature]` and `[assembly: GuiPatch]` against the installed game (without running it), the performance engine's struct offsets, and its logic. |

## Building
Requirements: a .NET SDK, version 10 or later (the projects target .NET 10 and no `global.json` pins the SDK; `.github/workflows/release.yml` builds releases with 11.0.101), Visual Studio's "Desktop development with C++" (for `bootstrap`) with its "vcpkg package manager" component (it brings in `version.dll`'s third-party libraries; GitHub's Windows runners have it too), and the Steam version of HOI4 to deploy into.

```
dotnet build
```
- Every build deploys into the game folder (found through Steam's registry entry, or `-p:HOI4Dir=`).
- With the game running, plugins hot reload; locked core files only warn.
- `bootstrap` is published (`dotnet publish bootstrap`, Native AOT) when its sources, headers or `vcpkg.json` change; it needs the Visual Studio C++ tools for the C compiler and the linker. Its third-party libraries (MinHook, mimalloc, zlib-ng) come from vcpkg in manifest mode: the build runs the vcpkg that ships with the C++ tools (found through vswhere; no MSBuild integration) into `bootstrap\vcpkg_installed\` when `vcpkg.json` changes or a library is missing. A minute or so from source the first time, less once vcpkg's binary cache has them (seconds when nothing changed).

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

## Debugging and hot reload
- Set `WaitForDebugger = True` in `config\HOI4ModLoader.cfg`, start the game and attach a debugger to `hoi4.exe`: it stops before `Load()`.
- Rebuilding a plugin with the game running reverts every patch and loads the new DLLs. Plugin state (queues and such) resets. `HotReload = False` turns it off.
- `HOI4ModLoader\crash.log` (kept across starts, deleted at start once past 1 MB): native faults on a thread inside a hook or timer (the label names the hook the thread is under; the faulting `module+offset` says whose code it was, so a hook's label also covers the game original it calls), faults outside every module (hook stubs), and .NET's own fatal errors with the managed stack. `CrashTest = 1` or `2` under `[Debug]` crashes the game on purpose once, to check it.

## Measuring speed
At speed 5 the game runs one hourly tick per frame on the main thread, so the main thread's time per frame is the game's speed. With the performance engine's frame pacing on, a frame holds several ticks: take `[Perf] Enabled = False` as the baseline, or count game hours (`Game.Hour`) per second instead of frames.
- `HOI4ModLoader\profile-now` (see the [Start-up speed](https://github.com/green1052/HOI4ModLoader/wiki/Start-up-speed) wiki page) samples every thread for 60 s, unwinding through hoi4.exe, tbb.dll and the system DLLs; its "main thread" section says where a frame goes. Plugin code is JIT code and stops the unwind: look for the hooks above it.
- Compare changes by restarting the game on the same save for each variant and reading the game clock (`Game.Hour`) over a fixed time at speed 5: a save replays the same, so 1-2 % differences show. Guesses from the profile alone were often wrong.
- dotnet-trace's thread-time sampling exaggerates hooks (its suspensions land on their native/managed transitions): use it to find managed code, not to rank it.

## Multiplayer detection
A session whose server is a `CNetworkServer` (host) or `CProxyServer` (client) is multiplayer. Joining a lobby unloads `AffectsGameState` plugins; returning to single player loads them again.

## Performance engine
Speed-ups ported from [HOI4-MT](https://github.com/YuKiHipper/HOI4-MT) (MIT), written in C# in the core. `Loader` runs `Perf.Install` before its other hooks (the game's functions must be found before any hook changes them) and only logs when it throws, so a broken signature costs the features and nothing else. `Perf.Install` binds every `[Perf]` setting first (`Enabled = False` ends it there), finds the heap functions, switches Windows power throttling off for the process and, when `Mimalloc = True`, puts the heap on mimalloc, then finds every other `[Signature]`, reads the offsets and installs the modules one by one:

| Module | What it does |
|---|---|
| `Perf\Perf.cs` | The settings (`Enabled = False` is the master switch), the 32 `[Signature]`s (the test suite checks each), the addresses (`PerfState`), the power-throttling opt-out (`SetProcessInformation`), the call into `hm_perf_alloc_install`, the install order and the multiplayer switch. |
| `Perf\Perf.Threads.cs` | The CPU topology (cores, their caches, efficiency classes): the core count the game asks for, each worker thread and the main thread on their own core (the worker entry hooked by `version.dll`, natively), parallel-for loops cut into chunks that fit the workers, the wake-all fix, the spin wait. The pinning and the wake-all fix are on by default (`ThreadAffinity = False`, `WakeAllFix = False` turn them off): see the note on D3D11 below. |
| `Perf\Perf.Pacing.cs` | The hourly and daily tick hooks; speed 5 frame pacing (several game hours in one drawn frame), the alert throttle, and the navy's daily update on a helper thread beside the air's. |
| `Perf\Perf.Caches.cs` | Read-only epoch caches for the adjacency and decision checks during the supply and AI passes; an EMA table of what an AI core costs, so the longest run first. |
| `Perf\Perf.Leaf.cs` | Integer square roots from a table of the game's own answers; a branchless modifier lookup and an SSE2 folded variable-map lookup. |
| `Perf\Perf.Vfs.cs` | The start-up file cache: `GetFileAttributesExW` and `FindFirstFileW` answered from tables through the exe's import table, detached at the first game hour. |
| `Perf\Perf.Zlib.cs` | The game's nine zlib entry points bridged to zlib-ng, through the eight `zng_*` functions `version.dll` exports. |
| `Perf\PerfOffsets.cs` | The struct offsets, decoded from the game's code with Iced at start. |

- **Hooks:** `Patches.Hook<T>` (Reloaded.Hooks) for most: a detour that throws is logged once and the original runs, and the crash log names the hook. For functions the game calls on every task, `Patches.HookPointer` hooks a raw function pointer onto an `[UnmanagedCallersOnly]` static: no delegate marshalling, and nothing guards the detour but itself (`Log.Once` is the way to log from one). All of them are managed code: they pay a native→managed transition on every call and can stall while a GC runs, which is what keeps the heap takeover and the worker thread entry native. (A managed frame around long game code also means .NET, not the game, deals with an access violation below it: the runtime ends the process.)
- **Each module on its own:** it installs under the `Patches.Owner` `HOI4ModLoader.Perf.<name>`; when it throws, its hooks are reverted, `perf: <name>: ...` is logged, and the others go on. `Pacing`, `Caches` and `Leaf` test their logic first and stay off when the test fails; an offset a game update hid leaves its feature off; the modifier and variable lookups compare with the game's own answers for their first 65536 calls and switch off for good on a mismatch or a fault. The final `perf: 0x...` line is the mask of the `PerfFeature` bits running.
- **The native part** (`bootstrap\perf\perf.c`, `perf\perf_alloc.c`, `perf\perf_threads.c`, `perf\perf.h`, `perf\perf_hook.h`) is two exports: `hm_perf_alloc_install` takes over the game's five CRT heap functions with mimalloc through MinHook, switching on the functions that release or measure memory before those that hand it out, and `hm_perf_workers_install` hooks `CTaskWorker::ThreadEntry` when `ThreadAffinity = True`, setting each worker's affinity before the game's own entry runs (a worker's thread lives inside that entry for the whole session, so it must not have a managed frame on its stack). It stays native because these run on every thread at any moment, while .NET may be suspended for a GC (see the top of `bootstrap\native.c`). The heap takeover is on by default (`Mimalloc = False` turns it off): the game reads through pointers to memory it has freed, which the Windows heap tolerates, while mimalloc's free-list link in a freed block and its purging of emptied pages turned that into crashes in the graphics driver in October 2026, which is why `perf_alloc.c` sets mimalloc's `purge_delay` to -1, so a freed page is never reset or decommitted and a late read still sees the old bytes, and `destroy_on_exit` to 2, so nothing is collected or purged while the process exits. The crash dump of 2026-12-27 did not blame mimalloc (see the note on D3D11 below); it measured 2.5 % slower than the Windows heap at speed 5 in October, and a config file written while it was off by default keeps `Mimalloc = false`. It makes no hooks when the `malloc` or `free` prologue already looks hooked; C# records the functions' first 16 bytes in `Patches.Originals`, so signature scans still match. zlib-ng is linked into `version.dll` only to export the eight `zng_*` functions, which `Perf\Perf.Zlib.cs` resolves with `GetProcAddress`.
- **Task concurrency and D3D11** (the risk `WakeAllFix` and `ThreadAffinity` carry: set them to `False` if the game crashes inside the graphics driver): the game drives the D3D11 immediate context from its task workers without multithread protection, so who may touch the context is decided by the game's own scheduling, and anything that raises task concurrency (the wake count, chunking) can put two workers on it at once and corrupt the driver's command ring. The minidump of the crash of 2026-12-27 13:56 shows the NVIDIA driver's command-replay worker calling a NULL pointer through a corrupted command record while a task worker was inside `ID3D11DeviceContext::Map` with commands still pending. Doubling the wake count can turn a one-worker batch into two by itself, and the pinning assumed 6 threads where the game runs 10: two workers on each of 5 CPUs. The durable fix would be `ID3D11Multithread::SetMultithreadProtected(TRUE)` on the game's device or a lock around the game's dynamic-buffer helper, which needs a real game run to validate.
- **Multiplayer:** what changes the order things run in (AI scheduling, the read-only and decision caches, the daily concurrency) is off in multiplayer: at install when the session is already known, and from then on through `Perf.SetMultiplayer`, which `Loader.FollowMultiplayer` calls whenever its 250 ms check sees the mode change. Frame pacing and the alert throttle read the player count themselves on every call, so at speed 5 a frame holds several game hours in single player only: go by `Game.Hour`, not by frames.
- **Dependencies:** vcpkg's manifest mode (`bootstrap\vcpkg.json`: `minhook`, `mimalloc`, `zlib-ng`, the newest versions its `builtin-baseline` pins) installs into the untracked `bootstrap\vcpkg_installed\` with the `x64-windows-static` triplet. `Bootstrap.csproj` runs vcpkg when `vcpkg.json` changes or a library is missing, compiles the C against the installed headers and links the three static libraries. For newer libraries, raise the baseline there to a newer commit of vcpkg's registry; `vcpkg.json` is among the sources that republish `version.dll`.

To add or change a feature:
1. The game function: a `[Signature]` in `Perf\Perf.cs` (the signature tests check it), found with `Sig.Find` into `PerfState` before any hook is made. A struct field it reads: a decoder in `Perf\PerfOffsets.cs` that reads the offset from the game's code with Iced, never a number, and the known value asserted in `PerfTests.OffsetsOfInstalledGame`.
2. The setting: `config.Bind("Perf", ...)` in `Perf.Install`, above its `if (!enabled) return;` like the others, and a field in `PerfState`. A new feature gets a `PerfFeature` bit.
3. The hook, in its module's `Perf\Perf.*.cs`, from its `Install`: `Patches.Hook<T>`, or `Patches.HookPointer` onto an `[UnmanagedCallersOnly]` static for a function the game calls on every task. The game's function only through the hook's original, a self-test where there is logic, a `perf:` log line.
4. The [Performance engine](https://github.com/green1052/HOI4ModLoader/wiki/Performance-engine) wiki page.

Measure before and after as under [Measuring speed](#measuring-speed), with `[Perf] Enabled = False` as the baseline.

## After a game update
1. Run `dotnet test tests/Signatures.Tests` to find broken patterns and GUI patches.
2. Fix the patterns and struct offsets. `PerfTests.OffsetsOfInstalledGame` shows a moved offset as its new value: the loader reads offsets from the game's code, so the decoder usually still finds it; check it is the right field, then update the expected value. Until a `Perf\Perf.cs` signature is fixed, `Perf.Install` throws there: of the engine, only what went in before it runs (power throttling and mimalloc at most).
3. Raise the plugins' `GameVersion`.
