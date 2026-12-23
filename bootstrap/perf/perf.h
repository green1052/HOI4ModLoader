// The native half of the performance engine ported from HOI4-MT (MIT, github.com/YuKiHipper/HOI4-MT): only the
// mimalloc heap hooks are left, the rest is C# (HOI4ModLoader\Perf\Perf.cs).
#pragma once

// 1 once the game's heap goes through mimalloc; 0 when skipped (an address is null, or the malloc/free prologue
// already looks hooked) or failed.
__declspec(dllexport) int __cdecl hm_perf_alloc_install(void* free_base, void* malloc_base, void* calloc_base, void* realloc_base, void* msize_base);

// perf_alloc.c: the hooks made, then switched on in the order the game's heap needs
int perf_alloc_install(void* free_base, void* malloc_base, void* calloc_base, void* realloc_base, void* msize_base);
int perf_alloc_enable(void);
