// The native half of the performance engine: hm_perf_alloc_install, the mimalloc takeover of the game's five CRT heap
// functions, and hm_perf_workers_install, the task workers' thread entry (perf_threads.c). The two exports C# calls.
// C, because these hooks run on every thread at any moment, where calling into .NET could wait on its garbage collector.
#include "perf.h"
#include "perf_hook.h"

static int minhook_ready(void) {
    MH_STATUS status = MH_Initialize(); // once: a later call finds MinHook running and goes on
    return status == MH_OK || status == MH_ERROR_ALREADY_INITIALIZED;
}

__declspec(dllexport) int __cdecl hm_perf_alloc_install(void* free_base, void* malloc_base, void* calloc_base, void* realloc_base, void* msize_base) {
    if (!minhook_ready()) return 0;
    return perf_alloc_install(free_base, malloc_base, calloc_base, realloc_base, msize_base) && perf_alloc_enable();
}

__declspec(dllexport) int __cdecl hm_perf_workers_install(void* worker_entry, const unsigned char* cpus, int count, int index_offset) {
    if (!minhook_ready()) return 0;
    return perf_workers_install(worker_entry, cpus, count, index_offset);
}
