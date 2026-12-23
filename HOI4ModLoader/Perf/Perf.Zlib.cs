using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HOI4ModLoader;

internal static unsafe partial class Perf
{
    /// <summary>
    /// Saves compressed and decompressed with zlib-ng: version.dll links it in statically and exports it, and each of the
    /// game's zlib streams gets a bridge that lends it to zlib-ng.
    /// </summary>
    internal static class Zlib
    {
        private const int WindowBits = 15; // zlib's MAX_WBITS, which zlib-ng's public header does not define
        private const int Ok = 0, StreamError = -2, MemError = -4;
        private const ulong BridgeMagic = 0x484F49345A4E4731; // "HOI4ZNG1"

        [Function(CallingConventions.Microsoft)] private delegate int DeflateFn(nint strm, int flush);
        [Function(CallingConventions.Microsoft)] private delegate int DeflateResetFn(nint strm);
        [Function(CallingConventions.Microsoft)] private delegate int DeflateEndFn(nint strm);
        [Function(CallingConventions.Microsoft)] private delegate int DeflateInit2Fn(nint strm, int level, int method, int windowBits, int memLevel, int strategy, nint version, int streamSize);
        [Function(CallingConventions.Microsoft)] private delegate int InflateFn(nint strm, int flush);
        [Function(CallingConventions.Microsoft)] private delegate int InflateResetFn(nint strm);
        [Function(CallingConventions.Microsoft)] private delegate int InflateEndFn(nint strm);
        [Function(CallingConventions.Microsoft)] private delegate int InflateInit2Fn(nint strm, int windowBits, nint version, int streamSize);
        [Function(CallingConventions.Microsoft)] private delegate int InflateInitFn(nint strm, nint version, int streamSize);

        /// <summary>The game's zlib 1.2.8 z_stream, 0x58 bytes: on Windows uLong is 32 bit, so are its totals.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ZStream
        {
            public byte* NextIn;
            public uint AvailIn, TotalIn;
            public byte* NextOut;
            public uint AvailOut, TotalOut;
            public nint Msg, State, Zalloc, Zfree, Opaque;
            public int DataType;
            public uint Adler, Reserved;
        }

        /// <summary>zlib-ng's zng_stream, 0x68 bytes: the same fields, with size_t totals and an int data_type further on.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ZngStream
        {
            public byte* NextIn;
            public uint AvailIn;
            public nuint TotalIn;
            public byte* NextOut;
            public uint AvailOut;
            public nuint TotalOut;
            public nint Msg, State, Zalloc, Zfree, Opaque;
            public int DataType;
            public uint Adler, Reserved;
        }

        /// <summary>What sits in the game's stream's state field: the zlib-ng stream that does the work.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Bridge { public ulong Magic; public ZStream* Owner; public int IsDeflate; public ZngStream Zng; }

        // zlib-ng's functions, and the trampolines of the game's: the game's own.
        private static nint _deflate, _deflateReset, _deflateEnd, _deflateInit2, _inflate, _inflateReset, _inflateEnd, _inflateInit2;
        private static nint _deflateOriginal, _deflateResetOriginal, _deflateEndOriginal, _deflateInit2Original,
            _inflateOriginal, _inflateResetOriginal, _inflateEndOriginal, _inflateInit2Original, _inflateInitOriginal;
        private static nint _deflateCrumb, _inflateCrumb;

        internal static PerfFeature Install(ref PerfState state)
        {
            var version = GetModuleHandleW("version.dll"); // ours: the one in the game's folder
            return Install(name => GetProcAddress(version, name), ref state);
        }

