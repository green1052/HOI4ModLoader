using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// While the game loads, its loading workers ask for the same shaders, and for textures that do not exist, again and
/// again. A shader asked for again is found in a table instead of loaded again, and a texture file known to be missing
/// is not searched for again. Both tables are let go of at the game's first hourly tick.
/// </summary>
internal static unsafe class StartupCaches
{
    internal readonly record struct Settings(bool ShaderDiskCache, bool ShaderLookupCache, bool TextureNegativeCache);

    [Function(CallingConventions.Microsoft)] internal delegate int ShaderFn(nint self, nint a2, nint a3, nint name, nint a5, nint a6, nint list);
    [Function(CallingConventions.Microsoft)] internal delegate nint TextureFn(nint outFile, nint path, byte logErrors);

    /// <summary>
    /// MSVC's std::string as the game passes it: up to 15 bytes of text inline, else a pointer to the text; then its
    /// length and its capacity.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    internal struct GameString
    {
        [FieldOffset(0)] internal nint Pointer;
        [FieldOffset(16)] internal nuint Length;
        [FieldOffset(24)] internal nuint Capacity;
    }

    internal const ulong FnvBasis = 14695981039346656037, FnvPrime = 1099511628211;
    private const int MaxDefines = 128, TextureShards = 64;

    private sealed record Shader(nint Self, byte[] Name, byte[][] Defines, int Index);
    private sealed class Shard { internal readonly Lock Gate = new(); internal readonly Dictionary<ulong, List<byte[]>> Paths = []; }

    private static Logger _log = null!;
    private static readonly Lock ShaderGate = new();
    private static readonly Dictionary<ulong, List<Shader>> Shaders = [];
    private static readonly Shard[] Missing = [.. Enumerable.Range(0, TextureShards).Select(_ => new Shard())];
    private static IHook<ShaderFn>? _shader;
    private static IHook<TextureFn>? _texture;
    private static delegate* unmanaged<nint, void> _destroy;
    private static bool _shaderActive, _textureActive;

    /// <summary>Installs each cache on its own: what fails is logged and off. The shader disk cache lives in HOI4ModLoader\cache.</summary>
    internal static void Install(Settings settings, Logger log)
    {
        _log = log;
        var on = new List<string>();
        if (settings.ShaderDiskCache)
            Part.Try(log, "compiled shaders on disk", () => { ShaderDiskCache.Install(Path.Combine(Loader.ModsDir, "cache", "hoi4_shader_cache"), log); on.Add("compiled shaders kept"); });
        if (settings.ShaderLookupCache)
            Part.Try(log, "the shader lookup", () => { _shader = Patches.Hook<ShaderFn>(Sig.Find(Signatures.GetOrLoadShader), GetShader); _shaderActive = true; on.Add("shader lookup"); });
        if (settings.TextureNegativeCache)
            Part.Try(log, "missing textures", () =>
            {
                var open = Sig.Find(Signatures.OpenTextureFile);
                var destroy = DestroyCall(open);
                if (destroy == 0) throw new InvalidOperationException("OpenTextureFile does not show how it destroys the path");
                _destroy = (delegate* unmanaged<nint, void>)destroy;
                _texture = Patches.Hook<TextureFn>(open, OpenTexture);
                _textureActive = true;
                on.Add("missing textures");
            });
        log.Info($"loading caches: {(on.Count > 0 ? string.Join(", ", on) : "nothing to do with these settings")}");
        // The first hourly tick ends the loading. One listener is told of the ticks, the frames': it stays, and this runs after it.
        var ticked = TaskThreads.HourlyTicked;
        TaskThreads.HourlyTicked = (started, ended) => { ticked?.Invoke(started, ended); Stop(); };
    }

    private static void Stop()
    {
        if (Volatile.Read(ref _shaderActive))
        {
            Volatile.Write(ref _shaderActive, false);
            lock (ShaderGate) Shaders.Clear();
        }
        if (Volatile.Read(ref _textureActive))
        {
            Volatile.Write(ref _textureActive, false);
            foreach (var shard in Missing) lock (shard.Gate) shard.Paths.Clear();
        }
    }

