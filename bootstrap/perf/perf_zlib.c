// The game's zlib 1.2.8, linked into hoi4.exe, replaced by zlib-ng. A stream the game sets up gets a zlib-ng stream
// behind its state, and its other calls follow it there; a stream set up otherwise goes to the game's own function.
// C, because the game compresses on its own threads.
#include <windows.h>
#include <stdlib.h>
#include <string.h>
#include <zlib-ng.h>
#include <MinHook.h>

// The game's z_stream, 0x58 bytes: unsigned long is 32 bits on Windows.
struct Legacy {
    const unsigned char* next_in;
    unsigned int avail_in, total_in;
    unsigned char* next_out;
    unsigned int avail_out, total_out;
    const char* msg;
    void* state, *zalloc, *zfree, *opaque;
    int data_type;
    unsigned int adler, reserved, pad;
};

// What the state of a bridged stream points at: two marks, which way it goes, and the zlib-ng stream.
struct Bridged {
    unsigned long long mark1, mark2;
    unsigned char deflating, pad[7];
    zng_stream zng;
};
static const unsigned long long Mark1 = 0x5A4E474252494447ULL, Mark2 = 0xA5B1B8BDADB6BB88ULL;

static int g_levelCap; // the most the game may ask for; 0: anything

static int (*g_deflateInit2)(struct Legacy*, int, int, int, int, int, const char*, int);
static int (*g_deflate)(struct Legacy*, int);
static int (*g_deflateEnd)(struct Legacy*);
static int (*g_deflateReset)(struct Legacy*);
static int (*g_inflateInit2)(struct Legacy*, int, const char*, int);
static int (*g_inflateInit)(struct Legacy*, const char*, int);
static int (*g_inflate)(struct Legacy*, int);
static int (*g_inflateEnd)(struct Legacy*);
static int (*g_inflateReset)(struct Legacy*);

static struct Bridged* Bridged(struct Legacy* stream, unsigned char deflating) {
    if (!stream || !stream->state) return NULL;
    unsigned long long address = (unsigned long long)stream->state;
    if (address < 0x10000 || (address & 7)) return NULL; // too low to be a block, or not one a stream state sits in
    struct Bridged* bridged = stream->state;
    return bridged->mark1 == Mark1 && bridged->mark2 == Mark2 && bridged->deflating == deflating ? bridged : NULL;
}

static void Take(struct Legacy* from, zng_stream* to) {
    to->next_in = from->next_in;
    to->avail_in = from->avail_in;
    to->next_out = from->next_out;
    to->avail_out = from->avail_out;
}

static void Give(zng_stream* from, struct Legacy* to) {
    to->next_in = from->next_in;
    to->avail_in = (unsigned int)from->avail_in;
    to->total_in = (unsigned int)from->total_in;
    to->next_out = from->next_out;
    to->avail_out = (unsigned int)from->avail_out;
    to->total_out = (unsigned int)from->total_out;
    to->msg = from->msg;
    to->data_type = from->data_type;
    to->adler = from->adler;
}

static int VersionError(const char* version, int streamSize) {
    return !version || version[0] != '1' || streamSize != sizeof(struct Legacy);
}

// A new stream: the zlib-ng one is set up first; its result (if not OK) is the game's.
static int Begin(struct Legacy* stream, struct Bridged* bridged, int result) {
    if (result != Z_OK) { stream->state = NULL; free(bridged); return result; }
    stream->state = bridged;
    stream->msg = bridged->zng.msg;
    stream->total_in = 0;
    stream->total_out = 0;
    stream->data_type = bridged->zng.data_type;
    stream->adler = bridged->zng.adler;
    return Z_OK;
}

static int DeflateInit2(struct Legacy* stream, int level, int method, int windowBits, int memLevel, int strategy, const char* version, int streamSize) {
    if (VersionError(version, streamSize)) return Z_VERSION_ERROR;
    if (!stream) return Z_STREAM_ERROR;
    if (g_levelCap > 0 && level > g_levelCap) level = g_levelCap;
    struct Bridged* bridged = calloc(1, sizeof *bridged);
    if (!bridged) return Z_MEM_ERROR;
    bridged->deflating = 1;
    return Begin(stream, bridged, zng_deflateInit2(&bridged->zng, level, method, windowBits, memLevel, strategy));
}

static int Deflate(struct Legacy* stream, int flush) {
    struct Bridged* bridged = Bridged(stream, 1);
    if (!bridged) return g_deflate ? g_deflate(stream, flush) : Z_STREAM_ERROR;
    Take(stream, &bridged->zng);
    int result = zng_deflate(&bridged->zng, flush);
    Give(&bridged->zng, stream);
    return result;
}

static int DeflateEnd(struct Legacy* stream) {
    struct Bridged* bridged = Bridged(stream, 1);
    if (!bridged) return g_deflateEnd ? g_deflateEnd(stream) : Z_STREAM_ERROR;
    int result = zng_deflateEnd(&bridged->zng);
    stream->msg = bridged->zng.msg;
    stream->state = NULL;
    free(bridged);
    return result;
}