        /// <summary>Installs with zlib-ng's functions as <paramref name="resolve"/> names them (version.dll's exports).</summary>
        internal static PerfFeature Install(Func<string, nint> resolve, ref PerfState state)
        {
            if (sizeof(ZStream) != 0x58 || sizeof(ZngStream) != 0x68 || sizeof(Bridge) != 0x80)
                throw new InvalidOperationException("the zlib stream layouts are not what they were ported as");
            _deflateInit2 = resolve("zng_deflateInit2");
            _deflate = resolve("zng_deflate");
            _deflateReset = resolve("zng_deflateReset");
            _deflateEnd = resolve("zng_deflateEnd");
            _inflateInit2 = resolve("zng_inflateInit2");
            _inflate = resolve("zng_inflate");
            _inflateReset = resolve("zng_inflateReset");
            _inflateEnd = resolve("zng_inflateEnd");
            if (_deflate == 0 && _inflate == 0)
            {
                Log.Error("perf: zlib: version.dll has no zlib-ng exports; rebuild bootstrap\\");
                return 0;
            }
            // Either family goes in whole or not at all (half of zlib's calls on a stream would lose data), under its own
            // owner: a hook that fails takes its family's back alone.
            var owner = Patches.Owner;
            var deflate = NonZero(_deflate, _deflateReset, _deflateEnd, _deflateInit2);
            var inflate = NonZero(_inflate, _inflateReset, _inflateEnd, _inflateInit2);
            try
            {
                if (deflate)
                {
                    Patches.Owner = $"{owner}.Deflate";
                    try
                    {
                        _deflateCrumb = Crumb(state.z_deflate);
                        _deflateOriginal = Patches.HookPointer<DeflateFn>(state.z_deflate, (delegate* unmanaged<ZStream*, int, int>)&Deflate).OriginalFunctionAddress;
                        _deflateResetOriginal = Patches.HookPointer<DeflateResetFn>(state.z_deflate_reset, (delegate* unmanaged<ZStream*, int>)&DeflateReset).OriginalFunctionAddress;
                        _deflateEndOriginal = Patches.HookPointer<DeflateEndFn>(state.z_deflate_end, (delegate* unmanaged<ZStream*, int>)&DeflateEnd).OriginalFunctionAddress;
                        _deflateInit2Original = Patches.HookPointer<DeflateInit2Fn>(state.z_deflate_init2, (delegate* unmanaged<ZStream*, int, int, int, int, int, byte*, int, int>)&DeflateInit2).OriginalFunctionAddress;
                    }
                    catch (Exception e)
                    {
                        deflate = false;
                        Patches.Revert(Patches.Owner);
                        Log.Error($"perf: zlib: deflate: {e.Message}");
                    }
                }
                if (inflate)
                {
                    Patches.Owner = $"{owner}.Inflate";
                    try
                    {
                        _inflateCrumb = Crumb(state.z_inflate);
                        _inflateOriginal = Patches.HookPointer<InflateFn>(state.z_inflate, (delegate* unmanaged<ZStream*, int, int>)&Inflate).OriginalFunctionAddress;
                        _inflateResetOriginal = Patches.HookPointer<InflateResetFn>(state.z_inflate_reset, (delegate* unmanaged<ZStream*, int>)&InflateReset).OriginalFunctionAddress;
                        _inflateEndOriginal = Patches.HookPointer<InflateEndFn>(state.z_inflate_end, (delegate* unmanaged<ZStream*, int>)&InflateEnd).OriginalFunctionAddress;
                        _inflateInit2Original = Patches.HookPointer<InflateInit2Fn>(state.z_inflate_init2, (delegate* unmanaged<ZStream*, int, byte*, int, int>)&InflateInit2).OriginalFunctionAddress;
                        _inflateInitOriginal = Patches.HookPointer<InflateInitFn>(state.z_inflate_init, (delegate* unmanaged<ZStream*, byte*, int, int>)&InflateInit).OriginalFunctionAddress;
                    }
                    catch (Exception e)
                    {
                        inflate = false;
                        Patches.Revert(Patches.Owner);
                        Log.Error($"perf: zlib: inflate: {e.Message}");
                    }
                }
            }
            finally { Patches.Owner = owner; }
            if (!(deflate || inflate)) return 0;
            Log.Info($"perf: compression through zlib-ng: deflate {On(deflate)}, inflate {On(inflate)}");
            return PerfFeature.Zlib;

            static bool NonZero(params nint[] functions) => functions.All(function => function != 0);
            static string On(bool on) => on ? "on" : "off";
        }

        // ---- the bridge ----

        /// <summary>The stream's bridge when it is one of ours of this kind; anything else in the state field belongs to the game's zlib.</summary>
        private static Bridge* BridgeOf(ZStream* strm, bool deflate)
        {
            if (strm == null || strm->State == 0) return null;
            var bridge = (Bridge*)strm->State;
            return bridge->Magic == BridgeMagic && bridge->Owner == strm && bridge->IsDeflate == (deflate ? 1 : 0) ? bridge : null;
        }

