using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The supply maps' insertion on paper: a key is found where the game's look finds it, a new one takes the empty bucket or shifts one entry on, and a full map is left alone.</summary>
public unsafe class SupplyMapTests
{
    private const int B = SupplyMap.Bucket;

    /// <summary>A map of eight buckets (a hash, a probe length, a key and a value in each), empty, with its most probe lengths and its load.</summary>
    private static byte* Map(byte maxProbe = 20, float load = 0.75f)
    {
        var buckets = (byte*)NativeMemory.AllocZeroed(8 * B);
        var map = (byte*)NativeMemory.AllocZeroed(0x20);
        *(nint*)(map + 8) = (nint)buckets;
        *(int*)(map + 0x14) = 7;
        map[0x18] = maxProbe;
        *(float*)(map + 0x1C) = load;
        return map;
    }

    private static void Put(byte* bucket, int hash, int probe, int key, long value)
    {
        *(uint*)bucket = (uint)hash;
        bucket[4] = (byte)probe;
        *(int*)(bucket + 8) = key;
        *(long*)(bucket + 0x10) = value;
    }

    private static (nint Bucket, byte Inserted) Emplace(byte* map, uint hash, int key, long value)
    {
        var result = stackalloc byte[16];
        int k = key;
        long v = value;
        SupplyMap.TryEmplace(map, result, hash, &k, &v);
        return (*(nint*)result, result[8]);
    }

    [Fact]
    public void ANewKeyTakesTheEmptyBucketOfItsPlaceAndIsFoundAgain()
    {
        var map = Map();
        var buckets = *(byte**)(map + 8);
        var first = Emplace(map, 3, 42, 7);
        Assert.Equal((nint)(buckets + 3 * B), first.Bucket);
        Assert.Equal(1, first.Inserted);
        Assert.Equal(3u, *(uint*)(byte*)first.Bucket);
        Assert.Equal(1, ((byte*)first.Bucket)[4]);
        Assert.Equal(42, *(int*)((byte*)first.Bucket + 8));
        Assert.Equal(7, *(long*)((byte*)first.Bucket + 0x10));
        Assert.Equal(1, *(int*)(map + 0x10));

        var again = Emplace(map, 11 & 7, 42, 99);          // the same place, another hash
        Assert.Equal(first.Bucket, again.Bucket);
        Assert.Equal(0, again.Inserted);
        Assert.Equal(7, *(long*)((byte*)first.Bucket + 0x10)); // found, not made over
        Assert.Equal(1, *(int*)(map + 0x10));

        var second = Emplace(map, 3, 43, 8);               // one place further on
        Assert.Equal((nint)(buckets + 4 * B), second.Bucket);
        Assert.Equal(2, ((byte*)second.Bucket)[4]);
        Assert.Equal(2, *(int*)(map + 0x10));
        var third = Emplace(map, 3, 44, 9);                // and one more
        Assert.Equal((nint)(buckets + 5 * B), third.Bucket);
        Assert.Equal(3, ((byte*)third.Bucket)[4]);
    }

    [Fact]
    public void ANewKeyShiftsOneEntryOnWhenTheBucketAfterItsStopIsFree()
    {
        var map = Map();
        var buckets = *(byte**)(map + 8);
        Put(buckets + 2 * B, 0, 2, 10, 100);
        Put(buckets + 3 * B, 0, 3, 11, 101);
        Put(buckets + 4 * B, 4, 1, 12, 102);  // an entry that belongs where it is
        *(int*)(map + 0x10) = 3;
        var made = Emplace(map, 2, 13, 103);
        Assert.Equal((nint)(buckets + 4 * B), made.Bucket); // the look stops before the shorter entry
        Assert.Equal(1, made.Inserted);
        Assert.Equal(3, ((byte*)made.Bucket)[4]);
        Assert.Equal(13, *(int*)((byte*)made.Bucket + 8));
        Assert.Equal(103, *(long*)((byte*)made.Bucket + 0x10));
        var shifted = buckets + 5 * B;
        Assert.Equal(4u, *(uint*)shifted);
        Assert.Equal(2, shifted[4]);
        Assert.Equal(12, *(int*)(shifted + 8));
        Assert.Equal(102, *(long*)(shifted + 0x10));
        Assert.Equal(4, *(int*)(map + 0x10));
        Assert.Equal(made.Bucket, (nint)SupplyMemo.Probe(map, 2, 13));
        Assert.Equal((nint)shifted, (nint)SupplyMemo.Probe(map, 4, 12));
    }

    [Fact]
    public void AFullMapOrALongProbeIsLeftToTheGame()
    {
        var map = Map(maxProbe: 3);
        var buckets = *(byte**)(map + 8);
        Put(buckets + 2 * B, 0, 2, 10, 100);
        Put(buckets + 3 * B, 0, 3, 11, 101);
        Put(buckets + 4 * B, 4, 1, 12, 102);
        *(int*)(map + 0x10) = 3;
        int key = 13;
        long value = 103;
        var result = stackalloc byte[16];
        Assert.True(SupplyMap.TryEmplace(map, result, 2, &key, &value));  // one shift, the probe of 3 still allowed
        map[0x18] = 2;
        key = 14;
        Assert.False(SupplyMap.TryEmplace(map, result, 2, &key, &value)); // a probe of 4 over the most: the game grows
        key = 12;
        Assert.True(SupplyMap.TryEmplace(map, result, 4, &key, &value));  // a key that is in the map is found first
        Assert.Equal(0, result[8]);
        Assert.Equal((nint)(buckets + 5 * B), *(nint*)result);

        var full = Map(load: 0.8f);
        *(int*)(full + 0x10) = 5;
        key = 1;
        Assert.False(SupplyMap.TryEmplace(full, result, 1, &key, &value)); // 6 over 8 is more than 0.8
        *(float*)(full + 0x1C) = 0.9f;
        Assert.True(SupplyMap.TryEmplace(full, result, 1, &key, &value));  // and less than 0.9
    }

    [Fact]
    public void AValueGoesToTheEndOfTheListWhileItHasRoom()
    {
        var data = (int*)NativeMemory.AllocZeroed(4 * 4);
        var list = (byte*)NativeMemory.AllocZeroed(0x18);
        *(nint*)list = (nint)data;
        *(int*)(list + 8) = 2; // room for two
        int value = 5;
        Assert.True(SupplyMap.TryPush(list, &value, out var place));
        Assert.Equal((nint)data, (nint)place);
        value = 6;
        Assert.True(SupplyMap.TryPush(list, &value, out place));
        Assert.Equal((nint)(data + 1), (nint)place);
        Assert.Equal(5, data[0]);
        Assert.Equal(6, data[1]);
        Assert.Equal(2, *(int*)(list + 0x0C));
        value = 7;
        Assert.False(SupplyMap.TryPush(list, &value, out place)); // full: the game makes room
        Assert.Equal(2, *(int*)(list + 0x0C));
    }

    [Fact]
    public void TheInsertionAndThePushAreFoundInTheInstalledGame()
    {
        var game = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        Assert.Equal(0x33ED70, SupplyMap.EmplaceOf(game) - game.Base);
        Assert.Equal(0x12E2F0, SupplyMap.PushOf(game) - game.Base);
    }
}
