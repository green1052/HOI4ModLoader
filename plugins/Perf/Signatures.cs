using HOI4ModLoader;

namespace Performance;

/// <summary>Byte patterns for HOI4 1.20.2.1, checked by tests\Signatures.Tests.</summary>
public static partial class Signatures
{
    // ---- the game's task system (ThreadPool) ----

    /// <summary>
    /// CTaskManager::Init(manager, name, normal, low) -> manager: makes five workers (two normal, two low priority), then
    /// (normal - 2) and (low - 2) more.
    /// </summary>
    [Signature] public const string TaskInit = "48 8B C4 48 89 58 18 48 89 68 20 48 89 50 10 48 89 48 08 56 57 41 56 48 83 EC 50 41 8B E9 45 8B F0 48 8B DA 48 8B F1 0F 10 02";

    /// <summary>
    /// CTaskManager::CreateWorker(manager, name, priority, thread description) -> the lane slot holding the new worker, 0 when
    /// the lane is full: the worker object and its thread are made here.
    /// </summary>
    [Signature] public const string CreateWorker = "48 89 5C 24 18 48 89 54 24 10 55 56 57 41 54 41 55 41 56 41 57 48 81 EC 90 00 00 00 4D 8B F9 45 8B E0 48 8B FA 4C 8B E9 48 8D 99 00 01 00 00 41 8B C8";

    /// <summary>
    /// CTaskWorker::ThreadEntry(worker): takes the worker's index from +0x38 and its priority from +0x3C, then runs its loop.
    /// Not hooked: it only anchors the worker layout (a worker's thread must not start in managed code).
    /// </summary>
    [Signature] public const string WorkerEntry = "48 89 5C 24 18 48 89 6C 24 20 56 57 41 54 41 56 41 57 48 83 EC 40 48 8B D9 8B 51 38 E8 ? ? ? ? 8B 4B 3C";

    /// <summary>
    /// CTaskWorker::TryPopOrSleep(worker, out task) -> keep going: counts itself as a scout, pops its own queue, then the
    /// lane's, and sleeps on its slot when there is nothing to do.
    /// </summary>
    [Signature] public const string TryPop = "48 89 5C 24 10 48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 40 48 8B FA 4C 8B F1 48 8B 31 8B 49 3C E8 ? ? ? ? 8B C0 4C 69 C0 C0 02 00 00 48 81 C6 00 01 00 00 49 03 F0 33 DB 48 89 1F F0 FF 86 80 00 00 00";

    /// <summary>The try-pop of a worker's own task queue (queue, out task) -> bool. Its index mask is 0xFFF.</summary>
    [Signature] public const string LocalTryPop = "44 8B 41 40 4C 8B D2 4C 8B C9 66 0F 1F 44 00 00 8B 01 41 2B C0 85 C0 7E 6B 41 8D 50 01 41 8B C0 F0 0F B1 51 40 74 05 44 8B C0 EB E4 41 81 E0 FF 0F 00 00";

    /// <summary>The try-pop of a lane's shared task queue (queue, out task) -> bool. Its index mask is 0x7FFFFF.</summary>
    [Signature] public const string GlobalTryPop = "44 8B 41 40 4C 8B D2 4C 8B C9 66 0F 1F 44 00 00 8B 01 41 2B C0 85 C0 7E 6B 41 8D 50 01 41 8B C0 F0 0F B1 51 40 74 05 44 8B C0 EB E4 41 81 E0 FF FF 07 00";

    /// <summary>
    /// CTaskSystem::Wake(lane, mode): mode 0 wakes the first sleeping worker and, if none sleeps, every one; mode 1 wakes every one.
    /// </summary>
    [Signature] public const string Wake = "48 89 5C 24 10 56 48 83 EC 20 48 63 41 18 33 DB 48 8B F1 90 85 D2 75 51 44 8B C3 8B D3 85 C0 7E 25 4C 8B 0E 48 8B C8 49 8D 81 98 00 00 00 66 90 80 38 01";

    /// <summary>CTaskSystem::WakeN(lane, n): wakes n workers, every one of them if fewer than n are asleep.</summary>
    [Signature] public const string WakeN = "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 8B 41 18 48 8B F1 90 3B D0 7C 3E 8B 41 18 90 85 C0 0F 8E 82 00 00 00";