        /// <summary>A bridge for <paramref name="strm"/>, with zlib-ng's stream seeded from what the game set.</summary>
        private static Bridge* BridgeNew(ZStream* strm, bool deflate)
        {
            var bridge = (Bridge*)NativeMemory.AllocZeroed(1, (nuint)sizeof(Bridge));
            bridge->Magic = BridgeMagic;
            bridge->Owner = strm;
            bridge->IsDeflate = deflate ? 1 : 0;
            bridge->Zng.NextIn = strm->NextIn;
            bridge->Zng.AvailIn = strm->AvailIn;
            return bridge;
        }

        /// <summary>How an init went: the bridge stays in the stream only when all went well.</summary>
        private static int InitDone(ZStream* strm, Bridge* bridge, int result)
        {
            if (result != Ok)
            {
                strm->Msg = bridge->Zng.Msg;
                strm->State = 0;
                NativeMemory.Free(bridge);
                return result;
            }
            strm->State = (nint)bridge;
            SyncTotals(bridge);
            return Ok;
        }

        /// <summary>The game's own checks on a stream it is asked to initialize.</summary>
        private static bool InitOk(ZStream* strm, byte* version, int streamSize) =>
            strm != null && version != null && *version == (byte)'1' && streamSize == sizeof(ZStream);

        /// <summary>The buffers the game hands over.</summary>
        private static void SyncIn(Bridge* bridge)
        {
            var s = bridge->Owner;
            bridge->Zng.NextIn = s->NextIn;
            bridge->Zng.AvailIn = s->AvailIn;
            bridge->Zng.NextOut = s->NextOut;
            bridge->Zng.AvailOut = s->AvailOut;
        }

        private static void SyncTotals(Bridge* bridge)
        {
            var s = bridge->Owner;
            s->TotalIn = (uint)bridge->Zng.TotalIn;
            s->TotalOut = (uint)bridge->Zng.TotalOut;
            s->Msg = bridge->Zng.Msg;
            s->DataType = bridge->Zng.DataType;
            s->Adler = bridge->Zng.Adler;
        }

        /// <summary>What zlib-ng made of them since: the buffers, then the totals (32 bit in the game's stream).</summary>
        private static void SyncOut(Bridge* bridge)
        {
            var s = bridge->Owner;
            s->NextIn = bridge->Zng.NextIn;
            s->AvailIn = bridge->Zng.AvailIn;
            s->NextOut = bridge->Zng.NextOut;
            s->AvailOut = bridge->Zng.AvailOut;
            SyncTotals(bridge);
        }

        // ---- the hooks: __cdecl, like the CRT's zlib ----

        [UnmanagedCallersOnly]
        private static int DeflateInit2(ZStream* strm, int level, int method, int windowBits, int memLevel, int strategy, byte* version, int streamSize)
        {
            var original = (delegate* unmanaged<ZStream*, int, int, int, int, int, byte*, int, int>)_deflateInit2Original;
            if (!InitOk(strm, version, streamSize)) return original(strm, level, method, windowBits, memLevel, strategy, version, streamSize);
            Bridge* bridge;
            try { bridge = BridgeNew(strm, true); }
            catch (Exception e) { Log.Once("perf: deflateInit2_", e); return MemError; }
            return InitDone(strm, bridge, ((delegate* unmanaged<ZngStream*, int, int, int, int, int, int>)_deflateInit2)(&bridge->Zng, level, method, windowBits, memLevel, strategy));
        }

        [UnmanagedCallersOnly]
        private static int Deflate(ZStream* strm, int flush)
        {
            var original = (delegate* unmanaged<ZStream*, int, int>)_deflateOriginal;
            var crumb = Breadcrumb.Enter(_deflateCrumb);
            try
            {
                var bridge = BridgeOf(strm, true);
                if (bridge == null) return original(strm, flush);
                SyncIn(bridge);
                var result = ((delegate* unmanaged<ZngStream*, int, int>)_deflate)(&bridge->Zng, flush);
                SyncOut(bridge);
                return result;
            }
            catch (Exception e) { Log.Once("perf: deflate", e); return StreamError; }
            finally { Breadcrumb.Leave(crumb); }
        }

