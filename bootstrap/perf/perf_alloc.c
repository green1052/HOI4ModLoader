// The game's heap goes through mimalloc: its five CRT allocation functions are hooked.
// Ported from HOI4-MT's allocator_hooks.cpp (MIT).
#include "perf_hook.h"
#include <string.h>
#include <mimalloc.h> // vcpkg's, from bootstrap\vcpkg_installed

typedef void(__cdecl* FreeFn)(void*);
typedef void*(__cdecl* MallocFn)(size_t);
typedef void*(__cdecl* CallocFn)(size_t, size_t);
typedef void*(__cdecl* ReallocFn)(void*, size_t);
typedef size_t(__cdecl* MsizeFn)(void*);

static Hook g_free, g_malloc, g_calloc, g_realloc, g_msize;

// The most the game's allocator can hand out; above this is an error in its own allocator too.
#define MAX_CRT_ALLOC ((size_t)-0x20)

static void __cdecl detour_free(void* block) {
    if (!block) return;
    if (mi_is_in_heap_region(block)) {
        mi_free(block);
        return;
    }
    ORIGINAL(g_free, FreeFn)(block);
}

static void* __cdecl detour_malloc(size_t size) {
    if (size > MAX_CRT_ALLOC) return NULL;
    return mi_malloc(size ? size : 1);
}

static void* __cdecl detour_calloc(size_t count, size_t size) {
    if (count != 0 && size > MAX_CRT_ALLOC / count) return NULL;
    return mi_calloc(count ? count : 1, size ? size : 1);
}

static size_t __cdecl detour_msize(void* block) {
    if (block && mi_is_in_heap_region(block)) return mi_usable_size(block);
    return ORIGINAL(g_msize, MsizeFn)(block);
}

static void* __cdecl detour_realloc(void* block, size_t size) {
    size_t old;
    void* fresh;
    if (!block) return detour_malloc(size);
    if (size == 0) {
        detour_free(block);
        return NULL;
    }
    if (size > MAX_CRT_ALLOC) return NULL;
    if (mi_is_in_heap_region(block)) return mi_realloc(block, size);
    // A block from before the hooks: move it, then give it back to the CRT.
    old = ORIGINAL(g_msize, MsizeFn)(block);
    fresh = mi_malloc(size);
    if (!fresh) return NULL;
    if (old != (size_t)-1 && old > 0) memcpy(fresh, block, old < size ? old : size);
    ORIGINAL(g_free, FreeFn)(block);
    return fresh;
}

static int already_hooked(const unsigned char* code) {
    return code[0] == 0xE9 || (code[0] == 0xFF && code[1] == 0x25) ||
           (code[0] == 0x48 && code[1] == 0xB8 && code[10] == 0xFF && code[11] == 0xE0);
}

// On in this order: the functions that release or measure memory first, so nothing is handed back to the wrong heap
// once the others start handing out mimalloc blocks.
int perf_alloc_enable(void) {
    return hook_enable(&g_free) && hook_enable(&g_msize) && hook_enable(&g_realloc) &&
           hook_enable(&g_malloc) && hook_enable(&g_calloc);
}

int perf_alloc_install(void* free_base, void* malloc_base, void* calloc_base, void* realloc_base, void* msize_base) {
    void* made[5];
    int i, count = 0;
    if (!free_base || !malloc_base || !calloc_base || !realloc_base || !msize_base) return 0;
    // Something else already hooks the heap: leave it alone.
    if (already_hooked(malloc_base) || already_hooked(free_base)) return 0;
    mi_process_init();
    // Never reset or decommit a freed page: a stale pointer then still sees the old bytes, as 24ea3c4 did.
    mi_option_set(mi_option_purge_delay, -1);
    // No forced collect or purge at process exit: other threads still run then.
    mi_option_set(mi_option_destroy_on_exit, 2);
    mi_thread_init();
    if (hook_create(&g_free, free_base, &detour_free)) made[count++] = free_base;
    if (hook_create(&g_msize, msize_base, &detour_msize)) made[count++] = msize_base;
    if (hook_create(&g_realloc, realloc_base, &detour_realloc)) made[count++] = realloc_base;
    if (hook_create(&g_malloc, malloc_base, &detour_malloc)) made[count++] = malloc_base;
    if (hook_create(&g_calloc, calloc_base, &detour_calloc)) made[count++] = calloc_base;
    if (count != 5) {
        for (i = 0; i < count; i++) MH_RemoveHook(made[i]);
        return 0;
    }
    return 1;
}