static int DeflateReset(struct Legacy* stream) {
    struct Bridged* bridged = Bridged(stream, 1);
    if (!bridged) return g_deflateReset ? g_deflateReset(stream) : Z_STREAM_ERROR;
    Take(stream, &bridged->zng);
    int result = zng_deflateReset(&bridged->zng);
    Give(&bridged->zng, stream);
    return result;
}

static int InflateInit2(struct Legacy* stream, int windowBits, const char* version, int streamSize) {
    if (VersionError(version, streamSize)) return Z_VERSION_ERROR;
    if (!stream) return Z_STREAM_ERROR;
    struct Bridged* bridged = calloc(1, sizeof *bridged);
    if (!bridged) return Z_MEM_ERROR;
    return Begin(stream, bridged, zng_inflateInit2(&bridged->zng, windowBits));
}

static int InflateInit(struct Legacy* stream, const char* version, int streamSize) {
    return InflateInit2(stream, 15, version, streamSize);
}

static int Inflate(struct Legacy* stream, int flush) {
    struct Bridged* bridged = Bridged(stream, 0);
    if (!bridged) return g_inflate ? g_inflate(stream, flush) : Z_STREAM_ERROR;
    Take(stream, &bridged->zng);
    int result = zng_inflate(&bridged->zng, flush);
    Give(&bridged->zng, stream);
    return result;
}

static int InflateEnd(struct Legacy* stream) {
    struct Bridged* bridged = Bridged(stream, 0);
    if (!bridged) return g_inflateEnd ? g_inflateEnd(stream) : Z_STREAM_ERROR;
    int result = zng_inflateEnd(&bridged->zng);
    stream->msg = bridged->zng.msg;
    stream->state = NULL;
    free(bridged);
    return result;
}

static int InflateReset(struct Legacy* stream) {
    struct Bridged* bridged = Bridged(stream, 0);
    if (!bridged) return g_inflateReset ? g_inflateReset(stream) : Z_STREAM_ERROR;
    Take(stream, &bridged->zng);
    int result = zng_inflateReset(&bridged->zng);
    Give(&bridged->zng, stream);
    return result;
}

static uint32_t Crc32(uint32_t crc, const uint8_t* buffer, uint32_t length) { return zng_crc32(crc, buffer, length); }
static uint32_t Adler32(uint32_t adler, const uint8_t* buffer, uint32_t length) { return zng_adler32(adler, buffer, length); }

// A function replaced outright (nothing of the old one is ever called again): a jump to the new one over its
// first 12 bytes, wherever the old instructions end, since none of them runs again.
static int Replace(void* target, void* replacement) {
    BYTE jump[12] = { 0x48, 0xB8 }; // mov rax, replacement; jmp rax
    memcpy(jump + 2, &replacement, 8);
    jump[10] = 0xFF, jump[11] = 0xE0;
    DWORD old;
    if (!VirtualProtect(target, sizeof jump, PAGE_EXECUTE_READWRITE, &old)) return 0;
    memcpy(target, jump, sizeof jump);
    VirtualProtect(target, sizeof jump, old, &old);
    FlushInstructionCache(GetCurrentProcess(), target, sizeof jump);
    return 1;
}

static int Hook(void* target, void* detour, void** original) {
    return target && MH_CreateHook(target, detour, original) == MH_OK;
}

// Hooks the game's zlib functions, each at the address given (0 for one the game does not have), in this order:
// deflateInit2_, deflate, deflateEnd, deflateReset, inflateInit2_, inflateInit_, inflate, inflateEnd, inflateReset,
// crc32, adler32. The ones that follow a stream go in before the ones that set one up. Returns how many went in.
__declspec(dllexport) int hm_zlib_install(const unsigned long long* game, int levelCap) {
    g_levelCap = levelCap;
    MH_STATUS status = MH_Initialize();
    if (status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED) return 0;
    int count = 0;
    void* addresses[11];
    for (int i = 0; i < 11; i++) addresses[i] = (void*)(uintptr_t)game[i];

    // Deflation: deflate and deflateEnd both, or no stream is ever set up by zlib-ng.
    if (Hook(addresses[1], Deflate, (void**)&g_deflate)) count++;
    if (Hook(addresses[2], DeflateEnd, (void**)&g_deflateEnd)) count++;
    if (Hook(addresses[3], DeflateReset, (void**)&g_deflateReset)) count++;
    if (g_deflate && g_deflateEnd && Hook(addresses[0], DeflateInit2, (void**)&g_deflateInit2)) count++;

    // Inflation needs inflateReset too: an image with many IDATs resets its stream, and the game's own reset would
    // not know a bridged stream.
    if (Hook(addresses[6], Inflate, (void**)&g_inflate)) count++;
    if (Hook(addresses[7], InflateEnd, (void**)&g_inflateEnd)) count++;
    if (Hook(addresses[8], InflateReset, (void**)&g_inflateReset)) count++;
    if (g_inflate && g_inflateEnd && g_inflateReset) {
        if (Hook(addresses[4], InflateInit2, (void**)&g_inflateInit2)) count++;
        if (Hook(addresses[5], InflateInit, (void**)&g_inflateInit)) count++;
    }

    MH_EnableHook(MH_ALL_HOOKS);
    if (addresses[9] && Replace(addresses[9], Crc32)) count++;
    if (addresses[10] && Replace(addresses[10], Adler32)) count++;
    return count;
}
