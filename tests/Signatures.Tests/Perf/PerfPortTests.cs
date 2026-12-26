using System.Numerics;
using System.Runtime.InteropServices;
using HOI4ModLoader;

namespace Signatures.Tests;

/// <summary>
/// The perf modules ported from C to C# (Perf.Caches.cs, Perf.Leaf.cs, Perf.Vfs.cs, Perf.Zlib.cs): their logic on known
/// answers, and their hooks end to end on hand-assembled x64 stand-ins for the game's functions.
/// </summary>
public unsafe partial class PerfTests
{
    // ---- stand-ins for the game's functions: hand-assembled x64 in memory of the test's own ----

    /// <summary>mov rax, counter; inc dword ptr [rax]; NOPs; ret. Counts its runs, and returns the counter's address.</summary>
    private static byte[] Counting(nint counter)
    {
        var code = new List<byte> { 0x48, 0xB8 };
        code.AddRange(BitConverter.GetBytes((ulong)counter));
        code.AddRange([0xFF, 0x00]);
        code.AddRange(Nops());
        return [.. code];
    }

    /// <summary>
    /// mov rax, seen; mov [rax], rcx [; mov [rax+8], edx]; mov rax, counter; inc dword ptr [rax]; NOPs; ret. Notes its first
    /// argument (with <paramref name="count"/>: the second too) and counts its runs, as a stand-in "original" the test reads back.
    /// </summary>
    private static byte[] Noting(nint seen, nint counter, bool count = false)
    {
        var code = new List<byte> { 0x48, 0xB8 };
        code.AddRange(BitConverter.GetBytes((ulong)seen));
        code.AddRange([0x48, 0x89, 0x08]);
        if (count) code.AddRange([0x89, 0x50, 0x08]);
        code.AddRange([0x48, 0xB8]);
        code.AddRange(BitConverter.GetBytes((ulong)counter));
        code.AddRange([0xFF, 0x00]);
        code.AddRange(Nops());
        return [.. code];
    }

    /// <summary>mov eax, value; NOPs; ret: a stand-in "original" that answers with <paramref name="value"/>.</summary>
    private static byte[] Answering(int value)
    {
        var code = new List<byte> { 0xB8 };
        code.AddRange(BitConverter.GetBytes(value));
        code.AddRange(Nops());
        return [.. code];
    }

    /// <summary>NOPs for a hook's jump to overwrite (14 bytes), then ret: nothing in rax is touched, so a stand-in's answer stays whole.</summary>
    private static byte[] Nops() => [.. Enumerable.Repeat((byte)0x90, 14), 0xC3];

    /// <summary>No-ops (mov eax, eax) for a hook's jump to overwrite, 14 bytes, then ret: for a stand-in whose answer does not matter.</summary>
    private static byte[] Padding()
    {
        var code = new List<byte>();
        for (var padding = 0; padding < 7; padding++) code.AddRange([0x89, 0xC0]);
        code.Add(0xC3);
        return [.. code];
    }

    /// <summary>call target, relative, as the next bytes of code assembled at <paramref name="from"/>.</summary>
    private static void Call(List<byte> code, nint from, nint target)
    {
        code.AddRange([0xE8]);
        code.AddRange(BitConverter.GetBytes((int)(target - (from + code.Count + 4))));
    }

    private static void Bytes(List<byte> code, params byte[] bytes) => code.AddRange(bytes);

    private static byte[] Imm64(ulong value) => BitConverter.GetBytes(value);

    /// <summary>Copies code to <paramref name="at"/>, each part after the last.</summary>
    private static void Put(nint at, params byte[][] parts)
    {
        foreach (var part in parts)
        {
            Marshal.Copy(part, 0, at, part.Length);
            at += part.Length;
        }
    }

    /// <summary>4096 bytes of memory the test's own, to assemble stand-ins in.</summary>
    private static nint ExecutablePage()
    {
        var page = VirtualAlloc(0, 4096, 0x3000, 0x40);
        Assert.NotEqual(0, page);
        return page;
    }

    private static nint[] Pointers(nint at, int count) => new ReadOnlySpan<nint>((void*)at, count).ToArray();

    private static string Text(ushort* at, int length) => new(MemoryMarshal.Cast<ushort, char>(new ReadOnlySpan<ushort>(at, length)));

    /// <summary>The key a variable is looked up by: the text and its length.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StringView { public byte* Data; public nint Length; }

    /// <summary>WIN32_FILE_ATTRIBUTE_DATA: a file's attributes, its three times and its size.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeData { public uint Attributes; public long Created, Accessed, Written; public uint SizeHigh, SizeLow; }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetLastError();

    [LibraryImport("kernel32.dll")]
    private static partial void SetLastError(uint error);

    // ---- Perf.Caches.cs: the read-phase caches ----

    /// <summary>
    /// The epoch cache: a value lives until its epoch changes; another key, another epoch or no table answers nothing;
    /// two keys of one slot evict one another. Caches's epochs begin and end nested, and in multiplayer none begins.
    /// </summary>
    [Fact]
    public void TheEpochCacheLivesInsideItsEpoch()
    {
        var table = (Perf.Caches.EpochEntry*)NativeMemory.AllocZeroed((nuint)Perf.Caches.CacheSize, (nuint)sizeof(Perf.Caches.EpochEntry));
        try
        {
            Assert.False(Perf.Caches.Lookup(table, 7, 11, 22, out var value));
            Perf.Caches.Store(table, 7, 11, 22, 7);
            Assert.True(Perf.Caches.Lookup(table, 7, 11, 22, out value));
            Assert.Equal(7, value);
            Assert.False(Perf.Caches.Lookup(table, 7, 11, 23, out _)); // another key
            Assert.False(Perf.Caches.Lookup(table, 8, 11, 22, out _)); // another epoch: a new pass forgets
            Assert.False(Perf.Caches.Lookup(table, 0, 11, 22, out _)); // no read phase
            Assert.False(Perf.Caches.Lookup(null, 7, 11, 22, out _)); // no table: the thread's first call could not make one...
            Perf.Caches.Store(null, 7, 1, 2, 3); // ...and so has nowhere to remember in

            // Caches's Mix64 against big integers, cut to 64 bits at each step
            static BigInteger Mix(BigInteger x)
            {
                var bits = (BigInteger.One << 64) - 1;
                x ^= x >> 30;
                x = (x * 0xbf58476d1ce4e5b9) & bits;
                x ^= x >> 27;
                x = (x * 0x94d049bb133111eb) & bits;
                return x ^ (x >> 31);
            }
            Assert.Equal(0UL, Perf.Caches.Mix64(0));
            foreach (var x in new ulong[] { 1, 2, 0x1234, 0xDEADBEEFDEADBEEF, ulong.MaxValue })
                Assert.Equal((ulong)Mix(x), Perf.Caches.Mix64(x));

            // A directly mapped table: two keys that hash to one slot evict one another
            var slot = Perf.Caches.Mix64(1) & (Perf.Caches.CacheSize - 1);
            ulong? mate = null;
            for (var candidate = 2uL; candidate < 100_000 && mate == null; candidate++)
                if ((Perf.Caches.Mix64(candidate) & (Perf.Caches.CacheSize - 1)) == slot) mate = candidate;
            Assert.NotNull(mate);
            Perf.Caches.Store(table, 7, 1, 0, 1);
            Perf.Caches.Store(table, 7, mate.Value, 0, 2);
            Assert.False(Perf.Caches.Lookup(table, 7, 1, 0, out _));
            Assert.True(Perf.Caches.Lookup(table, 7, mate.Value, 0, out value));
            Assert.Equal(2, value);

            // The epochs: begin returns what it replaces, so that end restores it
            var before = Perf.Caches.ActiveEpoch;
            var outer = Perf.Caches.EpochBegin();
            Assert.Equal(before, outer);
            var opened = Perf.Caches.ActiveEpoch;
            Assert.NotEqual(0UL, opened);
            var inner = Perf.Caches.EpochBegin(); // a pass inside a pass
            Assert.Equal(opened, inner);
            Assert.NotEqual(opened, Perf.Caches.ActiveEpoch);
            Perf.Caches.Store(table, Perf.Caches.ActiveEpoch, 5, 0, 3); // what the inner pass learned...
            Perf.Caches.EpochEnd(inner);
            Assert.Equal(opened, Perf.Caches.ActiveEpoch);
            Assert.False(Perf.Caches.Lookup(table, Perf.Caches.ActiveEpoch, 5, 0, out _)); // ...dies with it
            Perf.Caches.EpochEnd(outer);
            Assert.Equal(before, Perf.Caches.ActiveEpoch);
            Assert.True(Perf.Caches.SelfTest()); // what keeps the module from installing when it fails
        }
        finally { NativeMemory.Free((void*)table); }

        try
        {
            Perf.SetMultiplayer(true); // lockstep: no new epoch, the active one serves on
            var active = Perf.Caches.ActiveEpoch;
            Assert.Equal(active, Perf.Caches.EpochBegin());
            Assert.Equal(active, Perf.Caches.ActiveEpoch);
        }
        finally { Perf.SetMultiplayer(false); }
    }

