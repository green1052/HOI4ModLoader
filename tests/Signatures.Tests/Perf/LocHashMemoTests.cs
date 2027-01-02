using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The localisation's lookup by hash on made-up tables: the remembered place is taken again only while it is where
/// the game's halvings land, so every ask gives what the game's own lookup gives, before and after the table changes;
/// the halvings and the neighbours' test are checked against a plain model. Also where the installed game keeps the
/// buffer's slot, and the hook's shape against native stubs.
/// </summary>
[Collection("Patches")] // with every other class that hooks through Patches: they share its bookkeeping
public unsafe class LocHashMemoTests
{
    /// <summary>A localisation object over a sorted table of entries, and the slot holding its buffer.</summary>
    private sealed class Table : IDisposable
    {
        private readonly nint _self = (nint)NativeMemory.AllocZeroed(0x40), _buffer = (nint)NativeMemory.AllocZeroed(0x100), _slot = (nint)NativeMemory.AllocZeroed(8);
        internal readonly LocHashMemo.Entry* Data;
        internal readonly int Room;
        private int _count;

        internal Table(Random random, int count, int room)
        {
            Room = room;
            Data = (LocHashMemo.Entry*)NativeMemory.AllocZeroed((nuint)room * 16);
            ulong hash = 0;
            for (var i = 0; i < count; i++)
            {
                hash += random.Next(0, 3) == 0 ? 0UL : (ulong)random.Next(1, 5); // sorted, with hashes met more than once
                Data[i].Hash = hash;
                Data[i].Offset = random.Next(-2000, 4000);
            }
            Count = count;
            *(nint*)(_self + 0x20) = (nint)Data;
            *(nint*)(_slot + 0) = _buffer;
            *(nint*)(_buffer + 0x20) = 0x1000; // the text's place in the buffer
        }

        internal int Count { get => _count; set => *(int*)(_self + 0x2C) = _count = value; }
        internal nint Self => _self;
        internal nint Slot => _slot;

        /// <summary>The game's own removal: the entries after <paramref name="at"/> moved one down, the count one less.</summary>
        internal void Remove(int at)
        {
            Buffer.MemoryCopy(Data + at + 1, Data + at, (nuint)(Count - at - 1) * 16, (nuint)(Count - at - 1) * 16);
            Count--;
        }

        public void Dispose()
        {
            NativeMemory.Free((void*)_self);
            NativeMemory.Free((void*)_buffer);
            NativeMemory.Free((void*)_slot);
            NativeMemory.Free(Data);
        }
    }

    /// <summary>The game's lookup, from its code.</summary>
    private static nint Game(Table table, ulong hash)
    {
        var count = table.Count;
        if (count == 0) return 0;
        var data = table.Data;
        var place = 0;
        if (count > 0)
        {
            var left = count;
            while (left > 0)
            {
                var half = left >> 1;
                if (data[place + half].Hash < hash) { place += half + 1; left -= half + 1; }
                else left = half;
            }
        }
        else place = 0;
        return place != count && data[place].Hash == hash ? 0x1000 + data[place].Offset : 0;
    }

