// The one hook primitive the perf engine uses: a MinHook inline hook that keeps the original for calls through.
#pragma once

#include "perf.h"
#include <MinHook.h> // vcpkg's, from bootstrap\vcpkg_installed

typedef struct Hook {
    void* target;
    void* original;
} Hook;

// Makes the hook but leaves it off: nothing in the game changes until hook_enable.
static inline int hook_create(Hook* h, void* target, void* detour) {
    h->target = target;
    h->original = NULL;
    return target != NULL && MH_CreateHook(target, detour, &h->original) == MH_OK;
}

static inline int hook_enable(Hook* h) {
    return h->original != NULL && MH_EnableHook(h->target) == MH_OK;
}

#define ORIGINAL(hook, type) ((type)(hook).original)