    /// <summary>
    /// Caches's AdjacencyCheck and DecisionAvailable hooks on stand-ins, which a hooked "supply update"
    /// asks inside its pass: the second ask of each is answered from the cache, one that wants a reason or comes outside a
    /// pass is the game's own, and in multiplayer so is every one.
    /// </summary>
    [Fact]
    public void ReadOnlyChecksAnswerFromTheCacheInsideAPass()
    {
        var page = ExecutablePage();
        nint supply = page, adjacency = page + 128, decision = page + 256, ai = page + 384, aicore = page + 512;
        nint adjacencyRuns = page + 3000, decisionRuns = page + 3004;
        Patches.Owner = "Signatures.Tests";
        try
        {
            Put(adjacency, Counting(adjacencyRuns));
            Put(decision, Counting(decisionRuns));
            Put(ai, Padding());
            Put(aicore, Padding());

            // A "supply update" that asks the same adjacency check three times, the third wanting a reason, and the same decision twice
            var code = new List<byte>();
            Bytes(code, 0x48, 0x83, 0xEC, 0x28); // sub rsp, 28h
            Bytes(code, 0xC7, 0x44, 0x24, 0x20, 0x05, 0x00, 0x00, 0x00); // mov dword ptr [rsp+20h], 5: the country tag
            void Adjacency(bool reason)
            {
                Bytes(code, 0xB9, 0x11, 0x00, 0x00, 0x00, 0x48, 0x8D, 0x54, 0x24, 0x20); // mov ecx, 11h (a rule); lea rdx, [rsp+20h]
                if (reason) Bytes(code, 0x4C, 0x8D, 0x44, 0x24, 0x24); // lea r8, [rsp+24h]: a reason is wanted
                else Bytes(code, 0x45, 0x33, 0xC0); // xor r8d, r8d
                Call(code, supply, adjacency);
            }
            void Decision()
            {
                Bytes(code, 0xB9, 0x21, 0x00, 0x00, 0x00, 0x48, 0x8D, 0x54, 0x24, 0x20); // mov ecx, 21h (a decision); lea rdx, [rsp+20h]
                Call(code, supply, decision);
            }
            Adjacency(false); // a miss
            Adjacency(false); // answered from the cache
            Adjacency(true); // a reason is wanted: only the game can say
            Decision(); // a miss
            Decision(); // answered from the cache
            Bytes(code, 0x31, 0xC0, 0x48, 0x83, 0xC4, 0x28, 0xC3); // xor eax, eax; add rsp, 28h; ret
            Put(supply, [.. code]);

            var run = (delegate* unmanaged<ulong, ulong, ulong>)supply;
            run(0, 0);
            Assert.Equal((3, 2), (*(int*)adjacencyRuns, *(int*)decisionRuns)); // unhooked: every check is the stand-in's

            Perf.State = new PerfState
            {
                ReadonlyCache = true, ModTriggerCache = true, AiScheduling = true,
                supply_update = supply, ai_update = ai, aicore_parallel = aicore, adjacency_check = adjacency, decision_available = decision,
            };
            Assert.Equal(PerfFeature.ReadCache | PerfFeature.ModCache | PerfFeature.AiLpt, Perf.Caches.Install(ref Perf.State));
            *(int*)adjacencyRuns = *(int*)decisionRuns = 0;

            run(0, 0); // a supply pass
            Assert.Equal((2, 1), (*(int*)adjacencyRuns, *(int*)decisionRuns)); // inside it the second ask of each answered from the cache
            Assert.Equal(0UL, Perf.Caches.ActiveEpoch); // and the pass is closed again

            var tag = 5;
            ((delegate* unmanaged<nint, int*, void*, int>)adjacency)(0x11, &tag, null); // outside a pass: the game's own answer
            ((delegate* unmanaged<nint, int*, byte>)decision)(0x21, &tag);
            Assert.Equal((3, 2), (*(int*)adjacencyRuns, *(int*)decisionRuns));

            Perf.SetMultiplayer(true); // lockstep: no pass opens, so every check is the game's own
            run(0, 0);
            Assert.Equal((6, 4), (*(int*)adjacencyRuns, *(int*)decisionRuns));
            Perf.SetMultiplayer(false);
            run(0, 0);
            Assert.Equal((8, 5), (*(int*)adjacencyRuns, *(int*)decisionRuns));
        }
        finally
        {
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
        }
    }

    /// <summary>
    /// Caches's AI longest-first: the AI update is handed the cores by their blended costs (ties in the game's order,
    /// unknown ones last) and the array is the game's again when it returns, unless the game changed it meanwhile; each core's
    /// parallel update feeds its cost; in multiplayer, and with too few cores, the game's order stands.
    /// </summary>
    [Fact]
    public void AiCoresGoLongestFirstWhileTheGameKeepsItsOrder()
    {
        var page = ExecutablePage();
        nint ai = page, aicore = page + 256, supply = page + 384, adjacency = page + 512, decision = page + 640, seen = page + 3000;
        var cores = (nint*)NativeMemory.AllocZeroed((nuint)(4 * sizeof(nint))); // the pointers, then capacity and size as ints
        var pointers = (nint*)NativeMemory.AllocZeroed((nuint)(4 * sizeof(nint)));
        var scratch = (nint*)NativeMemory.AllocZeroed((nuint)(4 * sizeof(nint))); // an array the game changes while it updates the cores
        nint[] game = [0x1000, 0x2000, 0x3000, 0x4000];
        Patches.Owner = "Signatures.Tests";
        try
        {
            // The "AI update" notes the four pointers it is handed: mov rax,[rdx]; mov r10, seen; mov rcx,[rax+8i]; mov [r10+8i],rcx; ret
            var code = new List<byte>([0x48, 0x8B, 0x02, 0x49, 0xBA]);
            code.AddRange(Imm64((ulong)seen));
            Bytes(code, 0x48, 0x8B, 0x08, 0x49, 0x89, 0x0A); // mov rcx, [rax]; mov [r10], rcx
            for (var i = 1; i < 4; i++) Bytes(code, 0x48, 0x8B, 0x48, (byte)(8 * i), 0x49, 0x89, 0x4A, (byte)(8 * i));
            code.Add(0xC3);
            Put(ai, [.. code]);
            Put(supply, Padding());
            Put(adjacency, Counting(page + 3008));
            Put(decision, Counting(page + 3012));
            Put(aicore, Padding());
            new Span<nint>(game).CopyTo(new Span<nint>(pointers, 4));
            cores[0] = (nint)pointers;
            ((int*)cores)[2] = 4;
            ((int*)cores)[3] = 4;

            Perf.State = new PerfState
            {
                ReadonlyCache = true, ModTriggerCache = true, AiScheduling = true,
                supply_update = supply, ai_update = ai, aicore_parallel = aicore, adjacency_check = adjacency, decision_available = decision,
            };
            Assert.Equal(PerfFeature.ReadCache | PerfFeature.ModCache | PerfFeature.AiLpt, Perf.Caches.Install(ref Perf.State));
            var update = (delegate* unmanaged<nint, nint, ulong>)ai;
            var core = (delegate* unmanaged<nint, void>)aicore;

            update(0, (nint)cores);
            Assert.Equal(game, Pointers(seen, 4)); // no cost known yet: as the game ordered them

            for (var tries = 0; tries < 100 && Perf.Caches.EmaGet(0x9000) == 0; tries++) core(0x9000);
            Assert.NotEqual(0, Perf.Caches.EmaGet(0x9000)); // a core's parallel update was timed into its cost
            Assert.Equal(0, Perf.Caches.EmaGet(0x1000)); // and only that core's

            Perf.Caches.EmaUpdate(0x1000, 10);
            Perf.Caches.EmaUpdate(0x2000, 50);
            Perf.Caches.EmaUpdate(0x4000, 50); // 0x3000 stays unknown
            update(0, (nint)cores);
            Assert.Equal(new nint[] { 0x2000, 0x4000, 0x1000, 0x3000 }, Pointers(seen, 4)); // longest first, a tie in the game's order, an unknown one last
            Assert.Equal(game, Pointers((nint)pointers, 4)); // and handed back as the game had them
            Perf.Caches.EmaUpdate(0x3000, 400);
            update(0, (nint)cores);
            Assert.Equal(new nint[] { 0x3000, 0x2000, 0x4000, 0x1000 }, Pointers(seen, 4)); // a cost learned since counts at the next pass

            // The order goes back only from an array still as the reorder left it: a core the game replaced meanwhile stays replaced,
            // or a pointer to a freed core would go back in
            new Span<nint>(game).CopyTo(new Span<nint>(scratch, 4));
            Assert.True(Perf.Caches.Reorder(scratch, 4)); // every cost is known now
            scratch[2] = 0x5000;
            Perf.Caches.Restore(scratch, 4);
            Assert.Equal(new nint[] { 0x3000, 0x2000, 0x5000, 0x1000 }, Pointers((nint)scratch, 4)); // the game's order stands
            new Span<nint>(game).CopyTo(new Span<nint>(scratch, 4));
            Assert.True(Perf.Caches.Reorder(scratch, 4));
            Perf.Caches.Restore(scratch, 4);
            Assert.Equal(game, Pointers((nint)scratch, 4)); // untouched meanwhile: the game's order back

            Perf.SetMultiplayer(true); // lockstep: as the game ordered them
            update(0, (nint)cores);
            Assert.Equal(game, Pointers(seen, 4));
            Perf.SetMultiplayer(false);

            ((int*)cores)[3] = 2; // too few cores to bother
            update(0, (nint)cores);
            Assert.Equal(game, Pointers(seen, 4));
        }
        finally
        {
            NativeMemory.Free((void*)cores);
            NativeMemory.Free((void*)pointers);
            NativeMemory.Free((void*)scratch);
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
        }
    }

