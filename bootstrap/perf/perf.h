// The native half of the performance engine ported from HOI4-MT (MIT, github.com/YuKiHipper/HOI4-MT): the
// mimalloc heap hooks and the task workers' thread entry, the rest is C# (HOI4ModLoader\Perf\Perf.cs).
#pragma once

// 1 once the game's heap goes through mimalloc; 0 when skipped (an address is null, or the malloc/free prologue
// already looks hooked) or failed.
__declspec(dllexport) int __cdecl hm_perf_alloc_install(void* free_base, void* malloc_base, void* calloc_base, void* realloc_base, void* msize_base);

// 1 once each task worker is pinned to its cpu: cpus (count of them, each below 64) are the workers' cpus, taken by the
// index the worker object holds at index_offset; 0 when not hooked.
__declspec(dllexport) int __cdecl hm_perf_workers_install(void* worker_entry, const unsigned char* cpus, int count, int index_offset);

// native.c: labels the current thread for the crash log.
const char* hm_enter(const char* label);

// perf_alloc.c: the hooks made, then switched on in the order the game's heap needs
int perf_alloc_install(void* free_base, void* malloc_base, void* calloc_base, void* realloc_base, void* msize_base);
int perf_alloc_enable(void);

// perf_threads.c: the workers' thread entry hooked, each worker pinned to its cpu
int perf_workers_install(void* worker_entry, const unsigned char* cpus, int count, int index_offset);