    /// <summary>A plain model of the first entry not below a hash: the first whose hash is at least it, the count without one.</summary>
    private static int Model(LocHashMemo.Entry* data, int count, ulong hash)
    {
        var i = 0;
        while (i < count && data[i].Hash < hash) i++;
        return i;
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(7, 3)]
    [InlineData(100, 4)]
    [InlineData(1000, 5)]
    [InlineData(1023, 6)]
    public void EveryAskGivesWhatTheGamesLookupGives(int count, int seed)
    {
        var random = new Random(seed);
        using var table = new Table(random, count, count + 8);
        var memo = new Dictionary<(nint, ulong), int>();
        nint Original(nint self, ulong hash) => *(int*)(self + 0x2C) == 0 ? 0 : 0xBAD; // the game's own: null for a count of 0, a marker otherwise
        var hashes = Enumerable.Range(0, count).Select(i => table.Data[i].Hash).Append(ulong.MaxValue).Concat(Enumerable.Range(0, 20).Select(_ => (ulong)random.Next(0, count * 3))).ToArray();
        foreach (var repeat in new[] { 1, 2, 3 })
        {
            foreach (var hash in hashes) Assert.Equal(Game(table, hash), LocHashMemo.Find(memo, table.Self, hash, table.Slot, Original));
            Assert.Equal(hashes.Distinct().Count(), memo.Count);
        }
        // The table changes under the memo: every ask still gives what the game's lookup gives.
        while (table.Count > 0)
        {
            var at = random.Next(0, table.Count);
            table.Remove(at);
            foreach (var hash in hashes) Assert.Equal(Game(table, hash), LocHashMemo.Find(memo, table.Self, hash, table.Slot, Original));
        }
        // Nothing left, then a count gone wrong: the game's own both times.
        Assert.Equal(0, LocHashMemo.Find(memo, table.Self, 5, table.Slot, Original));
        table.Count = -1;
        Assert.Equal(0xBAD, LocHashMemo.Find(memo, table.Self, 5, table.Slot, Original));
    }

    [Fact]
    public void TheHalvingsAndTheNeighboursAgreeWithAModel()
    {
        var random = new Random(9);
        using var table = new Table(random, 300, 300);
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i <= table.Count; i++)
            {
                var hash = i == table.Count ? ulong.MaxValue : table.Data[i].Hash;
                var place = LocHashMemo.FirstNotBelow(table.Data, table.Count, hash);
                Assert.Equal(Model(table.Data, table.Count, hash), place);
                Assert.Equal(place == i, LocHashMemo.Lands(table.Data, table.Count, i, hash));
                Assert.False(LocHashMemo.Lands(table.Data, table.Count, -1, hash));
                Assert.False(LocHashMemo.Lands(table.Data, table.Count, table.Count + 1, hash));
            }
            Assert.Equal(0, LocHashMemo.FirstNotBelow(table.Data, 0, 7)); // an empty table's place
            table.Remove(random.Next(0, table.Count));
        }
    }

    [Fact]
    public void TheBufferSlotIsWhereTheInstalledGameHasIt()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = image.FindAll(Performance.Signatures.LocFindByHash)[0];
        var slot = LocHashMemo.Read(at);
        Assert.True(image.InData(slot, 8));
        Assert.Equal("488B05", Convert.ToHexString(new ReadOnlySpan<byte>((void*)(at + 0x6B), 3)));
        Assert.Equal("4963480848034820", Convert.ToHexString(new ReadOnlySpan<byte>((void*)(at + 0x72), 8))); // movsxd rcx,[r8+8]; add rcx,[rax+20h]
    }

    [Fact]
    public void TheLookupHookTakesItsTwoArgumentsFromNativeCode()
    {
        using var table = new Table(new Random(3), 40, 48);
        var stub = Kernel.Executable([0x33, 0xC0, 0xC3]); // the game's own, as a stub that finds nothing
        var previous = Patches.Owner;
        Patches.Owner = "loc hash memo test";
        try
        {
            var memo = new Dictionary<(nint, ulong), int>();
            var hook = Patches.Hook<LocHashMemo.FindFn>(stub, (self, hash) => LocHashMemo.Find(memo, self, hash, table.Slot, (s, h) => throw new Exception("an empty table")));
            var hash = table.Data[7].Hash;
            var wanted = 0x1000 + table.Data[7].Offset;
            Assert.Equal(wanted, ((delegate* unmanaged<nint, ulong, nint>)stub)(table.Self, hash));
            Assert.Equal(wanted, ((delegate* unmanaged<nint, ulong, nint>)stub)(table.Self, hash));
            Assert.Equal(0, ((delegate* unmanaged<nint, ulong, nint>)stub)(table.Self, ulong.MaxValue));
            hook.Disable();
        }
        finally
        {
            Patches.Revert("loc hash memo test");
            Patches.Owner = previous;
        }
    }
}
