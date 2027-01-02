using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The motorization need's searches on paper: the record search finds what the game's finds, and the target's mode is the game's own halving's answer.</summary>
public unsafe class SupplyMotorSearchTests
{
    /// <summary>A list header (the array, room, the count at +0x0C) over the given records of 40 bytes, keyed by two ints.</summary>
    private static byte* List(byte* data, int count)
    {
        var list = (byte*)NativeMemory.AllocZeroed(0x10);
        *(nint*)list = (nint)data;
        *(int*)(list + 0x0C) = count;
        return list;
    }

    [Fact]
    public void TheSearchFindsTheRecordOfTwoKeysAsTheGameDoes()
    {
        var random = new Random(3);
        int* key = stackalloc int[2];
        for (var round = 0; round < 3000; round++)
        {
            var count = random.Next(0, 40);
            var records = (byte*)NativeMemory.AllocZeroed((nuint)(Math.Max(1, count) * 40));
            var keys = new (int A, int B)[count];
            for (var i = 0; i < count; i++)
            {
                // Sorted keys with repeats, from the whole range including the least and the greatest.
                var a = i == 0 ? random.Next(-3, 3) : keys[i - 1].A + random.Next(0, 3);
                var b = i == 0 || a != keys[i - 1].A ? random.Next(-3, 3) : keys[i - 1].B + random.Next(0, 3);
                keys[i] = (a, b);
                *(int*)(records + i * 40) = a;
                *(int*)(records + i * 40 + 4) = b;
                records[i * 40 + 39] = (byte)(i + 1);
            }
            var list = List(records, count);
            var end = records + count * 40L;
            // Every record's own key is found; a key between two records is the end.
            for (var i = 0; i < count; i++)
            {
                key[0] = keys[i].A;
                key[1] = keys[i].B;
                var hit = SupplyMotorSearch.Search(list, key);
                Assert.Equal(keys[i], (*(int*)hit, *(int*)(hit + 4)));
                Assert.NotEqual((nint)end, (nint)hit);
            }
            for (var i = 0; i < 4; i++)
            {
                key[0] = random.Next(-5, 10);
                key[1] = random.Next(-5, 10);
                var hit = SupplyMotorSearch.Search(list, key);
                var there = false;
                for (var k = 0; k < count; k++) there |= keys[k] == (key[0], key[1]);
                Assert.Equal(there, hit != end);
            }
        }
        // The extremes: the least int and the greatest are in the order of the game's signed compares.
        var edge = (byte*)NativeMemory.AllocZeroed(3 * 40);
        *(int*)edge = int.MinValue;
        *(int*)(edge + 4) = int.MinValue;
        *(int*)(edge + 40) = int.MinValue;
        *(int*)(edge + 44) = -1;
        *(int*)(edge + 80) = int.MaxValue;
        *(int*)(edge + 84) = int.MaxValue;
        var edges = List(edge, 3);
        int* wanted = stackalloc int[2];
        wanted[0] = int.MinValue; wanted[1] = -1;
        Assert.Equal((nint)(edge + 40), (nint)SupplyMotorSearch.Search(edges, wanted));
        wanted[1] = int.MinValue;
        Assert.Equal((nint)edge, (nint)SupplyMotorSearch.Search(edges, wanted));
        wanted[0] = int.MaxValue; wanted[1] = int.MaxValue;
        Assert.Equal((nint)(edge + 80), (nint)SupplyMotorSearch.Search(edges, wanted));
        wanted[0] = int.MinValue; wanted[1] = 0;                                        // between the least pair and the greatest: not there
        Assert.Equal((nint)(edge + 120), (nint)SupplyMotorSearch.Search(edges, wanted));
    }

    [Fact]
    public void ThePackedKeysOrderAsTwoSignedInts()
    {
        Assert.True(SupplyMotorSearch.Pack(-1, 5) < SupplyMotorSearch.Pack(0, -5));
        Assert.True(SupplyMotorSearch.Pack(3, -1) < SupplyMotorSearch.Pack(3, 0));
        Assert.True(SupplyMotorSearch.Pack(int.MinValue, int.MaxValue) < SupplyMotorSearch.Pack(int.MinValue + 1, int.MinValue));
        Assert.Equal(SupplyMotorSearch.Pack(7, 9), SupplyMotorSearch.Pack(7, 9));
    }

    /// <summary>The game's own halving over the pairs: a "less" answer keeps the middle in the range when its length is even.</summary>
    private static byte Game(byte* list, uint target, int targetIndex, int* tags)
    {
        var data = *(byte**)list;
        var count = *(int*)(list + 0x0C);
        var end = data + count * 8L;
        if (count > 0)
        {
            nint length = count;
            while (true)
            {
                var half = length >> 1;
                var middle = data + half * 8;
                var tag = *(uint*)middle;
                if (tag != target && (tag == 0 ? 0 : tags[(int)tag]) < targetIndex) data = middle + (length & 1) * 8;
                length = half;
                if (half == 0) break;
            }
        }
        if (data == end) return 0;
        var found = *(uint*)data;
        return target == found || targetIndex >= (found == 0 ? 0 : tags[(int)found]) ? data[4] : (byte)0;
    }

    [Fact]
    public void TheTargetSModeIsTheGameSHalvingSAnswer()
    {
        var random = new Random(5);
        int[] table = new int[64];
        for (var t = 1; t < table.Length; t++) table[t] = Math.Max(0, t - 3) / 2 + 1;  // every two tags one country; the tags 1 to 3 the country 1
        fixed (int* tags = table)
        {
            for (var round = 0; round < 4000; round++)
            {
                var count = random.Next(0, 30);
                var pairs = (byte*)NativeMemory.AllocZeroed((nuint)(Math.Max(1, count) * 8));
                var last = 0;
                for (var i = 0; i < count; i++)
                {
                    // In the order of the countries' indices, several tags of one country in any order.
                    var tag = Math.Min(63, last == 0 ? random.Next(0, 3) : last + random.Next(0, 3));
                    last = tag;
                    *(uint*)(pairs + i * 8) = (uint)tag;
                    pairs[i * 8 + 4] = (byte)random.Next(0, 4);
                }
                var list = List(pairs, count);
                var target = (uint)random.Next(0, 66);
                var targetIndex = target == 0 ? 0 : target >= table.Length ? 99 : table[target];
                Assert.Equal(Game(list, target, targetIndex, tags), SupplyMotorSearch.Mode(list, target, targetIndex, tags));
            }
        }
    }

    [Fact]
    public void TheNeedAndItsSearchAreFoundAtTheirBeginningsInTheInstalledGame()
    {
        var game = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        Assert.Equal(0x12A3470, game.FindAll(Performance.Signatures.SupplyMotorSearch, 1)[0] - game.Base);
        var at = game.FindAll(Performance.Signatures.SupplyMotorNeed, 1)[0];
        Assert.Equal(0x12C4060, at - game.Base);
        var (system, factor) = SupplyMotorSearch.Parts(at);
        Assert.Equal(0x3D8, system);
        Assert.Equal(0x19E18C0, factor - game.Base);
    }
}
