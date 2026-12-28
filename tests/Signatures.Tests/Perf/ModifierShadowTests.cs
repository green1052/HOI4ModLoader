using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;
using Reloaded.Hooks.Definitions;

namespace Signatures.Tests.Perf;

/// <summary>
/// A modifier's value on made-up data: the game's own function against the scan and the shadow, when a shadow
/// answers, what is remembered of the definitions, and where in the installed game the definitions and the owned
/// DLC are read and the country's modifier is named.
/// </summary>
[Collection("Patches")] // with every other class that hooks through Patches: they share its bookkeeping
public unsafe class ModifierShadowTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    private static uint _owned;
    [UnmanagedCallersOnly] private static uint Owned() => _owned;

    /// <summary>A slot holding a database of 0x3000 definitions, and a slot holding the function giving the owned DLC.</summary>
    private sealed class World : IDisposable
    {
        private readonly nint _memory = (nint)NativeMemory.AllocZeroed(16 + 0x3000 * 0x78);
        internal readonly ModifierShadow.DefinitionFlags Flags;
        internal byte* Database => (byte*)(_memory + 16);

        internal World()
        {
            *(nint*)_memory = _memory + 16;
            *(nint*)(_memory + 8) = (nint)(delegate* unmanaged<uint>)&Owned;
            Flags = new ModifierShadow.DefinitionFlags { Database = (byte*)_memory, Dlc = (byte*)(_memory + 8) };
        }

        internal void Define(uint id, bool kept, uint needed)
        {
            *(uint*)(Database + id * 0x78L + 0x60) = kept ? 1u << 4 : 0u;
            *(uint*)(Database + id * 0x78L + 0x68) = needed;
        }

        /// <summary>Points the function's slot at nothing: the game then lets every value count.</summary>
        internal void NoFunction() => *(nint*)(_memory + 8) = 0;
        internal void FunctionAgain() => *(nint*)(_memory + 8) = (nint)(delegate* unmanaged<uint>)&Owned;
        internal void NoDatabase() => *(nint*)_memory = 0;
        public void Dispose() => NativeMemory.Free((void*)_memory);
    }

    /// <summary>
    /// What the game gives for an id in a sorted modifier: the first entry whose id is not below it, when it is the
    /// wanted one, with its definition's say (the DLC owned, the value kept to 0..100000); else 0.
    /// </summary>
    private static long GameValue(byte* modifier, uint id, World world)
    {
        var count = *(int*)(modifier + 0x0C);
        var entries = *(byte**)modifier;
        if (count <= 0 || entries == null) return 0;
        var i = 0;
        while (i < count && *(uint*)(entries + 16L * i) < id) i++;
        if (i == count || *(uint*)(entries + 16L * i) != id) return 0;
        var definition = world.Database + id * 0x78L;
        var needed = *(uint*)(definition + 0x68);
        var function = *(nint*)(world.Flags.Dlc);
        // As the game has it: with no function, no DLC is owned.
        if (needed != 0 && ((function != 0 ? _owned : 0u) & needed) == 0) return 0;
        var value = *(long*)(entries + 16L * i + 8);
        return ((*(uint*)(definition + 0x60) >> 4) & 1) != 0 ? Math.Clamp(value, 0, 100000L) : value;
    }

    /// <summary>A modifier of (id, value) entries, sorted, with a byte of padding of their own.</summary>
    private static nint Modifier((uint Id, long Value)[] entries, Random random)
    {
        var memory = (nint)NativeMemory.AllocZeroed((nuint)(16 + Math.Max(entries.Length, 1) * 16));
        *(nint*)memory = memory + 16;
        *(int*)(memory + 8) = entries.Length;
        *(int*)(memory + 0x0C) = entries.Length;
        for (var i = 0; i < entries.Length; i++)
        {
            *(uint*)(memory + 16 + 16L * i) = entries[i].Id;
            *(uint*)(memory + 16 + 16L * i + 4) = (uint)random.Next();
            *(long*)(memory + 16 + 16L * i + 8) = entries[i].Value;
        }
        return memory;
    }

    private static (uint Id, long Value)[] Entries(Random random, int count)
    {
        // Mostly ids the shadow covers, some above what it remembers.
        var ids = new SortedSet<uint>();
        while (ids.Count < count) ids.Add((uint)random.Next(0, random.Next(10) < 9 ? 1000 : 9000));
        return ids.Select(id => (id, (long)random.Next(-300000, 300000))).ToArray();
    }

    [Fact]
    public void TheValueIsWhatTheGameGivesWhetherOrNotAShadowAnswers()
    {
        using var world = new World();
        var table = new ModifierShadow.ShadowTable();
        var random = new Random(120);
        try
        {
            for (var round = 0; round < 400; round++)
            {
                var entries = Entries(random, random.Next(0, 70));
                var modifier = Modifier(entries, random);
                try
                {
                    world.Flags.Forget();                                     // the definitions are made over each round; in the game they never change
                    foreach (var (id, _) in entries) world.Define(id, random.Next(4) == 0, (uint)random.Next(8));
                    _owned = (uint)random.Next(16);
                    if (round % 3 != 0) table.Publish(modifier);

                    long Ask(uint id)
                    {
                        Assert.True(table.Lookup((byte*)modifier, id, world.Flags, out var value));
                        return value;
                    }
                    // Every id in it, its neighbours, and absent ones inside and outside its range.
                    var asked = entries.Select(e => e.Id).Concat(entries.SelectMany(e => new[] { e.Id - 1, e.Id + 1 })).Concat(entries.Select(_ => (uint)random.Next(0, 10000))).Append(uint.MaxValue);
                    foreach (var id in asked) Assert.Equal(GameValue((byte*)modifier, id, world), Ask(id));
                    Assert.Equal(0, Ask(0x8000_0000));

                    if (round % 3 == 1)
                    {
                        table.Invalidate(modifier);
                        foreach (var (id, _) in entries) Assert.Equal(GameValue((byte*)modifier, id, world), Ask(id));
                    }
                    if (round % 7 == 0) table.Forget();
                }
                finally
                {
                    table.Invalidate(modifier);                               // as the game's destructor does before the modifier's memory goes
                    NativeMemory.Free((void*)modifier);
                }
            }
        }
        finally { table.Dispose(); }
    }

    /// <summary>The game's halving as its code has it: half of what is left is looked at, and taken with the odd rest's last one when its id is below the wanted one.</summary>
    private static long Halving(byte* entries, int count, uint id)
    {
        var at = 0;
        for (var rest = count; rest != 0; rest >>= 1)
        {
            var half = rest >> 1;
            if (*(uint*)(entries + 16L * (at + half)) < id) at += half + (rest & 1);
        }
        return at == count || id < *(uint*)(entries + 16L * at) ? 0 : *(long*)(entries + 16L * at + 8);
    }

    [Fact]
    public void AShadowSaysWhichIdsThereAreAndWhereAndReadsTheValuesAsTheyAreNow()
    {
        using var world = new World();
        var table = new ModifierShadow.ShadowTable();
        var random = new Random(5);
        // The ids on both sides of a word's edge, and the last one the shadow covers.
        var entries = new uint[] { 5, 20, 63, 64, 65, 128, 200, 300, 400, 500, 600, 8191 }.Select(id => (id, (long)id * 1000)).ToArray();
        var modifier = Modifier(entries, random);
        var other = Modifier(entries, random);
        try
        {
            foreach (var (id, _) in entries) world.Define(id, false, 0);
            table.Publish(modifier);
            long Ask(nint m, uint id)
            {
                Assert.True(table.Lookup((byte*)m, id, world.Flags, out var value));
                return value;
            }
            var data = (byte*)*(nint*)modifier;

            // A value changed in place is read as it is now: the shadow only says that an id is there, and where.
            *(long*)(data + 16L * 3 + 8) = 777777;
            Assert.Equal(777777, Ask(modifier, 64));
            Assert.Equal(63000, Ask(modifier, 63));
            Assert.Equal(8191000, Ask(modifier, 8191));                      // the last id the shadow covers
            Assert.Equal(0, Ask(modifier, 21));                               // not there
            Assert.Equal(0, Ask(modifier, 4));
            Assert.Equal(0, Ask(modifier, 8190));
            Assert.Equal(0, Ask(modifier, 8192));                             // above what the shadow covers, and not there

            // An id swapped in behind the shadow's back is missed until the shadow is forgotten. This is why every change of a modifier forgets its shadow.
            *(uint*)(data + 16L * 5) = 127;                                  // entry 5 held 128; still sorted
            Assert.Equal(0, Ask(modifier, 127));
            Assert.Equal(0, Ask(modifier, 128));                              // its place holds another id now: the game's own search answers
            table.Invalidate(modifier);
            Assert.Equal(128000, Ask(modifier, 127));
            Assert.Equal(0, Ask(modifier, 128));
            table.Invalidate(modifier);                                       // once more: nothing to forget
            Assert.Equal(128000, Ask(modifier, 127));

            // Other entries, or another size: not the modifier it was made of, and the game's own search answers.
            *(uint*)(data + 16L * 5) = 128;
            *(long*)(data + 16L * 3 + 8) = 111;
            table.Publish(modifier);
            *(nint*)modifier = *(nint*)other;
            Assert.Equal(64000, Ask(modifier, 64));
            *(nint*)modifier = (nint)data;
            *(int*)(modifier + 0x0C) = 11;
            Assert.Equal(111, Ask(modifier, 64));
            *(int*)(modifier + 0x0C) = 12;
            Assert.Equal(111, Ask(modifier, 64));
            table.Forget();
            Assert.Equal(111, Ask(modifier, 64));
            Assert.True(table.Lookup((byte*)other, 64, world.Flags, out var none));
            Assert.Equal(64000, none);                                     // no shadow of its own
            table.Invalidate(0);
            table.Publish(0);                                              // nothing: no shadow, and no fault

            // Entries that were not sorted: no shadow answers, and the game's own halving does, whatever the order.
            for (var round = 0; round < 200; round++)
            {
                var mixed = Entries(random, random.Next(9, 60));
                random.Shuffle(mixed);
                var m = Modifier(mixed, random);
                try
                {
                    table.Publish(m);
                    foreach (var (id, _) in mixed.Where(e => e.Id >= mixed[0].Id && e.Id <= mixed[^1].Id)) Assert.Equal(Halving((byte*)*(nint*)m, mixed.Length, id), Ask(m, id));
                }
                finally
                {
                    table.Invalidate(m);
                    NativeMemory.Free((void*)m);
                }
            }
        }
        finally
        {
            NativeMemory.Free((void*)modifier);
            NativeMemory.Free((void*)other);
            table.Dispose();
        }
    }

    [Fact]
    public void WhatTheDefinitionsSayIsRememberedUntilTheDatabaseTheFunctionOrTheOwnedOnesChange()
    {
        using var world = new World();
        var flags = world.Flags;
        world.Define(1, kept: true, 0);
        world.Define(2, kept: false, 2);
        world.Define(3, kept: false, 1);
        world.Define(4, kept: true, 4);
        world.Define(0x3000 - 1, kept: true, 0);
        _owned = 0b0111;
        Assert.True(flags.Apply(1, -5, out var value));
        Assert.Equal(0, value);                                            // kept to 0..100000
        Assert.True(flags.Apply(1, 250000, out value));
        Assert.Equal(100000, value);
        Assert.True(flags.Apply(1, 77777, out value));
        Assert.Equal(77777, value);
        Assert.Equal(0x83, flags.Flag(1));                                  // remembered: filled, counts, kept
        Assert.True(flags.Apply(2, 500, out value));
        Assert.Equal(500, value);                                          // DLC 2 owned
        Assert.Equal(0x85, flags.Flag(2));                                  // filled, counts, needs a DLC
        Assert.True(flags.Apply(3, 500, out value));
        Assert.Equal(500, value);
        Assert.True(flags.Apply(4, -9, out value));
        Assert.Equal(0, value);                                            // owned and kept
        Assert.Equal(0x87, flags.Flag(4));

        // DLC 2 and 4 no longer owned: what needs none is not asked again, what was remembered under the old owned ones is gone.
        _owned = 0b0001;
        Assert.True(flags.Apply(1, 77777, out value));
        Assert.Equal(77777, value);
        Assert.Equal(0x83, flags.Flag(1));
        Assert.True(flags.Apply(3, 500, out value));
        Assert.Equal(500, value);
        Assert.Equal(0x85, flags.Flag(3));
        Assert.Equal(0, flags.Flag(1));
        Assert.Equal(0, flags.Flag(2));
        Assert.True(flags.Apply(2, 500, out value));
        Assert.Equal(0, value);
        Assert.True(flags.Apply(4, 500, out value));
        Assert.Equal(0, value);

        // No function behind the slot: no DLC is owned, as in the game. Back with DLC 2 owned: its values count again, DLC 4's do not.
        world.NoFunction();
        Assert.True(flags.Apply(2, 500, out value));
        Assert.Equal(0, value);
        Assert.True(flags.Apply(4, 500, out value));
        Assert.Equal(0, value);
        Assert.False(flags.Allowed(2));
        Assert.True(flags.Apply(1, 77777, out value));
        Assert.Equal(77777, value);                                        // needs no DLC
        _owned = 0b0010;
        world.FunctionAgain();
        Assert.True(flags.Apply(2, 500, out value));
        Assert.Equal(500, value);
        Assert.True(flags.Apply(4, 500, out value));
        Assert.Equal(0, value);

        Assert.True(flags.Allowed(1));
        Assert.True(flags.Allowed(2));
        Assert.False(flags.Allowed(4));
        Assert.True(flags.Allowed(0x500));                                 // nothing remembered of it: its (empty) definition says yes
        Assert.True(flags.Fresh(2, 0x85));                                 // what was just said of it
        Assert.False(flags.Fresh(4, 0x87));                                // what was said of it while DLC 4 was owned
        Assert.Equal(0, flags.Flag(0x3000));                                // above what is remembered
        Assert.True(flags.Apply(0x3000 - 1, 250000, out value));            // at the edge of it
        Assert.Equal(100000, value);

        flags.Forget();
        Assert.Equal(0, flags.Flag(1));
        Assert.True(flags.Allowed(1));

        // No database: nothing can be said of a value, and every one counts.
        world.NoDatabase();
        Assert.False(flags.Apply(1, 5, out _));
        Assert.True(flags.Allowed(1));
        Assert.False(new ModifierShadow.DefinitionFlags().Apply(1, 5, out _));
        Assert.True(new ModifierShadow.DefinitionFlags().Allowed(1));
    }

    [Fact]
    public void TwoPointersAnIntAByteAndTwoScalesPassThroughAHook()
    {
        // The shape of the scaled copy: a + b + c + d + e + f, the byte fourth and the two scales from the stack.
        byte[] sum = [0x45, 0x0F, 0xB6, 0xC9, 0x48, 0x89, 0xC8, 0x48, 0x03, 0xC2, 0x41, 0x03, 0xC0, 0x41, 0x03, 0xC1, 0x48, 0x03, 0x44, 0x24, 0x28, 0x48, 0x03, 0x44, 0x24, 0x30, 0xC3];
        var code = Kernel.Executable(sum);
        var call = (delegate* unmanaged<nint, nint, int, byte, long, long, nint>)code;
        Assert.Equal((nint)21, call(1, 2, 3, 4, 5, 6));
        var previous = Patches.Owner;
        Patches.Owner = "modifier shadow test";
        try
        {
            IHook<ModifierShadow.CopyFn>? hook = null;
            hook = Patches.Hook<ModifierShadow.CopyFn>(code, (a, b, c, d, e, f) => hook!.OriginalFunction(a, b, c, d, e, f) + 1);
            Assert.Equal((nint)22, call(1, 2, 3, 4, 5, 6));
            hook.Disable();
            Assert.Equal((nint)21, call(1, 2, 3, 4, 5, 6));
        }
        finally
        {
            Patches.Revert("modifier shadow test");
            Patches.Owner = previous;
        }
    }

    [Fact]
    public void TheGameReadsTheDefinitionsAndTheOwnedOnesThroughTwoSlotsAndNamesTheModifierBeforeAskingIt()
    {
        var image = Game.Value;
        var value = image.FindAll(Performance.Signatures.ModifierGetValue)[0];
        Assert.Equal(value, image.Function(value).Begin);
        var (database, dlc) = ModifierShadow.Slots(image, value);
        Assert.NotEqual(database, dlc);
        var calculate = image.FindAll(Performance.Signatures.CountryCalcModifier)[0];
        Assert.Equal(0x5B8, ModifierShadow.ModifierAt(calculate, value, image.FindAll(Performance.Signatures.ModifierClear)[0]));
        // What the definitions are read with: an entry of 0x78 bytes, its DLC at +0x68 and its flags at +0x60 (bit 4), and 100000.
        var code = new ReadOnlySpan<byte>((void*)value, 0x110);
        foreach (var opcode in new byte[][] { [0x4C, 0x6B, 0xF0, 0x78], [0x41, 0x39, 0x7C, 0x0E, 0x68], [0x41, 0x8B, 0x4C, 0x0E, 0x60], [0xC1, 0xE9, 0x04, 0xF6, 0xC1, 0x01], [0xB9, 0xA0, 0x86, 0x01, 0x00] })
            Assert.True(code.IndexOf(opcode) >= 0, Convert.ToHexString(opcode));
    }
}