    /// <summary>Caches's EmaUpdate: the first sample, then a quarter of the newest each time; per core, without a lock.</summary>
    [Fact]
    public void AiCostsBlendOverTime()
    {
        Assert.Equal(100, Perf.Caches.Blend(0, 100));
        Assert.Equal(100, Perf.Caches.Blend(100, 100));
        Assert.Equal(125, Perf.Caches.Blend(100, 200)); // (300 + 200) / 4
        Assert.Equal(218, Perf.Caches.Blend(125, 500)); // (375 + 500) / 4, cut

        const ulong a = 0xA100, b = 0xA200;
        Assert.Equal(0, Perf.Caches.EmaGet(a)); // no cost known for a core that never ran
        Perf.Caches.EmaUpdate(a, 100);
        Assert.Equal(100, Perf.Caches.EmaGet(a)); // the first sample
        Perf.Caches.EmaUpdate(a, 200);
        Assert.Equal(125, Perf.Caches.EmaGet(a)); // then (300 + 200) / 4
        Perf.Caches.EmaUpdate(b, 7);
        Assert.Equal(125, Perf.Caches.EmaGet(a)); // one core's cost is not another's
        Assert.Equal(7, Perf.Caches.EmaGet(b));
    }

    // ---- Perf.Leaf.cs ----

    /// <summary>
    /// Leaf's FoldHash (the game's own, at 0x233bd92): FNV-1a over the bytes with 'A'..'Z' folded and nothing else;
    /// and its folded comparison, 16 bytes at a time with SIMD against a byte at a time.
    /// </summary>
    [Fact]
    public void VariableKeysFoldOnlyTheirLetters()
    {
        static byte Fold(byte c) => c is >= 0x41 and <= 0x5A ? (byte)(c + 0x20) : c; // 'A'..'Z' only, as the game folds
        static uint Fnv(ReadOnlySpan<byte> bytes) // FNV-1a over bytes folded already
        {
            var hash = 0x811c9dc5u;
            foreach (var c in bytes) hash = (hash ^ c) * 0x01000193u;
            return hash;
        }
        Assert.Equal(0x811c9dc5u, Perf.Leaf.FoldHash(ReadOnlySpan<byte>.Empty)); // the basis alone
        Assert.Equal(Fnv("hello"u8), Perf.Leaf.FoldHash("Hello"u8));
        Assert.Equal(Perf.Leaf.FoldHash("Hello"u8), Perf.Leaf.FoldHash("hELLO"u8));
        Assert.Equal(0x4F9F2CABu, Perf.Leaf.FoldHash("hello"u8)); // the published FNV-1a of "hello"
        Assert.NotEqual(Perf.Leaf.FoldHash("Hello"u8), Perf.Leaf.FoldHash("Hellp"u8));
        Assert.Equal(Fnv("za"u8), Perf.Leaf.FoldHash("ZA"u8)); // both ends of the alphabet fold
        ReadOnlySpan<byte> unfolded = [0x40, 0x5B, 0x5F, 0x60, 0x7B, 0xC4, 0xFF]; // '@', '[', '_', '`', '{' and the bytes above ASCII do not
        Assert.Equal(Fnv(unfolded), Perf.Leaf.FoldHash(unfolded));

        // FoldedEqual over every length up to 80: the same bytes, the other case either way round, and one byte off
        var left = new byte[96];
        var right = new byte[96];
        uint seed = 7;
        for (var length = 0; length <= 80; length++)
        {
            for (var i = 0; i < length; i++)
            {
                seed = seed * 1664525 + 1013904223;
                left[i] = (byte)(seed >> 7);
            }
            fixed (byte* a = left, b = right)
            {
                Array.Copy(left, right, length);
                Assert.True(Perf.Leaf.FoldedEqual(a, b, (nuint)length)); // the same bytes
                for (var i = 0; i < length; i++) right[i] = Fold(left[i]);
                Assert.True(Perf.Leaf.FoldedEqual(a, b, (nuint)length)); // the other case
                Assert.True(Perf.Leaf.FoldedEqual(b, a, (nuint)length)); // either way round
                if (length != 0)
                {
                    right[length / 2] ^= 1; // one byte off: the same length, another key
                    Assert.False(Perf.Leaf.FoldedEqual(a, b, (nuint)length));
                }
            }
        }

        // The SIMD block against the plain one: the same bytes, the other case both ways, other bytes altogether, one byte off
        fixed (byte* a = left, b = right)
        {
            var agreed = 0;
            var differed = 0;
            for (var round = 0; round < 400; round++)
            {
                for (var i = 0; i < 16; i++)
                {
                    seed = seed * 1664525 + 1013904223;
                    left[i] = (byte)(seed >> (round % 2 == 0 ? 3 : 11)); // the even rounds mostly letters
                }
                switch (round % 4)
                {
                    case 0: Array.Copy(left, right, 16); break;
                    case 1: // every letter in its other case: still the same key
                        for (var i = 0; i < 16; i++) right[i] = left[i] switch { >= 0x41 and <= 0x5A => (byte)(left[i] + 0x20), >= 0x61 and <= 0x7A => (byte)(left[i] - 0x20), _ => left[i] };
                        break;
                    case 2: // other bytes altogether: the same key only where both fold alike
                        for (var i = 0; i < 16; i++)
                        {
                            seed = seed * 1664525 + 1013904223;
                            right[i] = (byte)(seed >> 9);
                        }
                        break;
                    default: // one byte off
                        Array.Copy(left, right, 16);
                        right[7] ^= 1;
                        break;
                }
                var expected = Enumerable.Range(0, 16).All(i => Fold(left[i]) == Fold(right[i]));
                Assert.Equal(expected, Perf.Leaf.PlainBlocksEqual(a, b));
                Assert.Equal(expected, Perf.Leaf.SimdBlocksEqual(a, b)); // on this processor (SSE2): the same answer
                if (expected) agreed++;
                else differed++;
            }
            Assert.True(agreed > 0 && differed > 0); // both kinds came by
        }
        Assert.True(Perf.Leaf.SelfTest());
    }

    /// <summary>Leaf's FindEntry: the game's branchless lower bound against a plain scan, over arrays of every length up to 64, with gaps and duplicates.</summary>
    [Fact]
    public void ModifiersAreFoundByABranchlessSearch()
    {
        var entries = new Perf.Leaf.ModifierEntry[80];
        uint seed = 3;
        for (var count = 0; count <= 64; count++)
        {
            uint next = 0;
            for (var i = 0; i < count; i++)
            {
                next += seed % 4 == 0 ? 0u : 1u + seed % 3; // gaps leave ids missing, every fourth id is a duplicate
                seed = seed * 1664525 + 1013904223;
                entries[i] = new Perf.Leaf.ModifierEntry { Id = next, Value = i };
            }
            fixed (Perf.Leaf.ModifierEntry* first = entries)
            {
                for (uint id = 0, last = next + 1; id <= last; id++)
                {
                    var plain = -1;
                    for (var i = 0; i < count && plain < 0; i++)
                        if (entries[i].Id == id) plain = i; // the first of its duplicates, as a lower bound finds it
                    var found = Perf.Leaf.FindEntry(first, count, id);
                    Assert.Equal(plain < 0 ? (nint)0 : (nint)(first + plain), (nint)found);
                    if (plain >= 0) Assert.Equal(plain, found->Value);
                }
                Assert.True(Perf.Leaf.FindEntry(null, count, 0) == null); // nothing to look in
                Assert.True(Perf.Leaf.FindEntry(first, -count, 0) == null); // ...or less than nothing
            }
        }
    }

