using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace HOI4ModLoader;

internal static unsafe partial class Perf
{
    /// <summary>
    /// The leaf lookups of the simulation: square roots from a table of the game's own answers, a modifier's value by a
    /// branchless search and a variable by a SIMD hash map probe. Both lookups compare with the game's own answers for their
    /// first 65536 calls, and one that ever differs switches off for good.
    /// </summary>
    internal static partial class Leaf
    {
        private const int SqrtTableSize = 65536, Checks = 65536, MaxEntries = 1 << 20, MaxBuckets = 1 << 24;
        private const int Fault = 0, NoAnswer = 1, Answered = 2; // what an answer came to: it faulted, it had no answer, it answered

        [Function(CallingConventions.Microsoft)] private delegate long* SqrtIntFn(nint @out, int value);
        [Function(CallingConventions.Microsoft)] private delegate long* ModifierGetValueFn(nint self, nint @out, uint id);
        [Function(CallingConventions.Microsoft)] private delegate nint VarMapFindFn(nint map, nint key);

        /// <summary>A modifier's value in CModifier's sorted array: the id stands for a definition the game keeps apart.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct ModifierEntry { public uint Id, Pad; public long Value; }

        /// <summary>The key a variable is looked up by: the text and its length.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct StringView { public byte* Data; public nint Length; }

        /// <summary>The game's string in a bucket (MSVC's std::string): above 15 characters the text is at the pointer.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 0x20)]
        private struct Hoi4String
        {
            [FieldOffset(0)] public nint Pointer;
            [FieldOffset(0x10)] public nint Length;
            [FieldOffset(0x18)] public nint Capacity;
        }

        /// <summary>A bucket of the game's string hash map, Robin Hood by probe length: psl is how far from its hash's slot the key sits (0: empty).</summary>
        [StructLayout(LayoutKind.Explicit, Size = 0x30)]
        private struct VarBucket
        {
            [FieldOffset(4)] public byte Psl;
            [FieldOffset(8)] public Hoi4String Key;
            [FieldOffset(0x28)] public nint Value;
        }

        private const int MapBuckets = 0x20, MapMask = 0x2C, MapMaxPsl = 0x30; // CVariableMap: the buckets, the slot mask, the longest probe

        private static long* _sqrtTable;
        private static nint _sqrtOriginal, _modifierOriginal, _varmapOriginal, _sqrtCrumb, _modifierCrumb, _varmapCrumb;
        private static long _modifierChecks = Checks, _varmapChecks = Checks;
        private static int _modifierBad, _varmapBad;

        internal static PerfFeature Install(ref PerfState state)
        {
            if (!(state.MathTable || state.SimdLookups)) return 0;
            if (!SelfTest())
            {
                Log.Info("perf: the leaf lookups failed their self-test, off");
                return 0;
            }
            var bits = (PerfFeature)0;
            var what = "";
            if (state.MathTable)
            {
                var table = (long*)NativeMemory.AllocZeroed(SqrtTableSize, (nuint)sizeof(long));
                _sqrtCrumb = Crumb(state.sqrt_int);
                _sqrtOriginal = Patches.HookPointer<SqrtIntFn>(state.sqrt_int, (delegate* unmanaged<long*, int, long*>)&SqrtInt).OriginalFunctionAddress;
                _sqrtTable = table; // from here on the detour answers through it
                var original = (delegate* unmanaged<long*, int, long*>)_sqrtOriginal;
                for (var i = 0; i < SqrtTableSize; i++) original(table + i, i); // the game's own answers for 0..65535
                bits |= PerfFeature.Sqrt;
                what += " square root table";
            }
            if (state.SimdLookups && state.modifier_defs_ptr_addr != 0 && state.modifier_stride > 0 && state.modifier_dlc_mask_offset != 0 && state.modifier_flags_offset != 0)
            {
                _modifierCrumb = Crumb(state.modifier_get_value);
                _modifierOriginal = Patches.HookPointer<ModifierGetValueFn>(state.modifier_get_value, (delegate* unmanaged<nint, long*, uint, long*>)&ModifierGetValue).OriginalFunctionAddress;
                Volatile.Write(ref _modifierChecks, Checks);
                Volatile.Write(ref _modifierBad, 0);
                bits |= PerfFeature.Simd;
                what += " modifier lookup";
            }
            if (state.SimdLookups)
            {
                _varmapCrumb = Crumb(state.var_map_find);
                _varmapOriginal = Patches.HookPointer<VarMapFindFn>(state.var_map_find, (delegate* unmanaged<nint, StringView*, nint>)&VarMapFind).OriginalFunctionAddress;
                Volatile.Write(ref _varmapChecks, Checks);
                Volatile.Write(ref _varmapBad, 0);
                bits |= PerfFeature.Simd;
                what += " variable lookup";
            }
            if (bits != 0) Log.Info($"perf: leaf lookups:{what}");
            return bits;
        }