        // A reset leaves the buffers alone, as the game's zlib does: what the game set since is still what it wants read.
        [UnmanagedCallersOnly]
        private static int DeflateReset(ZStream* strm)
        {
            var original = (delegate* unmanaged<ZStream*, int>)_deflateResetOriginal;
            var bridge = BridgeOf(strm, true);
            if (bridge == null) return original(strm);
            var result = ((delegate* unmanaged<ZngStream*, int>)_deflateReset)(&bridge->Zng);
            if (result == Ok) SyncTotals(bridge);
            return result;
        }

        [UnmanagedCallersOnly]
        private static int DeflateEnd(ZStream* strm)
        {
            var original = (delegate* unmanaged<ZStream*, int>)_deflateEndOriginal;
            var bridge = BridgeOf(strm, true);
            if (bridge == null) return original(strm);
            var result = ((delegate* unmanaged<ZngStream*, int>)_deflateEnd)(&bridge->Zng);
            strm->State = 0;
            strm->Msg = bridge->Zng.Msg;
            NativeMemory.Free(bridge);
            return result;
        }

        [UnmanagedCallersOnly]
        private static int InflateInit2(ZStream* strm, int windowBits, byte* version, int streamSize)
        {
            var original = (delegate* unmanaged<ZStream*, int, byte*, int, int>)_inflateInit2Original;
            if (!InitOk(strm, version, streamSize)) return original(strm, windowBits, version, streamSize);
            Bridge* bridge;
            try { bridge = BridgeNew(strm, false); }
            catch (Exception e) { Log.Once("perf: inflateInit2_", e); return MemError; }
            return InitDone(strm, bridge, ((delegate* unmanaged<ZngStream*, int, int>)_inflateInit2)(&bridge->Zng, windowBits));
        }

        [UnmanagedCallersOnly]
        private static int InflateInit(ZStream* strm, byte* version, int streamSize)
        {
            var original = (delegate* unmanaged<ZStream*, byte*, int, int>)_inflateInitOriginal;
            if (!InitOk(strm, version, streamSize)) return original(strm, version, streamSize);
            Bridge* bridge;
            try { bridge = BridgeNew(strm, false); }
            catch (Exception e) { Log.Once("perf: inflateInit_", e); return MemError; }
            return InitDone(strm, bridge, ((delegate* unmanaged<ZngStream*, int, int>)_inflateInit2)(&bridge->Zng, WindowBits));
        }

        [UnmanagedCallersOnly]
        private static int Inflate(ZStream* strm, int flush)
        {
            var original = (delegate* unmanaged<ZStream*, int, int>)_inflateOriginal;
            var crumb = Breadcrumb.Enter(_inflateCrumb);
            try
            {
                var bridge = BridgeOf(strm, false);
                if (bridge == null) return original(strm, flush);
                SyncIn(bridge);
                var result = ((delegate* unmanaged<ZngStream*, int, int>)_inflate)(&bridge->Zng, flush);
                SyncOut(bridge);
                return result;
            }
            catch (Exception e) { Log.Once("perf: inflate", e); return StreamError; }
            finally { Breadcrumb.Leave(crumb); }
        }

        [UnmanagedCallersOnly]
        private static int InflateReset(ZStream* strm)
        {
            var original = (delegate* unmanaged<ZStream*, int>)_inflateResetOriginal;
            var bridge = BridgeOf(strm, false);
            if (bridge == null) return original(strm);
            var result = ((delegate* unmanaged<ZngStream*, int>)_inflateReset)(&bridge->Zng);
            if (result == Ok) SyncTotals(bridge);
            return result;
        }

        [UnmanagedCallersOnly]
        private static int InflateEnd(ZStream* strm)
        {
            var original = (delegate* unmanaged<ZStream*, int>)_inflateEndOriginal;
            var bridge = BridgeOf(strm, false);
            if (bridge == null) return original(strm);
            var result = ((delegate* unmanaged<ZngStream*, int>)_inflateEnd)(&bridge->Zng);
            strm->State = 0;
            strm->Msg = bridge->Zng.Msg;
            NativeMemory.Free(bridge);
            return result;
        }
    }
}