    /// <summary>Leaf's SqrtInt hook: 0..65535 come from a table of the game's own answers, taken once before anything runs through it; the rest is the game's.</summary>
    [Fact]
    public void SquareRootsComeFromTheGamesOwnTable()
    {
        var page = ExecutablePage();
        nint sqrt = page;
        Patches.Owner = "Signatures.Tests";
        try
        {
            // *out = value + 1000; return out
            Put(sqrt, [0x48, 0x63, 0xC2, 0x48, 0x05, 0xE8, 0x03, 0x00, 0x00, 0x48, 0x89, 0x01, 0x48, 0x89, 0xC8], Nops());
            Perf.State = new PerfState { MathTable = true, sqrt_int = sqrt };
            Assert.Equal(PerfFeature.Sqrt, Perf.Leaf.Install(ref Perf.State));
            var call = (delegate* unmanaged<long*, int, long*>)sqrt;
            long value = -1;
            long* result = &value;
            Assert.Equal((nint)result, (nint)call(result, 0));
            Assert.Equal(1000, value);
            call(result, 5);
            Assert.Equal(1005, value);
            call(result, 65535);
            Assert.Equal(66535, value);
            call(result, 65536);
            Assert.Equal(66536, value); // outside the table: the game's own function
            call(result, -1);
            Assert.Equal(999, value); // a negative value is, as uint, far outside it
        }
        finally
        {
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
        }
    }

    /// <summary>
    /// Leaf's differential check, on stand-ins that answer as the game would (a modifier by a table of answers, a
    /// variable by the map's own buckets): while 65536 calls agree the fast paths are verified, then answer alone; a
    /// disagreement, or memory that cannot be read, switches its fast path off for good.
    /// </summary>
    [Fact]
    public void LookupsThatDisagreeWithTheGameSwitchOff()
    {
        var page = ExecutablePage();
        nint getValue = page, find = page + 128;
        // A CModifier: the pointer to its entries (id, pad, value), then capacity and size as ints
        var modifier = (nint*)NativeMemory.AllocZeroed((nuint)(4 * sizeof(nint) + 3 * 16));
        var entries = (Perf.Leaf.ModifierEntry*)(modifier + 2);
        var answers = (nint*)NativeMemory.AllocZeroed((nuint)(16 * sizeof(nint))); // what the stand-in "game" answers an id with
        var definitions = (byte*)NativeMemory.AllocZeroed(16 * 16u); // stride 16: the DLC mask at 8, the flags at 12
        var definitionsCell = (nint*)NativeMemory.AllocZeroed((nuint)sizeof(nint)); // the game's pointer to them
        // A CVariableMap: the buckets pointer at 0x20, the mask at 0x2C, the longest probe at 0x30; at 0x40 what the stand-in answers
        var map = (byte*)NativeMemory.AllocZeroed(0x48);
        var buckets = (byte*)NativeMemory.AllocZeroed(64u * 0x30);
        var heapKey = (byte*)NativeMemory.AllocZeroed(32);
        var views = (StringView*)NativeMemory.AllocZeroed((nuint)(5 * sizeof(StringView))); // the keys as the game hands them over: the text and its length
        Patches.Owner = "Signatures.Tests";
        try
        {
            Put(getValue, // the "game": *out = answers[id]; return out
                [0x49, 0x63, 0xC0, 0x49, 0xBA], Imm64((ulong)answers), // movsxd rax, r8d; mov r10, answers
                [0x49, 0x8B, 0x04, 0xC2, 0x48, 0x89, 0x02, 0x48, 0x89, 0xD0], // mov rax, [r10+rax*8]; mov [rdx], rax; mov rax, rdx
                Nops());
            Put(find, [0x48, 0x8B, 0x41, 0x40], Nops()); // mov rax, [rcx+40h]: the stand-in answers every key with the map's cell

            entries[0] = new Perf.Leaf.ModifierEntry { Id = 1, Value = 101 };
            entries[1] = new Perf.Leaf.ModifierEntry { Id = 3, Value = 150000 };
            entries[2] = new Perf.Leaf.ModifierEntry { Id = 9, Value = 9 };
            modifier[0] = (nint)entries;
            ((int*)modifier)[2] = 3;
            ((int*)modifier)[3] = 3;
            *(uint*)(definitions + 3 * 16 + 12) = 0x10; // id 3 is kept inside a range
            *(uint*)(definitions + 9 * 16 + 8) = 1; // id 9 is owned by a DLC
            *definitionsCell = (nint)definitions;
            answers[1] = 101;
            answers[2] = 0; // not in the array
            answers[3] = 100000; // its value cut to the range
            answers[4] = 4; // ...which the array does not know
            answers[9] = 777; // what the DLC's own code makes of it

            // Two keys in the map: "abc" inside its bucket, and twenty letters on the heap
            byte[] shortKey = [.. "abc"u8], heapText = [.. "ABCDEFGHIJKLMNOPQRST"u8], other = [.. "abd"u8], missing = [.. "xyz"u8], upper = [.. "ABC"u8];
            var mask = 1;
            while ((Perf.Leaf.FoldHash(shortKey) & mask) == (Perf.Leaf.FoldHash(heapText) & mask)) mask = mask * 2 + 1;
            *(nint*)(map + 0x20) = (nint)buckets;
            *(int*)(map + 0x2C) = mask;
            var abc = buckets + (nint)(Perf.Leaf.FoldHash(shortKey) & mask) * 0x30;
            abc[4] = 1; // its probe length
            *(nint*)(abc + 0x18) = shortKey.Length;
            *(nint*)(abc + 0x20) = 15; // the text inside the bucket
            shortKey.CopyTo(new Span<byte>(abc + 8, shortKey.Length));
            *(nint*)(abc + 0x28) = 0x1234;
            var heap = buckets + (nint)(Perf.Leaf.FoldHash(heapText) & mask) * 0x30;
            heap[4] = 1;
            heapText.CopyTo(new Span<byte>(heapKey, heapText.Length));
            *(nint*)(heap + 0x08) = (nint)heapKey;
            *(nint*)(heap + 0x18) = heapText.Length;
            *(nint*)(heap + 0x20) = 31; // the text on the heap
            *(nint*)(heap + 0x28) = 0x5678;

            Perf.State = new PerfState
            {
                SimdLookups = true, modifier_get_value = getValue, var_map_find = find,
                modifier_defs_ptr_addr = (nint)definitionsCell, modifier_stride = 16, modifier_dlc_mask_offset = 8, modifier_flags_offset = 12,
            };
            Install();
            var value = (delegate* unmanaged<nint, long*, uint, long*>)getValue;
            var look = (delegate* unmanaged<nint, StringView*, nint>)find;
            fixed (byte* a = shortKey, b = heapText, c = other, d = missing, e = upper)
            {
                views[0] = new StringView { Data = a, Length = shortKey.Length }; // "abc"
                views[1] = new StringView { Data = e, Length = upper.Length }; // "ABC"
                views[2] = new StringView { Data = b, Length = heapText.Length }; // the twenty letters
                views[3] = new StringView { Data = c, Length = other.Length }; // "abd"
                views[4] = new StringView { Data = d, Length = missing.Length }; // "xyz"
                var abcKey = views;
                var upperKey = views + 1;
                var heapView = views + 2;
                var otherKey = views + 3;
                var missingKey = views + 4;
                long result = -1;
                long* answer = &result;

                // While the answers are compared with the game's, they agree: a value, a missing id, one cut to its range, and a DLC's left to the game
                Assert.Equal((nint)answer, (nint)value((nint)modifier, answer, 1));
                Assert.Equal(101, result);
                value((nint)modifier, answer, 2);
                Assert.Equal(0, result);
                value((nint)modifier, answer, 3);
                Assert.Equal(100000, result);
                value((nint)modifier, answer, 9);
                Assert.Equal(777, result);
                *(nint*)(map + 0x40) = 0x1234;
                Assert.Equal(0x1234, look((nint)map, abcKey)); // inside its bucket...
                Assert.Equal(0x1234, look((nint)map, upperKey)); // ...whatever its case
                *(nint*)(map + 0x40) = 0x5678;
                Assert.Equal(0x5678, look((nint)map, heapView)); // ...or on the heap
                *(nint*)(map + 0x40) = 0;
                Assert.Equal(0, look((nint)map, otherKey)); // and a key that is not in the map

                // The 65536th agreement ends the comparing: the fast paths answer by themselves from then on
                *(nint*)(map + 0x40) = 0x1234; // the game's answer is the map's again
                for (var call = 0; call < 65_533; call++) value((nint)modifier, answer, 1);
                for (var call = 0; call < 65_532; call++) look((nint)map, abcKey);
                answers[1] = 555;
                *(nint*)(map + 0x40) = 0x333;
                value((nint)modifier, answer, 1);
                Assert.Equal(101, result); // the array's answer, not the game's new one
                Assert.Equal(0x1234, look((nint)map, abcKey));

                // A disagreement in the first calls: that fast path is off for good
                Install();
                answers[1] = 101;
                value((nint)modifier, answer, 1);
                Assert.Equal(101, result);
                value((nint)modifier, answer, 4); // the game's answer to a missing id is not the array's 0
                answers[1] = 555;
                value((nint)modifier, answer, 1);
                Assert.Equal(555, result); // the game's own from now on
                *(nint*)(map + 0x40) = 0x1234;
                look((nint)map, abcKey);
                *(nint*)(map + 0x40) = 0x777;
                look((nint)map, missingKey); // a missing key the game says is there
                *(nint*)(map + 0x40) = 0x333;
                Assert.Equal(0x333, look((nint)map, abcKey));

                // Memory that cannot be read counts as a disagreement, not as a fault
                Install();
                answers[1] = 101;
                *definitionsCell = 0x1000; // a pointer to definitions that are not there: the null pages are never committed
                value((nint)modifier, answer, 1);
                Assert.Equal(101, result); // the game answered first, as it does while the answers are compared
                *definitionsCell = (nint)definitions;
                answers[1] = 555;
                value((nint)modifier, answer, 1);
                Assert.Equal(555, result);
                *(nint*)(map + 0x20) = 0x1000;
                *(nint*)(map + 0x40) = 0x1234;
                look((nint)map, abcKey);
                *(nint*)(map + 0x20) = (nint)buckets;
                *(nint*)(map + 0x40) = 0x333;
                Assert.Equal(0x333, look((nint)map, abcKey));
            }

            void Install() // the same hooks again: the comparing starts over
            {
                Patches.Revert("Signatures.Tests");
                Assert.Equal(PerfFeature.Simd, Perf.Leaf.Install(ref Perf.State));
            }
        }
        finally
        {
            NativeMemory.Free((void*)modifier);
            NativeMemory.Free((void*)answers);
            NativeMemory.Free((void*)definitions);
            NativeMemory.Free((void*)definitionsCell);
            NativeMemory.Free((void*)map);
            NativeMemory.Free((void*)buckets);
            NativeMemory.Free((void*)views);
            NativeMemory.Free((void*)heapKey);
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
        }
    }