        // ---- square roots ----

        [UnmanagedCallersOnly]
        private static long* SqrtInt(long* @out, int value)
        {
            var crumb = Breadcrumb.Enter(_sqrtCrumb);
            try
            {
                var table = _sqrtTable;
                if (table != null && (uint)value < SqrtTableSize)
                {
                    *@out = table[value];
                    return @out;
                }
                return ((delegate* unmanaged<long*, int, long*>)_sqrtOriginal)(@out, value);
            }
            finally { Breadcrumb.Leave(crumb); }
        }

        // ---- modifiers ----

        /// <summary>The entry with this id in the sorted array, or null: a scan while the array is short, a branchless lower bound after.</summary>
        internal static ModifierEntry* FindEntry(ModifierEntry* entries, int count, uint id)
        {
            if (entries == null || count <= 0 || id < entries[0].Id || id > entries[count - 1].Id) return null;
            if (count <= 4)
            {
                for (var i = 0; i < count; i++)
                    if (entries[i].Id == id) return entries + i;
                return null;
            }
            var @base = entries;
            var len = count;
            while (len > 1)
            {
                var half = len >> 1;
                if (@base[half].Id < id) @base += half;
                len -= half;
            }
            if (@base->Id < id) @base++;
            return @base < entries + count && @base->Id == id ? @base : null;
        }

        /// <summary>
        /// The game's answer for a modifier from its array and definition: Answered with *out written, NoAnswer when only
        /// the game can say, Fault when the memory to answer from cannot be read (asked only while <paramref name="checking"/>).
        /// </summary>
        private static int ModifierAnswer(nint self, uint id, long* @out, bool checking)
        {
            if (self == 0) return NoAnswer;
            var data = *(ModifierEntry**)self;
            var size = *(int*)(self + 0xC);
            if (checking && size > 0 && (size > MaxEntries || !Readable((nint)data, (nuint)size * 16))) return Fault;
            // The entry first, as the game's own code looks it up: a missing one is 0, and only a found id indexes its definition safely.
            var entry = size > 0 ? FindEntry(data, size, id) : null;
            if (entry == null)
            {
                *@out = 0;
                return Answered;
            }
            var definitions = *(nint*)State.modifier_defs_ptr_addr;
            if (definitions == 0) return NoAnswer;
            var definition = definitions + (nint)id * State.modifier_stride;
            if (checking && !Readable(definition, (nuint)State.modifier_stride)) return Fault;
            if (*(uint*)(definition + State.modifier_dlc_mask_offset) != 0) return NoAnswer; // owned by a DLC
            var value = entry->Value;
            if ((*(uint*)(definition + State.modifier_flags_offset) & 0x10) != 0) // kept inside a range
                value = value < 0 ? 0 : value > 100000 ? 100000 : value;
            *@out = value;
            return Answered;
        }

        [UnmanagedCallersOnly]
        private static long* ModifierGetValue(nint self, long* @out, uint id)
        {
            var original = (delegate* unmanaged<nint, long*, uint, long*>)_modifierOriginal;
            var crumb = Breadcrumb.Enter(_modifierCrumb);
            try
            {
                if (Volatile.Read(ref _modifierBad) != 0 || @out == null) return original(self, @out, id);
                if (Volatile.Read(ref _modifierChecks) <= 0)
                    return ModifierAnswer(self, id, @out, false) == Answered ? @out : original(self, @out, id);
                // The first 65536 answered calls ask the game too, and compare.
                var result = original(self, @out, id);
                var fast = 0L;
                var probed = ModifierAnswer(self, id, &fast, true);
                Note(ref _modifierChecks, ref _modifierBad, probed, probed == Answered && (result != @out || *@out != fast), "modifier");
                return result;
            }
            catch (Exception e) { Log.Once("perf: modifier lookup", e); return original(self, @out, id); }
            finally { Breadcrumb.Leave(crumb); }
        }

        // ---- variables ----

        /// <summary>'A'..'Z' have another case; every other byte is its own.</summary>
        private static byte Fold(byte c) => (byte)(c - 'A') <= 'Z' - 'A' ? (byte)(c + 0x20) : c;

        /// <summary>The map's hash: FNV-1a over the folded bytes.</summary>
        internal static uint FoldHash(ReadOnlySpan<byte> text)
        {
            fixed (byte* data = text) return FoldHash(data, (nuint)text.Length);
        }

