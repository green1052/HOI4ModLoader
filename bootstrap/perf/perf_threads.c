// The task workers' thread entry: each worker is pinned to its cpu before the game's own entry runs.
// Ported from HOI4-MT's scheduler_hooks.cpp (MIT). Native, not C#: a worker's thread lives inside this entry for
// the whole session, and an access violation in a game task must unwind to the game's own handlers, as it does
// without us; through a managed frame the .NET runtime ends the process instead.
#include "perf.h"
#include "perf_hook.h"
#include <stdint.h>
#include <windows.h>

typedef uintptr_t(*WorkerEntryFn)(void*); // CTaskWorker::ThreadEntry(worker): what the game's thread start passes on

static Hook g_worker_entry;
static unsigned char g_cpus[64]; // one processor group is all an affinity mask can say
static int g_cpu_count;
static int g_index_offset;

static const char g_label[] = "HOI4ModLoader.Perf.Threads: a task worker's thread entry";

static uintptr_t detour_worker_entry(void* worker) {
    // The thread stays in the worker for good: named once, for the crash log (native.c's hm_enter).
    hm_enter(g_label);
    if (worker) {
        const int index = *(const int*)((const unsigned char*)worker + g_index_offset);
        SetThreadAffinityMask(GetCurrentThread(), (DWORD_PTR)1 << g_cpus[(index >= 0 ? index : 0) % g_cpu_count]);
    }
    return ORIGINAL(g_worker_entry, WorkerEntryFn)(worker);
}

int perf_workers_install(void* worker_entry, const unsigned char* cpus, int count, int index_offset) {
    if (!worker_entry || !cpus || count <= 0 || index_offset <= 0) return 0;
    for (g_cpu_count = 0; g_cpu_count < count && g_cpu_count < 64; g_cpu_count++) {
        if (cpus[g_cpu_count] >= 64) return 0;
        g_cpus[g_cpu_count] = cpus[g_cpu_count];
    }
    g_index_offset = index_offset;
    if (!hook_create(&g_worker_entry, worker_entry, &detour_worker_entry)) return 0;
    if (!hook_enable(&g_worker_entry)) {
        MH_RemoveHook(worker_entry);
        return 0;
    }
    return 1;
}