    // ---- Perf.Vfs.cs ----

    /// <summary>Vfs's Fold and Normalize: one spelling per path, and only the game's and the workshop's read-only files are kept, never our own folder or a relative path with "..".</summary>
    [Fact]
    public void PathsFoldToOneSpellingAndOnlyTheGamesAreKept()
    {
        const string game = @"c:\program files (x86)\steam\steamapps\common\hearts of iron iv\";
        var output = new ushort[512];
        fixed (ushort* text = output)
        fixed (char* gameDir = game)
        {
            static uint Normalize(ushort* text, ReadOnlySpan<char> dir, string path)
            {
                fixed (char* p = path) return Perf.Vfs.Normalize(dir, (ushort*)p, text);
            }
            var dir = new ReadOnlySpan<char>(gameDir, game.Length); // the game's folder, as Install folds it

            var length = Normalize(text, dir, @"C:\PROGRAM FILES (X86)\Steam\steamapps\common\HEARTS OF IRON IV\Map//Terrain\\a.TXT");
            Assert.Equal((uint)(game.Length + @"map\terrain\a.txt".Length), length);
            Assert.Equal(game + @"map\terrain\a.txt", Text(text, (int)length)); // forward slashes, doubled ones and case: one spelling
            Assert.Equal(0u, (uint)text[length]); // terminated

            Assert.Equal(0u, Normalize(text, dir, game + @"HOI4ModLoader\ui\settings.gui")); // our own writable folder
            Assert.Equal(0u, Normalize(text, dir, @"C:\Users\player\Documents\Paradox Interactive\Hearts of Iron IV\mod\x\gfx\a.dds")); // outside the game...
            Assert.NotEqual(0u, Normalize(text, dir, @"C:\Users\player\Documents\Paradox Interactive\Hearts of Iron IV\mod\x\STEAMAPPS\WORKSHOP\CONTENT\394360\gfx\a.dds")); // ...unless it is the workshop's
            Assert.NotEqual(0u, Normalize(text, dir, @"c:\program files (x86)\steam\steamapps\workshop\content\394360\12345\map\a.txt"));
            Assert.Equal(0u, Normalize(text, dir, @"c:\program files (x86)\steam\steamapps\common\hearts of iron iv2\map\a.txt")); // a folder whose name merely starts with the game's...
            Assert.Equal(0u, Normalize(text, dir, @"D:\game\map\a.txt")); // ...as little as another drive does
            Assert.Equal(0u, Normalize(text, dir, @"D:a.txt")); // ...or a drive's own folder
            length = Normalize(text, dir, @"COMMON/countries\GER.txt");
            Assert.Equal(@"common\countries\ger.txt", Text(text, (int)length)); // relative to the game: read-only
            Assert.Equal(0u, Normalize(text, dir, @"..\save games\a.hoi4")); // relative, out of it
            Assert.Equal(0u, Normalize(text, dir, @"common\..\..\windows\a.dll"));
            Assert.Equal(0u, Normalize(text, dir, "")); // nothing
            Assert.Equal(0u, Normalize(text, dir, new string('a', 512))); // too long to keep
            Assert.Equal(511u, Normalize(text, dir, new string('a', 511))); // the longest kept
            Assert.Equal(0u, (uint)text[511]);
            Assert.NotEqual(0u, Normalize(text, dir, @"\\server\share\a.txt")); // a UNC path is neither drive-absolute nor "..": kept, as Vfs keeps it

            // Vfs's Fold alone
            fixed (char* p = @"C:/Games/HOI4//")
                Assert.Equal(@"c:\games\hoi4\", Text(text, (int)Perf.Vfs.Fold((ushort*)p, text)));
        }
    }

    /// <summary>
    /// Vfs's GetFileAttributesExW detour end to end, through the import table of the test host's own exe: a file's
    /// data is answered from the table after the first ask, and after it changed on disk; a missing file stays missing with
    /// its error; our own folder is never kept; and the first hour takes it all back off.
    /// </summary>
    [Fact]
    public void TheStartUpFileCacheAnswersThroughTheImportTable()
    {
        var slot = Perf.Vfs.Import("GetFileAttributesExW");
        Assert.True(slot != null, "the test host's exe imports no GetFileAttributesExW from KERNEL32.dll");
        var original = *slot;
        int Call(ushort* path, int level, void* information) => (*(delegate* unmanaged<ushort*, int, void*, int>*)slot)(path, level, information); // through the import: what the slot holds now
        var game = Directory.CreateTempSubdirectory("hoi4 perf ").FullName;
        var file = Path.Combine(game, "settings.json");
        var missing = Path.Combine(game, "missing.json");
        var own = Path.Combine(game, "HOI4ModLoader", "cache", "x.txt");
        var page = ExecutablePage();
        Patches.Owner = "Signatures.Tests";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(own)!);
            File.WriteAllText(file, "{}");
            File.WriteAllText(own, "{}");
            FileAttributeData data;
            fixed (char* f = file, m = missing, o = own)
            {
                Assert.Equal(1, Call((ushort*)f, 0, &data)); // unhooked: the disk
                File.Delete(file);
                Assert.Equal(0, Call((ushort*)f, 0, &data)); // gone
                File.WriteAllText(file, "{}");

                Perf.State = new PerfState { QpcFrequency = 10_000_000, hourly_update = page, daily_update = page + 64 };
                Put(page, Padding());
                Put(page + 64, Padding());
                Assert.Equal(PerfFeature.Vfs, Perf.Vfs.Install(game, ref Perf.State));
                Assert.True(Perf.Vfs.Active);
                Assert.NotEqual(original, *slot); // the exe's import points at the detour now

                Assert.Equal(1, Call((ushort*)f, 0, &data)); // a miss: the disk answered, and was remembered
                var disk = data;
                File.Delete(file);
                Assert.Equal(1, Call((ushort*)f, 0, &data)); // a hit: from the table, whatever the disk says now
                Assert.Equal(disk, data); // the very data the disk gave

                SetLastError(0);
                Assert.Equal(0, Call((ushort*)m, 0, &data)); // a miss: not found, and remembered with its error
                Assert.Equal(2u, GetLastError());
                File.WriteAllText(missing, "{}");
                SetLastError(0);
                Assert.Equal(0, Call((ushort*)m, 0, &data)); // a hit: still missing, with the error it was missing with
                Assert.Equal(2u, GetLastError());

                Assert.Equal(1, Call((ushort*)o, 0, &data)); // our own folder is never kept...
                File.Delete(own);
                Assert.Equal(0, Call((ushort*)o, 0, &data)); // ...so the disk answers again
                Assert.Equal(0, Call((ushort*)m, 1, &data)); // another information level: the disk's own refusal, nothing to remember
                Assert.Equal(0, Call(null, 0, &data)); // no path at all: likewise
            }

            Perf.Vfs.Detach(); // the first hourly tick
            Assert.False(Perf.Vfs.Active);
            Assert.Equal(original, *slot);
            fixed (char* f = file, m = missing)
            {
                Assert.Equal(0, Call((ushort*)f, 0, &data)); // the table is gone: the disk's truth, the file is deleted...
                Assert.Equal(1, Call((ushort*)m, 0, &data)); // ...and the other was created
            }
            Perf.Vfs.Detach(); // again: nothing left to do
            Assert.Equal(original, *slot);
        }
        finally
        {
            Perf.Vfs.Detach();
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
            try { Directory.Delete(game, true); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Only "file not found" and "path not found" are remembered as missing: a file the disk refuses is asked for again.
    /// One marked for deletion with a handle still open is "delete pending", which reads as access denied.
    /// </summary>
    [Fact]
    public void OnlyNotFoundIsRememberedAsMissing()
    {
        var slot = Perf.Vfs.Import("GetFileAttributesExW");
        Assert.True(slot != null, "the test host's exe imports no GetFileAttributesExW from KERNEL32.dll");
        int Call(ushort* path, int level, void* information) => (*(delegate* unmanaged<ushort*, int, void*, int>*)slot)(path, level, information);
        var game = Directory.CreateTempSubdirectory("hoi4 perf ").FullName;
        var file = Path.Combine(game, "in use.json");
        var page = ExecutablePage();
        Patches.Owner = "Signatures.Tests";
        try
        {
            File.WriteAllText(file, "{}");
            Perf.State = new PerfState { QpcFrequency = 10_000_000, hourly_update = page, daily_update = page + 64 };
            Put(page, Padding());
            Put(page + 64, Padding());
            Assert.Equal(PerfFeature.Vfs, Perf.Vfs.Install(game, ref Perf.State));
            FileAttributeData data;
            fixed (char* f = file)
            {
                // The file is marked for deletion while a handle stays open: delete pending
                var handle = CreateFileW((ushort*)f, 0x10000, 7, 0, 3, 0, 0); // DELETE, all sharing, OPEN_EXISTING
                Assert.True(handle != (nint)(-1));
                var deletion = stackalloc byte[1]; // FILE_DISPOSITION_INFO: DeleteFile
                *deletion = 1;
                Assert.True(SetFileInformationByHandle(handle, 4, deletion, 1)); // FileDispositionInfo
                SetLastError(0);
                Assert.Equal(0, Call((ushort*)f, 0, &data)); // the disk's refusal, which is no "not found"
                Assert.Equal(5u, GetLastError()); // ERROR_ACCESS_DENIED
                _ = CloseHandle(handle); // ...and the file is gone
                File.WriteAllText(file, "{}"); // whole again
                Assert.Equal(1, Call((ushort*)f, 0, &data)); // the disk is asked once more, and answers
            }
        }
        finally
        {
            Perf.Vfs.Detach();
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
            try { Directory.Delete(game, true); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Vfs's FindFirstFileW detour end to end, through the import table of the test host's own exe. That imports no
    /// FindFirstFileW, so for the test the slot of a longer KERNEL32 import is pointed at FindFirstFileW and its name
    /// replaced, which is what Vfs looks imports up by. A folder that was missing stays missing with its error, whatever
    /// the disk says since; what was found is asked for again, as is anything outside the game and the workshop.
    /// </summary>
    [Fact]
    public void AMissingFolderStaysMissingInTheFileCache()
    {
        const string function = "FindFirstFileW";
        var find = GetProcAddress(GetModuleHandleW("kernel32.dll"), function);
        Assert.NotEqual(0, find);
        nint* slot = null;
        nint nameAt = 0;
        byte[]? oldName = null;
        nint old = 0;
        // The slot of the first KERNEL32 import whose name is at least as long, other than the attributes detour's
        nint* Borrow()
        {
            var @base = GetModuleHandleW(null!);
            var directory = *(int*)(@base + *(int*)(@base + 0x3C) + 24 + 112 + 8); // OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT]
            for (var import = @base + directory; *(int*)(import + 12) != 0; import += 20)
            {
                if (!string.Equals(Marshal.PtrToStringAnsi(@base + *(int*)(import + 12)), "KERNEL32.dll", StringComparison.OrdinalIgnoreCase) || *(int*)import == 0) continue;
                var slots = (nint*)(@base + *(int*)(import + 16));
                for (var name = (ulong*)(@base + *(int*)import); *name != 0; name++, slots++)
                {
                    var text = @base + (int)*name + 2; // past the hint
                    var length = 0;
                    while (*(byte*)(text + length) != 0) length++;
                    if (length < function.Length || Marshal.PtrToStringAnsi(text) == "GetFileAttributesExW") continue;
                    nameAt = text;
                    oldName = new ReadOnlySpan<byte>((void*)text, length + 1).ToArray();
                    old = *slots;
                    Write(text, [.. "FindFirstFileW"u8, 0]);
                    Write((nint)slots, BitConverter.GetBytes(find));
                    return slots;
                }
            }
            return null;
        }
        static void Write(nint at, byte[] bytes)
        {
            _ = VirtualProtect(at, bytes.Length, 0x04, out var previous); // PAGE_READWRITE: the import table is read-only
            bytes.CopyTo(new Span<byte>((void*)at, bytes.Length));
            _ = VirtualProtect(at, bytes.Length, previous, out _);
        }
        var game = Directory.CreateTempSubdirectory("hoi4 perf ").FullName;
        var missing = Path.Combine(game, "missing");
        var present = Path.Combine(game, "present");
        var outside = Path.Combine(Path.GetTempPath(), "hoi4 perf " + Guid.NewGuid().ToString("N"), "folder");
        var page = ExecutablePage();
        Patches.Owner = "Signatures.Tests";
        try
        {
            Directory.CreateDirectory(present);
            slot = Borrow();
            Assert.True(slot != null, "the test host's exe imports no KERNEL32 function with a name as long as FindFirstFileW");
            nint Find(ushort* path, void* data) => (*(delegate* unmanaged<ushort*, void*, nint>*)slot)(path, data); // through the import: what the slot holds now
            void* data = stackalloc byte[592]; // WIN32_FIND_DATAW
            fixed (char* m = Path.Combine(missing, "*"), p = Path.Combine(present, "*"), o = Path.Combine(outside, "*"))
            {
                Assert.Equal((nint)(-1), Find((ushort*)m, data)); // unhooked: the disk
                Perf.State = new PerfState { QpcFrequency = 10_000_000, hourly_update = page, daily_update = page + 64 };
                Put(page, Padding());
                Put(page + 64, Padding());
                Assert.Equal(PerfFeature.Vfs, Perf.Vfs.Install(game, ref Perf.State));
                Assert.NotEqual((nint)find, *slot); // the import points at the detour now

                SetLastError(0);
                Assert.Equal((nint)(-1), Find((ushort*)m, data)); // a miss: the disk's "no such path", and the folder remembered
                Assert.Equal(3u, GetLastError());
                Directory.CreateDirectory(missing);
                SetLastError(0);
                Assert.Equal((nint)(-1), Find((ushort*)m, data)); // a hit: still missing, whatever the disk says since
                Assert.Equal(3u, GetLastError());

                var handle = Find((ushort*)p, data);
                Assert.NotEqual((nint)(-1), handle); // a folder that is there is found...
                _ = FindClose(handle);
                Directory.Delete(present);
                SetLastError(0);
                Assert.Equal((nint)(-1), Find((ushort*)p, data)); // ...and gone, the disk is asked once...
                Assert.Equal(3u, GetLastError());
                Directory.CreateDirectory(present);
                Assert.Equal((nint)(-1), Find((ushort*)p, data)); // ...before the folder is remembered missing

                SetLastError(0);
                Assert.Equal((nint)(-1), Find((ushort*)o, data)); // outside the game and the workshop: never kept...
                Assert.Equal(3u, GetLastError());
                Directory.CreateDirectory(outside);
                handle = Find((ushort*)o, data);
                Assert.NotEqual((nint)(-1), handle); // ...so the disk answers each time
                _ = FindClose(handle);

                Perf.Vfs.Detach(); // the first hourly tick
                Assert.Equal((nint)find, *slot);
                handle = Find((ushort*)m, data);
                Assert.NotEqual((nint)(-1), handle); // the table gone: the folder that appeared since
                _ = FindClose(handle);
            }
        }
        finally
        {
            Perf.Vfs.Detach();
            if (slot != null) // the exe's import back as it was
            {
                Write((nint)slot, BitConverter.GetBytes(old));
                Write(nameAt, oldName!);
            }
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            _ = VirtualFree(page, 0, 0x8000);
            foreach (var dir in new[] { game, Path.GetDirectoryName(outside) })
            {
                try { Directory.Delete(dir!, true); }
                catch (IOException) { }
            }
        }
    }

    // ---- Perf.Zlib.cs ----

    [UnmanagedCallersOnly]
    private static int ZngInflateInit2(nint zng, int windowBits)
    {
        _zngCalls++;
        _windowBits = windowBits;
        return 0;
    }

    // As zlib-ng goes: a byte in, a byte out, and the totals (size_t) growing past 32 bits. zng_stream: next_in 0x00,
    // avail_in 0x08, total_in 0x10, next_out 0x18, avail_out 0x20, total_out 0x28, msg 0x30, data_type 0x58, adler 0x5C.
    private static int ByteThrough(nint zng, int flush)
    {
        _zngCalls++;
        if (*(uint*)(zng + 0x08) != 0)
        {
            *(nint*)(zng + 0x00) += 1;
            *(uint*)(zng + 0x08) -= 1;
        }
        *(nuint*)(zng + 0x10) += unchecked((nuint)0x1_0000_0001UL);
        if (*(uint*)(zng + 0x20) != 0)
        {
            *(byte*)(*(nint*)(zng + 0x18)) = 0x5A;
            *(nint*)(zng + 0x18) += 1;
            *(uint*)(zng + 0x20) -= 1;
        }
        *(nuint*)(zng + 0x28) += unchecked((nuint)0x2_0000_0003UL);
        *(nint*)(zng + 0x30) = 0; // msg
        *(int*)(zng + 0x58) = 64; // data_type
        *(uint*)(zng + 0x5C) = 0xDEADBEEF; // adler
        return flush; // what it was given
    }

    [UnmanagedCallersOnly]
    private static int ZngInflate(nint zng, int flush) => ByteThrough(zng, flush);

    [UnmanagedCallersOnly]
    private static int ZngInflateReset(nint zng)
    {
        _zngCalls++;
        *(nuint*)(zng + 0x10) = 0;
        *(nuint*)(zng + 0x28) = 0;
        *(nint*)(zng + 0x30) = 0x1122; // msg
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int ZngInflateEnd(nint zng)
    {
        _zngCalls++;
        *(nint*)(zng + 0x30) = 0x3344; // msg
        return 0;
    }

    private static int _zngCalls, _windowBits = -1;

    /// <summary>
    /// Zlib's inflate family, on stand-ins for the game's zlib and a zlib-ng of the test's own: a stream the game
    /// initializes gets a bridge, its buffers are lent to zlib-ng and what it made of them written back (totals cut to the
    /// game's 32 bits); a stream that is not ours is the game's own; a family is hooked whole or not at all.
    /// </summary>
    [Fact]
    public void ZlibStreamsAreLentToZlibNg()
    {
        var page = ExecutablePage();
        nint inflate = page, reset = page + 64, end = page + 128, init2 = page + 192, init = page + 256, deflate = page + 320, deflateReset = page + 384;
        // The game's z_stream (0x58): next_in 0x00, avail_in 0x08, total_in 0x0C, next_out 0x10, avail_out 0x18, total_out 0x1C,
        // msg 0x20, state 0x28, data_type 0x48, adler 0x4C.
        var stream = (byte*)NativeMemory.AllocZeroed(0x58);
        var other = (byte*)NativeMemory.AllocZeroed(0x58);
        var input = (byte*)NativeMemory.AllocZeroed(4);
        var output = (byte*)NativeMemory.AllocZeroed(8);
        Patches.Owner = "Signatures.Tests";
        try
        {
            // The game's zlib, each stand-in answering with a number of its own: the test sees who answered
            var k = 0;
            foreach (var at in new[] { inflate, reset, end, init2, init, deflate, deflateReset })
                Put(at, Answering(-99 - k++));
            var zlib = (delegate* unmanaged<nint, int, byte*, int, int>)init2; // inflateInit2_(strm, windowBits, version, stream_size)
            Assert.Equal(-102, zlib((nint)stream, 15, null, 0x58)); // unhooked: the stand-ins

            Perf.State = new PerfState
            {
                z_inflate_init2 = init2, z_inflate_init = init, z_inflate = inflate, z_inflate_reset = reset, z_inflate_end = end,
                z_deflate_init2 = deflate, z_deflate_reset = deflateReset,
            };
            Assert.Equal((PerfFeature)0, Perf.Zlib.Install(_ => 0, ref Perf.State)); // an old version.dll without zlib-ng: nothing is hooked
            Assert.Equal(-102, zlib((nint)stream, 15, null, 0x58));

            var zng = new Dictionary<string, nint>
            {
                ["zng_inflateInit2"] = (nint)(delegate* unmanaged<nint, int, int>)&ZngInflateInit2,
                ["zng_inflate"] = (nint)(delegate* unmanaged<nint, int, int>)&ZngInflate,
                ["zng_inflateReset"] = (nint)(delegate* unmanaged<nint, int>)&ZngInflateReset,
                ["zng_inflateEnd"] = (nint)(delegate* unmanaged<nint, int>)&ZngInflateEnd,
                ["zng_deflateInit2"] = (nint)(delegate* unmanaged<nint, int, int>)&ZngInflateInit2, // of the deflate family only these two exist...
                ["zng_deflate"] = (nint)(delegate* unmanaged<nint, int, int>)&ZngInflate,
            };
            Assert.Equal(PerfFeature.Zlib, Perf.Zlib.Install(name => zng.TryGetValue(name, out var address) ? address : 0, ref Perf.State));
            Assert.Equal(-104, ((delegate* unmanaged<nint, int, int>)deflate)((nint)stream, 0)); // ...so that family stays the game's own, whole
            Assert.Equal(-105, ((delegate* unmanaged<nint, int>)deflateReset)((nint)stream));

            fixed (byte* version = "1.2.8"u8, later = "1.2.11"u8, no = "2.0.1"u8)
            {
                *(nint*)(stream + 0x00) = (nint)input; // next_in
                *(uint*)(stream + 0x08) = 3; // avail_in
                *(nint*)(stream + 0x10) = (nint)output; // next_out
                *(uint*)(stream + 0x18) = 8; // avail_out
                var run = (delegate* unmanaged<nint, int, int>)inflate;

                Assert.Equal(0, zlib((nint)stream, 15, version, 0x58)); // through zlib-ng now
                Assert.Equal(15, _windowBits);
                var bridge = *(nint*)(stream + 0x28); // state: the bridge
                Assert.NotEqual(0, bridge);
                Assert.Equal(0x484F49345A4E4731UL, *(ulong*)bridge); // its magic, "HOI4ZNG1"
                Assert.Equal((nint)stream, *(nint*)(bridge + 8)); // and the stream it belongs to

                Assert.Equal(4, run((nint)stream, 4)); // what zlib-ng made of the call
                Assert.Equal((nint)input + 1, *(nint*)(stream + 0x00)); // one byte read...
                Assert.Equal(2u, *(uint*)(stream + 0x08));
                Assert.Equal((nint)output + 1, *(nint*)(stream + 0x10)); // ...one written
                Assert.Equal(7u, *(uint*)(stream + 0x18));
                Assert.Equal(0x5A, output[0]);
                Assert.Equal(1u, *(uint*)(stream + 0x0C)); // the totals as the game's zlib keeps them, 32 bit
                Assert.Equal(3u, *(uint*)(stream + 0x1C));
                Assert.Equal(64, *(int*)(stream + 0x48)); // data_type
                Assert.Equal(0xDEADBEEFu, *(uint*)(stream + 0x4C)); // adler
                Assert.Equal(0, *(nint*)(stream + 0x20)); // msg

                *(uint*)(stream + 0x0C) = 5;
                Assert.Equal(0, ((delegate* unmanaged<nint, int>)reset)((nint)stream)); // a reset leaves the buffers alone, and hands zlib-ng's totals back
                Assert.Equal(0u, *(uint*)(stream + 0x0C));
                Assert.Equal(0x1122, *(nint*)(stream + 0x20));
                Assert.Equal((nint)input + 1, *(nint*)(stream + 0x00));

                Assert.Equal(0, ((delegate* unmanaged<nint, int>)end)((nint)stream)); // the end frees the bridge
                Assert.Equal(0, *(nint*)(stream + 0x28));
                Assert.Equal(0x3344, *(nint*)(stream + 0x20));
                Assert.Equal(-99, run((nint)stream, 0)); // what is left of the stream is the game's zlib's business

                var calls = _zngCalls;
                Assert.Equal(-102, zlib((nint)other, 15, no, 0x58)); // another major version: the game's own checks, the game's own call
                Assert.Equal(-102, zlib((nint)other, 15, version, 0x50)); // ...as with a stream of another size
                Assert.Equal(0, *(nint*)(other + 0x28));
                Assert.Equal(-101, ((delegate* unmanaged<nint, int>)end)((nint)other)); // no bridge of ours in it: never memory of ours freed
                Assert.Equal(0, ((delegate* unmanaged<nint, byte*, int, int>)init)((nint)other, later, 0x58)); // inflateInit_ is inflateInit2 with 15 window bits
                Assert.Equal(15, _windowBits);
                Assert.NotEqual(0, *(nint*)(other + 0x28));
                Assert.Equal(4, run((nint)other, 4)); // and zlib-ng does the reading
                Assert.Equal(calls + 2, _zngCalls);
            }
        }
        finally
        {
            Patches.Revert("Signatures.Tests.Inflate");
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            NativeMemory.Free((void*)stream);
            NativeMemory.Free((void*)other);
            NativeMemory.Free((void*)input);
            NativeMemory.Free((void*)output);
            _ = VirtualFree(page, 0, 0x8000);
        }
    }

    [UnmanagedCallersOnly]
    private static int ZngDeflateInit2(nint zng, int level, int method, int windowBits, int memLevel, int strategy)
    {
        _zngCalls++;
        _deflateArgs = (level, method, windowBits, memLevel, strategy);
        *(nint*)(zng + 0x30) = _zngDeflateInitResult != 0 ? 0x2A2A : 0; // msg
        return _zngDeflateInitResult;
    }

    [UnmanagedCallersOnly]
    private static int ZngDeflate(nint zng, int flush) => ByteThrough(zng, flush); // the same stream layout, the same byte in and out

    [UnmanagedCallersOnly]
    private static int ZngDeflateReset(nint zng)
    {
        _zngCalls++;
        *(nuint*)(zng + 0x10) = 0;
        *(nuint*)(zng + 0x28) = 0;
        *(nint*)(zng + 0x30) = 0x5566; // msg
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int ZngDeflateEnd(nint zng)
    {
        _zngCalls++;
        *(nint*)(zng + 0x30) = 0x7788; // msg
        return 0;
    }

    private static (int Level, int Method, int WindowBits, int MemLevel, int Strategy) _deflateArgs;
    private static int _zngDeflateInitResult;

    /// <summary>
    /// Zlib's deflate family, on stand-ins for the game's zlib and a zlib-ng of the test's own: a stream the game
    /// initializes gets a bridge seeded from its buffers, zlib-ng sees the game's arguments, and each call's buffers are
    /// lent to it and written back (totals cut to the game's 32 bits); a failed init leaves no bridge; a stream that is
    /// not ours, or that carries an inflate's bridge, is the game's own; the end frees the bridge; a family is hooked whole
    /// or not at all.
    /// </summary>
    [Fact]
    public void DeflateStreamsAreLentToZlibNg()
    {
        var page = ExecutablePage();
        nint init2 = page, deflate = page + 64, reset = page + 128, end = page + 192;
        var stream = (byte*)NativeMemory.AllocZeroed(0x58); // the game's z_stream, laid out as in the inflate test
        var other = (byte*)NativeMemory.AllocZeroed(0x58);
        var input = (byte*)NativeMemory.AllocZeroed(4);
        var output = (byte*)NativeMemory.AllocZeroed(8);
        var foreign = (byte*)NativeMemory.AllocZeroed(0x80); // a bridge of the inflate family's, in the test's memory
        Patches.Owner = "Signatures.Tests";
        try
        {
            // The game's zlib, each stand-in answering with a number of its own: the test sees who answered
            var k = 0;
            foreach (var at in new[] { init2, deflate, reset, end })
                Put(at, Answering(-99 - k++));
            var init = (delegate* unmanaged<nint, int, int, int, int, int, byte*, int, int>)init2; // deflateInit2_(strm, level, method, windowBits, memLevel, strategy, version, stream_size)
            var run = (delegate* unmanaged<nint, int, int>)deflate;
            fixed (byte* version = "1.2.8"u8, later = "2.0.1"u8)
                Assert.Equal(-99, init((nint)stream, -1, 8, 15, 8, 0, version, 0x58)); // unhooked: the stand-ins

            var zng = new Dictionary<string, nint>
            {
                ["zng_deflateInit2"] = (nint)(delegate* unmanaged<nint, int, int, int, int, int, int>)&ZngDeflateInit2,
                ["zng_deflate"] = (nint)(delegate* unmanaged<nint, int, int>)&ZngDeflate,
                ["zng_deflateReset"] = (nint)(delegate* unmanaged<nint, int>)&ZngDeflateReset,
                ["zng_deflateEnd"] = (nint)(delegate* unmanaged<nint, int>)&ZngDeflateEnd,
            };
            Perf.State = new PerfState { z_deflate_init2 = init2, z_deflate = deflate, z_deflate_reset = reset, z_deflate_end = end };
            Assert.Equal((PerfFeature)0, Perf.Zlib.Install(name => name == "zng_deflateEnd" ? 0 : zng.GetValueOrDefault(name), ref Perf.State)); // zlib-ng without an end: that family stays the game's own, whole
            fixed (byte* version = "1.2.8"u8)
                Assert.Equal(-99, init((nint)stream, -1, 8, 15, 8, 0, version, 0x58));
            Assert.Equal(PerfFeature.Zlib, Perf.Zlib.Install(zng.GetValueOrDefault, ref Perf.State));

            fixed (byte* version = "1.2.8"u8, later = "2.0.1"u8)
            {
                // The game's own checks on a stream it is asked to initialize
                Assert.Equal(-99, init((nint)other, 6, 8, 15, 8, 0, later, 0x58)); // another major version: the game's own call
                Assert.Equal(-99, init((nint)other, 6, 8, 15, 8, 0, version, 0x50)); // ...as with a stream of another size
                Assert.Equal(0, *(nint*)(other + 0x28));

                *(nint*)(stream + 0x00) = (nint)input; // next_in
                *(uint*)(stream + 0x08) = 3; // avail_in
                *(nint*)(stream + 0x10) = (nint)output; // next_out
                *(uint*)(stream + 0x18) = 8; // avail_out
                Assert.Equal(0, init((nint)stream, 6, 8, 15, 8, 0, version, 0x58)); // through zlib-ng now
                Assert.Equal((6, 8, 15, 8, 0), _deflateArgs); // with the game's arguments
                var bridge = *(nint*)(stream + 0x28); // state: the bridge
                Assert.NotEqual(0, bridge);
                Assert.Equal(0x484F49345A4E4731UL, *(ulong*)bridge); // its magic, "HOI4ZNG1"
                Assert.Equal((nint)stream, *(nint*)(bridge + 8)); // the stream it belongs to...
                Assert.Equal(1, *(int*)(bridge + 0x10)); // ...a deflate's
                Assert.Equal((nint)input, *(nint*)(bridge + 0x18)); // zlib-ng's stream seeded with what the game set
                Assert.Equal(3u, *(uint*)(bridge + 0x20));

                Assert.Equal(4, run((nint)stream, 4)); // what zlib-ng made of the call
                Assert.Equal((nint)input + 1, *(nint*)(stream + 0x00)); // one byte read...
                Assert.Equal(2u, *(uint*)(stream + 0x08));
                Assert.Equal((nint)output + 1, *(nint*)(stream + 0x10)); // ...one written
                Assert.Equal(7u, *(uint*)(stream + 0x18));
                Assert.Equal(0x5A, output[0]);
                Assert.Equal(1u, *(uint*)(stream + 0x0C)); // the totals as the game's zlib keeps them, 32 bit
                Assert.Equal(3u, *(uint*)(stream + 0x1C));
                Assert.Equal(64, *(int*)(stream + 0x48)); // data_type
                Assert.Equal(0xDEADBEEFu, *(uint*)(stream + 0x4C)); // adler
                Assert.Equal(0, *(nint*)(stream + 0x20)); // msg

                *(uint*)(stream + 0x0C) = 5;
                Assert.Equal(0, ((delegate* unmanaged<nint, int>)reset)((nint)stream)); // a reset leaves the buffers alone, and hands zlib-ng's totals back
                Assert.Equal(0u, *(uint*)(stream + 0x0C));
                Assert.Equal(0x5566, *(nint*)(stream + 0x20));
                Assert.Equal((nint)input + 1, *(nint*)(stream + 0x00));

                // Not ours: a stream the game initialized itself, and one carrying an inflate family's bridge: the game's own calls
                Assert.Equal(-100, run((nint)other, 0));
                Assert.Equal(-101, ((delegate* unmanaged<nint, int>)reset)((nint)other));
                *(ulong*)foreign = 0x484F49345A4E4731UL;
                *(nint*)(foreign + 8) = (nint)other;
                *(int*)(foreign + 0x10) = 0; // an inflate's
                *(nint*)(other + 0x28) = (nint)foreign;
                Assert.Equal(-100, run((nint)other, 0));
                Assert.Equal(-102, ((delegate* unmanaged<nint, int>)end)((nint)other)); // and not freed by us
                Assert.Equal((nint)foreign, *(nint*)(other + 0x28));
                *(nint*)(other + 0x28) = 0;

                Assert.Equal(0, ((delegate* unmanaged<nint, int>)end)((nint)stream)); // the end frees the bridge
                Assert.Equal(0, *(nint*)(stream + 0x28));
                Assert.Equal(0x7788, *(nint*)(stream + 0x20));
                Assert.Equal(-100, run((nint)stream, 0)); // what is left of the stream is the game's zlib's business

                // A failed init: no bridge stays in the stream, and zlib-ng's answer and message are the game's
                _zngDeflateInitResult = -5;
                Assert.Equal(-5, init((nint)other, 1, 8, 15, 9, 1, version, 0x58));
                Assert.Equal((1, 8, 15, 9, 1), _deflateArgs);
                Assert.Equal(0, *(nint*)(other + 0x28));
                Assert.Equal(0x2A2A, *(nint*)(other + 0x20));
                Assert.Equal(-100, run((nint)other, 0));
                _zngDeflateInitResult = 0;
            }
        }
        finally
        {
            Patches.Revert("Signatures.Tests.Deflate");
            Patches.Revert("Signatures.Tests");
            Patches.Owner = null;
            Perf.State = default;
            foreach (var block in new[] { stream, other, input, output, foreign })
                NativeMemory.Free((void*)block);
            _ = VirtualFree(page, 0, 0x8000);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetProcAddress(nint module, [MarshalAs(UnmanagedType.LPStr)] string name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualProtect(nint address, nint size, uint newProtect, out uint oldProtect);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateFileW(ushort* name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(nint file, int infoClass, void* information, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