        private static uint FoldHash(byte* data, nuint length)
        {
            var hash = 0x811c9dc5u;
            for (var i = 0u; i < length; i++) hash = (hash ^ Fold(data[i])) * 0x01000193u;
            return hash;
        }

        // The bytes 'A'..'Z' of the block, as an all-ones mask each: their distance from 'A' is at most 25.
        private static Vector128<byte> FoldBlock(Vector128<byte> block)
        {
            var fromA = Sse2.Subtract(block, Vector128.Create((byte)'A'));
            return Sse2.Xor(block, Sse2.And(Sse2.CompareEqual(Sse2.Min(fromA, Vector128.Create((byte)('Z' - 'A'))), fromA), Vector128.Create((byte)0x20)));
        }

        /// <summary>Whether the first 16 bytes of a and b fold to the same: 16 at a time.</summary>
        internal static bool SimdBlocksEqual(byte* a, byte* b) =>
            Sse2.MoveMask(Sse2.CompareEqual(FoldBlock(Sse2.LoadVector128(a)), FoldBlock(Sse2.LoadVector128(b)))) == 0xFFFF;

        /// <summary>The same, a byte at a time: for processors without SSE2, and the test's yardstick.</summary>
        internal static bool PlainBlocksEqual(byte* a, byte* b)
        {
            for (var i = 0; i < 16; i++)
                if (Fold(a[i]) != Fold(b[i])) return false;
            return true;
        }

        /// <summary>Whether a and b fold to the same bytes: 16 at a time, then the tail. Never reads past <paramref name="length"/>.</summary>
        internal static bool FoldedEqual(byte* a, byte* b, nuint length)
        {
            while (length >= 16)
            {
                if (!(Sse2.IsSupported ? SimdBlocksEqual(a, b) : PlainBlocksEqual(a, b))) return false;
                a += 16;
                b += 16;
                length -= 16;
            }
            for (; length != 0; length--, a++, b++)
                if (Fold(*a) != Fold(*b)) return false;
            return true;
        }

        private static bool PlainEqual(byte* a, byte* b, nuint length)
        {
            for (var i = 0u; i < length; i++)
                if (Fold(a[i]) != Fold(b[i])) return false;
            return true;
        }

        private static byte* Text(VarBucket* bucket) => bucket->Key.Capacity > 15 ? (byte*)bucket->Key.Pointer : (byte*)bucket + 8;

        /// <summary>
        /// The map's value for key as its table answers it: Answered (with a missing key's value 0), NoAnswer when only the
        /// game can say, Fault when the memory to answer from cannot be read (asked only while <paramref name="checking"/>).
        /// </summary>
        private static int VarMapAnswer(nint map, StringView* key, out nint value, bool checking)
        {
            value = 0;
            if (map == 0 || key == null || key->Length < 0 || (key->Length != 0 && key->Data == null)) return NoAnswer;
            var buckets = *(VarBucket**)(map + MapBuckets);
            var mask = *(int*)(map + MapMask);
            if (buckets == null || mask < 0) return NoAnswer;
            if (checking && mask > MaxBuckets) return Fault;
            var length = key->Length;
            var at = buckets + ((int)FoldHash(key->Data, (nuint)length) & mask);
            var end = buckets + (mask + *(byte*)(map + MapMaxPsl) + 1);
            var distance = 1;
            for (; ; )
            {
                // Each bucket as the probe reaches it, and no further: the game keeps no more than the probe needs.
                if (checking && !Readable((nint)at, (nuint)sizeof(VarBucket))) return Fault;
                if (at->Psl < distance) return Answered; // empty where this key's probe ends: nothing with this hash is in
                if (at->Key.Length == length)
                {
                    var text = Text(at);
                    if (checking && !Readable((nint)text, (nuint)length)) return Fault;
                    if (FoldedEqual(text, key->Data, (nuint)length))
                    {
                        if (at != end) value = at->Value;
                        return Answered;
                    }
                }
                at++;
                distance++;
            }
        }

        [UnmanagedCallersOnly]
        private static nint VarMapFind(nint map, StringView* key)
        {
            var original = (delegate* unmanaged<nint, StringView*, nint>)_varmapOriginal;
            var crumb = Breadcrumb.Enter(_varmapCrumb);
            try
            {
                if (Volatile.Read(ref _varmapBad) != 0 || map == 0 || key == null || (key->Length != 0 && key->Data == null)) return original(map, key);
                if (Volatile.Read(ref _varmapChecks) <= 0)
                    return VarMapAnswer(map, key, out var quick, false) == Answered ? quick : original(map, key);
                // The first 65536 answered calls ask the game too, and compare.
                var result = original(map, key);
                var probed = VarMapAnswer(map, key, out var fast, true);
                Note(ref _varmapChecks, ref _varmapBad, probed, probed == Answered && fast != result, "variable");
                return result;
            }
            catch (Exception e) { Log.Once("perf: variable lookup", e); return original(map, key); }
            finally { Breadcrumb.Leave(crumb); }
        }

