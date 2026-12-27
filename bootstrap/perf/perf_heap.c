// The game's heap. Blocks up to 16 MB that the game asks its C runtime's heap for with no special flag come from
// mimalloc instead. The game's imports of the four heap functions are pointed here, and ntdll's own three as well,
// so a block mimalloc gave out goes back to mimalloc whichever DLL frees it.
// C, because this runs on every game thread, where calling into .NET could wait on its garbage collector.
#include <windows.h>
#include <string.h>
#include <mimalloc.h>
#include <MinHook.h>

#define MAX_BYTES (16ULL * 1024 * 1024)
#define SE_LOCK_MEMORY_PRIVILEGE 4

static HANDLE g_crtHeap;         // the one heap the game's C runtime allocates from
static volatile LONG g_accept;   // 1 once mimalloc takes new blocks
static int g_installed;

// The functions the game's import slots held, and ntdll's, for whatever mimalloc did not give out.
static LPVOID  (WINAPI *g_alloc)(HANDLE, DWORD, SIZE_T);
static BOOL    (WINAPI *g_free)(HANDLE, DWORD, LPVOID);
static LPVOID  (WINAPI *g_realloc)(HANDLE, DWORD, LPVOID, SIZE_T);
static SIZE_T  (WINAPI *g_size)(HANDLE, DWORD, LPCVOID);
static BOOLEAN (NTAPI  *g_rtlFree)(PVOID, ULONG, PVOID);
static PVOID   (NTAPI  *g_rtlRealloc)(PVOID, ULONG, PVOID, SIZE_T);
static SIZE_T  (NTAPI  *g_rtlSize)(PVOID, ULONG, PVOID);

// mimalloc hands out multiples of 16 bytes, as the C runtime's heap does.
static SIZE_T Rounded(SIZE_T bytes) { return bytes <= 16 ? 16 : (bytes + 15) & ~(SIZE_T)15; }

static void OutOfMemory(ULONG flags) {
    if (flags & HEAP_GENERATE_EXCEPTIONS) RaiseException(STATUS_NO_MEMORY, 0, 0, NULL);
}

// A mimalloc block asked to grow or shrink. In place only: kept when the new size fits, extended when it can be.
static PVOID Resized(PVOID block, ULONG flags, SIZE_T bytes) {
    if (bytes > (SIZE_T)-1 - 16) { OutOfMemory(flags); return NULL; }
    SIZE_T want = Rounded(bytes);
    SIZE_T have = mi_usable_size(block);
    if (flags & HEAP_REALLOC_IN_PLACE_ONLY) {
        if (want <= have) return block;
        PVOID grown = mi_expand(block, want);
        if (!grown) { OutOfMemory(flags); return NULL; }
        if ((flags & HEAP_ZERO_MEMORY) && want > have) memset((BYTE*)grown + have, 0, want - have);
        return grown;
    }
    PVOID moved = flags & HEAP_ZERO_MEMORY ? mi_rezalloc(block, want) : mi_realloc(block, want);
    if (!moved) OutOfMemory(flags);
    return moved;
}

static LPVOID WINAPI Alloc(HANDLE heap, DWORD flags, SIZE_T bytes) {
    if (g_accept && bytes <= MAX_BYTES && !(flags & ~(HEAP_ZERO_MEMORY | HEAP_NO_SERIALIZE)) && heap && heap == g_crtHeap) {
        PVOID block = flags & HEAP_ZERO_MEMORY ? mi_zalloc(Rounded(bytes)) : mi_malloc(Rounded(bytes));
        if (block) return block;
    }
    return g_alloc(heap, flags, bytes);
}

static BOOL WINAPI Free(HANDLE heap, DWORD flags, LPVOID block) {
    if (block && mi_is_in_heap_region(block)) { mi_free(block); return TRUE; }
    return g_free(heap, flags, block);
}

static SIZE_T WINAPI Size(HANDLE heap, DWORD flags, LPCVOID block) {
    return block && mi_is_in_heap_region(block) ? mi_usable_size(block) : g_size(heap, flags, block);
}