    // ---- the game's strings ----

    /// <summary>The string's text: false when its length is absurd (over 4096), or when it points nowhere and is not empty.</summary>
    internal static bool Text(GameString* s, out ReadOnlySpan<byte> text)
    {
        text = default;
        if (s->Length > 4096) return false;
        var p = s->Capacity > 15 ? (byte*)s->Pointer : (byte*)s;
        if (p == null && s->Length > 0) return false;
        text = new ReadOnlySpan<byte>(p, (int)s->Length);
        return true;
    }

    /// <summary>The C string at <paramref name="at"/>, up to its terminating zero.</summary>
    internal static ReadOnlySpan<byte> CString(byte* at)
    {
        var end = at;
        while (*end != 0) end++;
        return new ReadOnlySpan<byte>(at, (int)(end - at));
    }

    /// <summary>FNV-1a over <paramref name="bytes"/>, carried on from <paramref name="h"/>.</summary>
    internal static ulong Fnv(ulong h, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes) h = (h ^ b) * FnvPrime;
        return h;
    }

    // ---- the shader lookup ----

    /// <summary>A shader's key: its graphics object, its name and its defines as one number. 0 when a define cannot be read.</summary>
    internal static ulong ShaderKey(nint self, ReadOnlySpan<byte> name, GameString* defines, int count)
    {
        var h = Fnv(FnvBasis, new ReadOnlySpan<byte>(&self, sizeof(nint)));
        h = Fnv(h, name);
        h = (h ^ 0xFF) * FnvPrime;
        h = Fnv(h, new ReadOnlySpan<byte>(&count, sizeof(int)));
        for (var i = 0; i < count; i++)
        {
            if (!Text(defines + i, out var define)) return 0;
            h = (Fnv(h, define) ^ 0xFF) * FnvPrime;
        }
        return h != 0 ? h : 1;
    }

    /// <summary>Whether the table's <paramref name="shader"/> is the one asked for: same object, name and defines, in order.</summary>
    private static bool Same(Shader shader, nint self, ReadOnlySpan<byte> name, GameString* defines, int count)
    {
        if (shader.Self != self || shader.Defines.Length != count || !shader.Name.AsSpan().SequenceEqual(name)) return false;
        for (var i = 0; i < count; i++)
            if (!Text(defines + i, out var define) || !shader.Defines[i].AsSpan().SequenceEqual(define)) return false;
        return true;
    }

    // CGraphics::GetOrLoadShader holds one lock for the whole call, which every loading worker waits on: a shader asked
    // for again is answered from the table without taking it.
    private static int GetShader(nint self, nint a2, nint a3, nint name, nint a5, nint a6, nint list)
    {
        if (!Volatile.Read(ref _shaderActive) || self == 0 || name == 0 || list == 0) return _shader!.OriginalFunction(self, a2, a3, name, a5, a6, list);
        var strings = (GameString*)*(nint*)list; // the game's string array: its items, and their count at +0xC
        var count = *(int*)(list + 0xC);
        if (count < 0 || count > MaxDefines || count > 0 && strings == null) return _shader!.OriginalFunction(self, a2, a3, name, a5, a6, list);
        var shaderName = CString((byte*)name);
        var key = ShaderKey(self, shaderName, strings, count);
        if (key == 0) return _shader!.OriginalFunction(self, a2, a3, name, a5, a6, list);
        lock (ShaderGate)
        {
            if (Shaders.TryGetValue(key, out var bucket))
                foreach (var shader in bucket)
                    if (Same(shader, self, shaderName, strings, count)) return shader.Index;
        }
        var index = _shader!.OriginalFunction(self, a2, a3, name, a5, a6, list);
        // The game has its shader from here on: a failure can only lose the table's entry, and must not throw (the hook would load it again).
        if (index < 0 || !Volatile.Read(ref _shaderActive)) return index;
        try
        {
            var copy = new byte[count][];
            for (var i = 0; i < count; i++)
            {
                if (!Text(strings + i, out var define)) return index;
                copy[i] = define.ToArray();
            }
            var entry = new Shader(self, shaderName.ToArray(), copy, index);
            lock (ShaderGate)
            {
                if (!Volatile.Read(ref _shaderActive)) return index;
                if (!Shaders.TryGetValue(key, out var bucket)) Shaders[key] = [entry];
                else if (!bucket.Any(s => Same(s, self, entry.Name, strings, count))) bucket.Add(entry);
            }
        }
        catch (Exception e) { _log.Once("the shader lookup's table", e); }
        return index;
    }

    // ---- the missing textures ----

    /// <summary>
    /// The std::string destructor OpenTextureFile calls where it gives up: `mov [r14], r12; mov rcx, rdi; call`, in the
    /// last part of its code. The exe has two copies of the destructor, so the one it calls is read from the call.
    /// 0 when the code is not shaped like that.
    /// </summary>
    internal static nint DestroyCall(nint open)
    {
        var code = new ReadOnlySpan<byte>((void*)open, 0x5E0);
        ReadOnlySpan<byte> giveUp = [0x4D, 0x89, 0x26, 0x48, 0x8B, 0xCF, 0xE8];
        for (var i = 0x480; i + 14 <= code.Length; i++)
        {
            if (!code.Slice(i, giveUp.Length).SequenceEqual(giveUp) || code[i + 11] != 0x49 || code[i + 12] != 0x8B || code[i + 13] != 0xC6) continue;
            return open + i + 11 + MemoryMarshal.Read<int>(code[(i + 7)..]);
        }
        return 0;
    }

    /// <summary>
    /// The path as the table knows it: forward slashes and small letters. False when it is empty, too long for the
    /// table, or not plain ASCII text.
    /// </summary>
    internal static bool Normalize(ReadOnlySpan<byte> path, Span<byte> normalized, out int length)
    {
        length = 0;
        if (path.IsEmpty || path.Length >= normalized.Length) return false;
        foreach (var b in path)
        {
            if (b < 0x20 || b >= 0x80) return false;
            normalized[length++] = b == (byte)'\\' ? (byte)'/' : b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;
        }
        return true;
    }

    /// <summary>The table a missing texture path belongs to: 64 of them, so the loading workers rarely share one.</summary>
    internal static int ShardOf(ulong hash) => (int)((hash ^ (hash >> 16)) & (TextureShards - 1));

    // OpenTextureFile tries the path with each image extension, and gives up the same way every time for one that is not
    // there: a path known from before is answered that way at once, and the copy of the path is destroyed as it would be.
    private static nint OpenTexture(nint outFile, nint path, byte logErrors)
    {
        if (!Volatile.Read(ref _textureActive) || outFile == 0 || path == 0 || _destroy == null) return _texture!.OriginalFunction(outFile, path, logErrors);
        Span<byte> normalized = stackalloc byte[512];
        if (!Text((GameString*)path, out var raw) || !Normalize(raw, normalized, out var length)) return _texture!.OriginalFunction(outFile, path, logErrors);
        var key = normalized[..length];
        var hash = Fnv(FnvBasis, key);
        var shard = Missing[ShardOf(hash)];
        lock (shard.Gate)
        {
            if (shard.Paths.TryGetValue(hash, out var bucket))
                foreach (var missing in bucket)
                    if (missing.AsSpan().SequenceEqual(key))
                    {
                        *(nint*)outFile = 0;
                        _destroy(path);
                        return outFile;
                    }
        }
        var opened = _texture!.OriginalFunction(outFile, path, logErrors);
        // The game looked from here on: a failure can only lose the table's entry, and must not throw (the hook would look again).
        if (opened == 0 || *(nint*)opened != 0 || !Volatile.Read(ref _textureActive)) return opened;
        try
        {
            var copy = key.ToArray();
            lock (shard.Gate)
            {
                if (Volatile.Read(ref _textureActive))
                {
                    if (!shard.Paths.TryGetValue(hash, out var bucket)) shard.Paths[hash] = [copy];
                    else
                    {
                        var known = false;
                        foreach (var missing in bucket) known |= missing.AsSpan().SequenceEqual(key);
                        if (!known) bucket.Add(copy);
                    }
                }
            }
        }
        catch (Exception e) { _log.Once("the missing textures' table", e); }
        return opened;
    }
}
