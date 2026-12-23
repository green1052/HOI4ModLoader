// The mimalloc takeover of the game's five CRT heap functions: hm_perf_alloc_install, the one perf export C# calls.
// C, because these hooks run on every thread at any moment, where calling into .NET could wait on its garbage collector.
#include "perf.h"
#include "perf_hook.h"

__declspec(dllexport) int __cdecl hm_perf_alloc_install(void* free_base, void* malloc_base, void* calloc_base, void* realloc_base, void* msize_base) {
    MH_STATUS status = MH_Initialize(); // once: a later call finds MinHook running and goes on
    if (status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED) return 0;
    return perf_alloc_install(free_base, malloc_base, calloc_base, realloc_base, msize_base) && perf_alloc_enable();
}