static LPVOID WINAPI Realloc(HANDLE heap, DWORD flags, LPVOID block, SIZE_T bytes) {
    return block && mi_is_in_heap_region(block) ? Resized(block, flags, bytes) : g_realloc(heap, flags, block, bytes);
}

static BOOLEAN NTAPI RtlFree(PVOID heap, ULONG flags, PVOID block) {
    if (block && mi_is_in_heap_region(block)) { mi_free(block); return TRUE; }
    return g_rtlFree(heap, flags, block);
}

static SIZE_T NTAPI RtlSize(PVOID heap, ULONG flags, PVOID block) {
    return block && mi_is_in_heap_region(block) ? mi_usable_size(block) : g_rtlSize(heap, flags, block);
}

static PVOID NTAPI RtlRealloc(PVOID heap, ULONG flags, PVOID block, SIZE_T bytes) {
    return block && mi_is_in_heap_region(block) ? Resized(block, flags, bytes) : g_rtlRealloc(heap, flags, block, bytes);
}

// ---- the game's import table ----

// The slot through which the module calls <function> of the heap API (kernel32 forwards them to kernelbase, or the API set).
static void** ImportSlot(HMODULE module, const char* function) {
    BYTE* base = (BYTE*)module;
    IMAGE_NT_HEADERS* nt = (IMAGE_NT_HEADERS*)(base + ((IMAGE_DOS_HEADER*)base)->e_lfanew);
    DWORD directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress;
    if (!directory) return NULL;
    for (IMAGE_IMPORT_DESCRIPTOR* dll = (IMAGE_IMPORT_DESCRIPTOR*)(base + directory); dll->Name; dll++) {
        const char* name = (const char*)(base + dll->Name);
        if (_stricmp(name, "kernel32.dll") && _stricmp(name, "kernelbase.dll")
            && _stricmp(name, "api-ms-win-core-heap-l1-1-0.dll") && _stricmp(name, "api-ms-win-core-heap-l1-2-0.dll")) continue;
        IMAGE_THUNK_DATA* named = (IMAGE_THUNK_DATA*)(base + (dll->OriginalFirstThunk ? dll->OriginalFirstThunk : dll->FirstThunk));
        for (IMAGE_THUNK_DATA* slot = (IMAGE_THUNK_DATA*)(base + dll->FirstThunk); named->u1.AddressOfData; named++, slot++) {
            if (IMAGE_SNAP_BY_ORDINAL(named->u1.Ordinal)) continue;
            if (!strcmp((const char*)((IMAGE_IMPORT_BY_NAME*)(base + named->u1.AddressOfData))->Name, function)) return (void**)slot;
        }
    }
    return NULL;
}

// Whether the slot holds the heap function Windows ships (through kernel32 or kernelbase, or ntdll's own), not another hook.
static int PointsAtSystem(void** slot, const char* kernel, const char* ntdll) {
    void* current = *slot;
    HMODULE k32 = GetModuleHandleW(L"kernel32.dll"), kbase = GetModuleHandleW(L"kernelbase.dll"), nt = GetModuleHandleW(L"ntdll.dll");
    void* shipped[3] = { k32 ? (void*)GetProcAddress(k32, kernel) : NULL, kbase ? (void*)GetProcAddress(kbase, kernel) : NULL, nt ? (void*)GetProcAddress(nt, ntdll) : NULL };
    for (int i = 0; i < 3; i++) if (current && current == shipped[i]) return 1;
    return 0;
}

static int Point(void** slot, void* target, void** saved) {
    DWORD old;
    if (!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) return 0;
    *saved = *slot;
    *slot = target;
    VirtualProtect(slot, sizeof(void*), old, &old);
    return 1;
}

// Whether memory may be locked in place, so large pages are worth asking for: the privilege is on, and the large
// page size is a power of two from 2 MB up.
static int CanLockMemory(void) {
    LONG(NTAPI * adjust)(ULONG, BOOLEAN, BOOLEAN, PBOOLEAN) = (void*)GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "RtlAdjustPrivilege");
    SIZE_T large = GetLargePageMinimum();
    BOOLEAN was = 0;
    return adjust && adjust(SE_LOCK_MEMORY_PRIVILEGE, 1, 0, &was) == 0 && large >= 2ULL * 1024 * 1024 && !(large & (large - 1));
}