    /// <summary>CTaskSystem::WakeSlot(slot): marks the slot notified (2 at +0x98) and signals the worker sleeping on it.</summary>
    [Signature] public const string WakeSlot = "40 53 48 83 EC 20 48 8B D9 E8 ? ? ? ? 85 C0 75 4C 8B 43 4C 3D FF FF FF 7F 74 32 0F B6 83 98 00 00 00 48 8B CB C6 83 98 00 00 00 02 3C 01";

    /// <summary>
    /// CTask::Wait(task): pauses up to 512 times for 30 rounds, then yields the thread, until the task's state is 2 or 3
    /// (the byte at task[0x18] + 0x60).
    /// </summary>
    [Signature] public const string TaskWait = "40 53 48 83 EC 20 48 8B 59 18 48 85 DB 74 72 0F B6 43 60 3C 02 74 6A 33 D2 B9 01 00 00 00 66 90 0F B6 43 60 2C 02 3C 01 76 33 83 FA 1E 73 2E 81 F9 00 02 00 00";

    /// <summary>
    /// The hourly tick's wait for its parallel work: yields the thread and jumps back to the task's state check. The match is
    /// the last byte before the call; the task is in rbx there.
    /// </summary>
    [Signature] public const string HourlyWaitYield = "C6 80 25 07 00 00 01 E8 ? ? ? ? E9 ? ? ? ? 8B 45 77";

    /// <summary>CHourlyTick(game state): one game hour.</summary>
    [Signature] public const string HourlyTick = "40 55 53 56 57 41 54 41 55 41 56 41 57 48 8D AC 24 38 FF FF FF 48 81 EC C8 01 00 00 0F 29 B4 24 B0 01 00 00 4C 8B F9 45 33 E4";

    // ---- the frame governor (Frames) ----

    /// <summary>CInGameIdler::Render(idler): draws one frame in play.</summary>
    [Signature] public const string InGameRender = "48 89 5C 24 18 55 56 57 48 8D 6C 24 B9 48 81 EC 90 00 00 00 0F 29 B4 24 80 00 00 00 48 8B F1 E8 ? ? ? ? 48 8B D8 48 8B 16 48 8B CE";

    /// <summary>CFrontEndIdler::Render(idler): draws one frame in the main menu.</summary>
    [Signature] public const string FrontEndRender = "40 57 48 83 EC 30 80 B9 37 06 00 00 00 48 8B F9 0F 85 2E 01 00 00 48 8B 01 48 89 5C 24 40 48 89 74 24 48 48 8B B1 F0 04 00 00 FF 90 80 00 00 00";

    /// <summary>CScriptedWindowManager::Update(manager): updates the scripted windows. Its vtable's slot 7.</summary>
    [Signature] public const string ScriptedWindowsUpdate = "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 30 48 8B F9 41 B9 01 00 00 00 4C 8D 05 ? ? ? ? 33 D2 48 8D 4C 24 20 E8";

    /// <summary>CGraphicalMap::Update(map, camera, elapsed seconds, idler, flag): the map's update for one frame.</summary>
    [Signature] public const string MapUpdate = "48 89 5C 24 08 48 89 6C 24 18 48 89 74 24 20 48 89 54 24 10 57 41 54 41 55 41 56 41 57 48 81 EC 80 00 00 00 0F 29 74 24 70 0F 29 7C 24 60";

    /// <summary>CEntityAnim::Update(map, elapsed seconds): the map's animations for one frame.</summary>
    [Signature] public const string MapAnimation = "40 53 48 81 EC 80 00 00 00 48 8B 05 ? ? ? ? 48 8D 51 10 F3 0F 10 91 80 06 00 00 33 DB 0F 29 74 24 70 0F 28 F1";

    /// <summary>
    /// CD3D11Device::Present(device) -> whether it succeeded. Vertical sync unless the flag at +vsync is off: the byte
    /// compared with 0 just before the swap chain's Present is called.
    /// </summary>
    [Signature] public const string Present = "4C 8B DC 53 57 48 83 EC 58 48 8B 41 08 48 8B D9 49 89 73 E8 BE 01 00 00 00 C6 80 98 02 00 00 00 39 71 10 0F 8E 38 01 00 00";