        /// <summary>Counts one answered call of the differential check; a fault or a mismatch switches its fast path off for good, logged once either way.</summary>
        private static void Note(ref long checks, ref int bad, int probed, bool differs, string what)
        {
            if (probed == Answered && Interlocked.Decrement(ref checks) == 0) Log.Info($"perf: {what} lookups match the game");
            if ((probed == Fault || differs) && Interlocked.Exchange(ref bad, 1) == 0) Log.Error($"perf: {what} lookup mismatch, using the game's own");
        }

        /// <summary>
        /// Whether [at, at + length) is memory that can be read: committed, and neither guarded nor inaccessible.
        /// A wrong layout must switch the fast path off, not fault.
        /// </summary>
        private static bool Readable(nint at, nuint length)
        {
            const uint committed = 0x1000, guard = 0x100, noAccess = 0x01;
            for (nuint seen = 0; seen < length;)
            {
                if (VirtualQuery(at + (nint)seen, out var info, (nuint)sizeof(MemoryBasicInformation)) == 0) return false;
                if (info.State != committed || (info.Protect & (guard | noAccess)) != 0) return false;
                var end = info.BaseAddress + (nint)info.RegionSize;
                if (end <= at + (nint)seen) return false;
                seen = (nuint)(end - at);
            }
            return true;
        }

        /// <summary>The self-test: the search and the folded comparison against plain ones, the hash on known answers.</summary>
        internal static bool SelfTest()
        {
            var entries = new ModifierEntry[64];
            var a = new byte[80];
            var b = new byte[80];
            uint seed = 1;
            var equal = 0;
            var differ = 0;
            var ok = true;
            // FindEntry against a plain scan: every id in and around arrays of each length up to 64
            for (var count = 0; count <= 64; count++)
            {
                uint next = 0;
                for (var i = 0; i < count; i++)
                {
                    next += 1 + seed % 3; // gaps leave ids missing
                    seed = seed * 1664525 + 1013904223;
                    entries[i].Id = next;
                }
                fixed (ModifierEntry* first = entries)
                    for (var id = 0u; id <= next + 1; id++)
                    {
                        var plain = 0;
                        for (var i = 0; i < count; i++)
                            if (entries[i].Id == id) plain = i + 1;
                        ok &= (nint)FindEntry(first, count, id) == (plain != 0 ? (nint)(first + plain - 1) : 0);
                    }
            }
            // FoldedEqual against byte-by-byte folding over every length up to 80, all byte values
            fixed (byte* left = a, right = b)
            {
                for (var length = 0; length <= 80; length++)
                {
                    for (var i = 0; i < length; i++)
                    {
                        seed = seed * 1664525 + 1013904223;
                        a[i] = (byte)(seed >> 7);
                    }
                    Array.Copy(a, b, length);
                    ok &= Agrees(left, right, (nuint)length, ref equal, ref differ); // the same bytes
                    for (var i = 0; i < length; i++) b[i] = Fold(a[i]);
                    ok &= Agrees(left, right, (nuint)length, ref equal, ref differ) && FoldedEqual(left, right, (nuint)length); // the other case
                    if (length != 0) b[length / 2] ^= 1;
                    ok &= Agrees(left, right, (nuint)length, ref equal, ref differ); // one byte off
                    for (var i = 0; i < length; i++)
                    {
                        seed = seed * 1664525 + 1013904223;
                        b[i] = (byte)(seed >> 9);
                    }
                    ok &= Agrees(left, right, (nuint)length, ref equal, ref differ); // other bytes altogether
                }
            }
            ok &= equal != 0 && differ != 0;
            return ok && FoldHash("Hello"u8) == FoldHash("hELLO"u8) && FoldHash("Hello"u8) != FoldHash("Hellp"u8);
        }

        private static bool Agrees(byte* a, byte* b, nuint length, ref int equal, ref int differ)
        {
            var same = FoldedEqual(a, b, length);
            if (same) equal++;
            else differ++;
            return same == PlainEqual(a, b, length);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryBasicInformation
        {
            public nint BaseAddress, AllocationBase;
            public uint AllocationProtect;
            public ushort PartitionId;
            public nuint RegionSize;
            public uint State, Protect, Type;
        }

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [SuppressGCTransition]
        private static partial nuint VirtualQuery(nint address, out MemoryBasicInformation buffer, nuint length);
    }
}