// Turns the shield on. 1: on. 0: off, for a reason the caller reports: Wine, the imports not found or already
// hooked, or ntdll's functions could not be detoured. Nothing is left half changed.
__declspec(dllexport) int hm_heap_install(void) {
    if (g_installed) return 1;
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    if (!ntdll || GetProcAddress(ntdll, "wine_get_version")) return -1; // Wine's heap calls crash through the detours

    HMODULE exe = GetModuleHandleW(NULL);
    void** alloc = ImportSlot(exe, "HeapAlloc"), ** free = ImportSlot(exe, "HeapFree"), ** realloc = ImportSlot(exe, "HeapReAlloc"), ** size = ImportSlot(exe, "HeapSize");
    if (!alloc || !free || !realloc || !size) return -2;
    if (!PointsAtSystem(alloc, "HeapAlloc", "RtlAllocateHeap") || !PointsAtSystem(free, "HeapFree", "RtlFreeHeap")
        || !PointsAtSystem(realloc, "HeapReAlloc", "RtlReAllocateHeap") || !PointsAtSystem(size, "HeapSize", "RtlSizeHeap")) return -3;

    MEMORYSTATUSEX memory = { sizeof memory };
    GlobalMemoryStatusEx(&memory);
    int lowRam = memory.ullTotalPhys > 0 && memory.ullTotalPhys <= 8ULL * 1024 * 1024 * 1024;

    if (CanLockMemory()) mi_option_set(mi_option_allow_large_os_pages, 1);
    mi_process_init();
    mi_option_set(mi_option_page_commit_on_demand, 1); // pages are committed as they are used: no gigabytes per thread up front
    mi_option_set(mi_option_purge_delay, lowRam ? 10 : 200);
    mi_option_set(mi_option_show_errors, 0);
    mi_option_set(mi_option_show_stats, 0);
    mi_option_set(mi_option_verbose, 0);
    mi_option_set(mi_option_destroy_on_exit, 0);
    g_crtHeap = GetProcessHeap();

    // ntdll's three first, then the game's four: from then on every free of a mimalloc block reaches mimalloc.
    MH_STATUS status = MH_Initialize();
    if (status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED) return -4;
    PVOID rtlFree = (PVOID)GetProcAddress(ntdll, "RtlFreeHeap"), rtlRealloc = (PVOID)GetProcAddress(ntdll, "RtlReAllocateHeap"), rtlSize = (PVOID)GetProcAddress(ntdll, "RtlSizeHeap");
    if (!rtlFree || !rtlRealloc || !rtlSize || MH_CreateHook(rtlFree, RtlFree, (LPVOID*)&g_rtlFree) != MH_OK
        || MH_CreateHook(rtlRealloc, RtlRealloc, (LPVOID*)&g_rtlRealloc) != MH_OK || MH_CreateHook(rtlSize, RtlSize, (LPVOID*)&g_rtlSize) != MH_OK
        || MH_EnableHook(MH_ALL_HOOKS) != MH_OK) {
        MH_RemoveHook(rtlFree);
        MH_RemoveHook(rtlRealloc);
        MH_RemoveHook(rtlSize);
        return -4;
    }

    // Free, size and realloc first: each alone is safe with a heap that gives out no mimalloc block yet.
    void** slots[4] = { free, size, realloc, alloc };
    void* replacements[4] = { (void*)Free, (void*)Size, (void*)Realloc, (void*)Alloc };
    void** originals[4] = { (void**)&g_free, (void**)&g_size, (void**)&g_realloc, (void**)&g_alloc };
    void* saved[4];
    int done = 0;
    for (; done < 4; done++) {
        *originals[done] = *slots[done];
        if (!Point(slots[done], replacements[done], &saved[done])) break;
    }
    if (done < 4) {
        void* ignored;
        while (done-- > 0) Point(slots[done], saved[done], &ignored);
        return -5;
    }
    g_accept = 1;
    g_installed = 1;
    return 1;
}