    // ---- what the map draws (MapRender) ----

    /// <summary>
    /// MapGraph::FrustumCullRange(ctx, range): the provinces from range[0] to range[1] against up to three cameras'
    /// planes, which set their visibility flags and fill the visible and the extra list. An empty range returns at once.
    /// </summary>
    [Signature] public const string FrustumCull = "4C 8B DC 41 57 48 81 EC B0 00 00 00 8B 02 4C 8B F9 8B 52 04 3B C2 0F 84 ? ? ? ? 49 89 5B 08 0F 57 DB";

    /// <summary>
    /// std::_Sort_unchecked(first, last, ideal, pred) of the map's 16-byte render keys: by the int at 0, then by the
    /// qword at 8; 32 keys or fewer are insertion sorted, the rest quick sorted.
    /// </summary>
    [Signature] public const string SortRenderKeys = "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 56 41 57 48 83 EC 40 48 8B C2 41 0F B6 D9 48 2B C1 49 8B E8 48 83 E0 F0 48 8B F2 48 8B F9 48 3D 00 02 00 00";

    // ---- the parallel-for plan (Lpt) ----

    /// <summary>
    /// The AI update's parallel-for driver: its own loop over the AI objects, calling vtable slot 2 on each. The match is
    /// inside the driver.
    /// </summary>
    [Signature] public const string LptAiUpdate = "48 63 D3 48 8B 06 48 8B 08 48 8B 0C D1 48 8B 01 FF 50 10 FF C3 3B DF 75 E7";

    /// <summary>
    /// The country update's serial function: the game state's country array (the displacement at +23) read by index, the
    /// country's daily update called. The match is the function's first byte.
    /// </summary>
    [Signature] public const string LptCountryDaily = "4C 8B 16 4C 63 C3 49 8B 02 48 8B 10 49 8B 42 08 4E 63 0C 82 48 8B 88 ?? ?? ?? ?? 4A 8B 0C C9 E8 ?? ?? ?? ?? FF C3 3B DF";

    /// <summary>
    /// The country supply update's serial function: a supply system's country slots (at +0x108) by index, the slot's
    /// update called. Matched twice: the second country supply loop's is the same, only its update differs. The match
    /// is the function's first byte.
    /// </summary>
    [Signature(2)] public const string LptSupplyCountry = "48 8B 06 4C 63 C3 48 8B 10 48 8B 46 08 4E 63 0C 82 48 8B 88 08 01 00 00 4A 8D 0C C9 E8 ?? ?? ?? ?? 48 8B C8 E8 ?? ?? ?? ?? FF C3 3B DF";

    /// <summary>
    /// Whether two countries may trade: three of a country's fields compared with null in a row. The match is the second
    /// and third compare; the first lies up to 0x98 bytes before.
    /// </summary>
    [Signature] public const string LptCanTrade = "48 83 BB 60 02 00 00 00 75 11 48 83 BB 68 02 00 00 00 0F 94 C0";

    // ---- the loading-time caches (StartupCaches) ----

    /// <summary>
    /// CGraphics::GetOrLoadShader(graphics, a2, entry point, name, a5, a6, defines) -> the shader's index, -1 when it
    /// could not be loaded: the whole call is under one lock, which every loading worker waits on.
    /// </summary>
    [Signature] public const string GetOrLoadShader = "48 8B C4 48 89 58 20 4C 89 40 18 48 89 50 10 55 56 57 41 54 41 55 41 56 41 57 48 8D 68 A8 48 81 EC 20 01 00 00 0F 29 70 B8 4D 8B F9 4C 8B E9";

    /// <summary>
    /// OpenTextureFile(out file, path, whether to log) -> out file: tries the path with each image extension, and a
    /// null file means the texture is not there. The path is a copy, which it destroys.
    /// </summary>
    [Signature] public const string OpenTextureFile = "48 8B C4 48 89 58 08 48 89 70 18 48 89 50 10 55 57 41 54 41 56 41 57 48 8D 68 98 48 81 EC 40 01 00 00 0F 29 70 C8 45 0F B6 F8 48 8B FA 4C 8B F1 45 33 E4";
}
