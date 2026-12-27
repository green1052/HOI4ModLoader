using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The map's drawing on made-up data: the frustum culling against a plain model of the game's own arithmetic, the
/// radix sort against the runtime's sort, the shapes of both hooks, and the sort's own threads.
/// </summary>
[Collection("Patches")] // with every other class that hooks through Patches: they share its bookkeeping
public unsafe class MapRenderTests
{
    // ---- the frustum culling ----

    /// <summary>
    /// What the game hands a range's culling: 300 provinces with bounds, flags and province bytes, up to three cameras,
    /// and the two lists with their counts, all in unmanaged memory.
    /// </summary>
    private sealed class Scene : IDisposable
    {
        private const int Provinces = 300, BoundSize = 0xC0, ProvinceFlag = 0x1761;
        private readonly List<IntPtr> _blocks = [];
        private readonly byte* _cameras, _provinceBytes, _bounds, _flags, _system, _context;
        private readonly nint* _provincePointers, _boundPointers, _slots;
        private readonly int* _counts;
        private readonly MapRender.Visible* _visible;
        private readonly int* _extra;

        internal Scene(Random random, int cameras)
        {
            _cameras = Block(0x700);
            _provinceBytes = Block(ProvinceFlag + 2 + Provinces);
            _bounds = Block(Provinces * BoundSize);
            _flags = Block(Provinces);
            _system = Block(0x70);
            _context = Block(0x38);
            _provincePointers = (nint*)Block(Provinces * sizeof(nint));
            _boundPointers = (nint*)Block(Provinces * sizeof(nint));
            _slots = (nint*)Block(4 * sizeof(nint));
            _counts = (int*)Block(8);
            _visible = (MapRender.Visible*)Block(Provinces * 16);
            _extra = (int*)Block(Provinces * 4);

            // The cameras: the main one, and with a split view the second and the third where their flags say so.
            Camera(_cameras + 0x10, random);
            if (cameras > 1) _cameras[0x6F8] = _cameras[0x670] = 1;
            if (cameras == 3) _cameras[0x671] = 1;
            Camera(_cameras + 0x230, random);
            Camera(_cameras + 0x450, random);

            for (var i = 0; i < Provinces; i++)
            {
                _provincePointers[i] = (nint)(_provinceBytes + i);
                _provinceBytes[ProvinceFlag + i] = (byte)(random.Next(4) switch { 0 => 2, 1 => 5, 2 => 0, _ => 0x82 });
                var bound = _bounds + i * BoundSize;
                _boundPointers[i] = (nint)bound;
                var x = random.Next(3000);
                var z = random.Next(3000);
                var width = random.Next(10, 300);
                var height = random.Next(10, 300);
                *(int*)(bound + 0x88) = x;
                *(int*)(bound + 0x8C) = z;
                *(int*)(bound + 0x90) = width;
                *(int*)(bound + 0x94) = height;
                *(int*)(bound + 0xB8) = x + width / 2;
                *(int*)(bound + 0xBC) = z + height / 2;
                _flags[i] = (byte)(random.Next(256) & 0xE1); // bits 1 to 4 clear: the culling sets them
            }

            *(nint*)(_system + 0x68) = (nint)_provincePointers;
            *(nint*)(_system + 0x20) = (nint)_cameras;
            _slots[0] = (nint)_boundPointers;
            _slots[1] = (nint)_flags;
            _slots[2] = (nint)_visible;
            _slots[3] = (nint)_extra;
            *(nint*)(_context + 0x00) = (nint)_system;
            *(nint*)(_context + 0x08) = (nint)(_slots + 0);
            *(nint*)(_context + 0x10) = (nint)(_slots + 1);
            *(nint*)(_context + 0x18) = (nint)(_counts + 0);
            *(nint*)(_context + 0x20) = (nint)(_slots + 2);
            *(nint*)(_context + 0x28) = (nint)(_counts + 1);
            *(nint*)(_context + 0x30) = (nint)(_slots + 3);
        }

        private byte* Block(int size)
        {
            var block = (byte*)NativeMemory.AllocZeroed((nuint)size);
            _blocks.Add((nint)block);
            return block;
        }

        // A camera looking at a square of the map from above: four planes that meet around it, each a little tilted.
        private static void Camera(byte* camera, Random random)
        {
            var x = random.Next(3000);
            var z = random.Next(3000);
            *(float*)(camera + 0x180) = x + (float)random.NextDouble();
            *(float*)(camera + 0x184) = 15 + (float)random.NextDouble() * 45;
            *(float*)(camera + 0x188) = z + (float)random.NextDouble();
            var facing = random.NextDouble() * Math.PI;
            var reach = 200 + random.NextDouble() * 1300;
            var plane = (float*)(camera + 0x1B8);
            for (var p = 0; p < 4; p++)
            {
                var angle = facing + p * Math.PI / 2;
                var nx = (float)Math.Cos(angle);
                var nz = (float)Math.Sin(angle);
                var ny = (float)(random.NextDouble() - 0.5);
                plane[p * 4] = nx;
                plane[p * 4 + 1] = ny;
                plane[p * 4 + 2] = nz;
                plane[p * 4 + 3] = -(float)(nx * (x + reach * nx) + nz * (z + reach * nz));
            }
        }

        /// <summary>The lists' counts before a range is culled: both start at 0.</summary>
        internal void ResetCounts()
        {
            *_counts = 0;
            _counts[1] = 0;
        }

        internal void Cull(int start, int end)
        {
            var range = new MapRender.Range { Start = start, End = end };
            MapRender.Cull((nint)_context, ref range);
        }

        /// <summary>The plain model of the culling: one plane at a time, in single operations, as the game's own code goes.</summary>
        internal (byte[] Flags, List<(int Province, nint Camera)> Visible, List<int> Extra) Expected(int start, int end)
        {
            var active = new List<(nint Camera, int Index)> { ((nint)(_cameras + 0x10), 0) };
            if (_cameras[0x6F8] != 0)
            {
                if (_cameras[0x670] != 0) active.Add(((nint)(_cameras + 0x230), 1));
                if (_cameras[0x671] != 0) active.Add(((nint)(_cameras + 0x450), 2));
            }
            var flags = new byte[end - start];
            var visible = new List<(int, nint)>();
            var extra = new List<int>();
            for (var i = start; i < end; i++)
            {
                var bound = _boundPointers[i];
                var minX = *(int*)(bound + 0x88);
                var minZ = *(int*)(bound + 0x8C);
                var maxX = minX + *(int*)(bound + 0x90);
                var maxZ = minZ + *(int*)(bound + 0x94);
                var centreX = *(int*)(bound + 0xB8);
                var centreZ = *(int*)(bound + 0xBC);
                var bestCamera = (nint)(_cameras + 0x10);
                var best = 0;
                var seen = false;
                var bestDistance = -1f;
                foreach (var (at, index) in active)
                {
                    var camera = (byte*)at;
                    var dx = *(float*)(camera + 0x180) - centreX;
                    var dy = (*(float*)(camera + 0x184) - 9.5f) * 0.5f;
                    var dz = *(float*)(camera + 0x188) - centreZ;
                    var distance = (dy * dy + dx * dx) + dz * dz;
                    var outside = false;
                    var plane = (float*)(camera + 0x1B8);
                    for (var p = 0; p < 4; p++)
                    {
                        var nx = plane[p * 4];
                        var ny = plane[p * 4 + 1];
                        var nz = plane[p * 4 + 2];
                        var px = nx > 0f ? (float)minX : (float)maxX;
                        var py = ny > 0f ? 0f : 70f;
                        var pz = nz > 0f ? (float)minZ : (float)maxZ;
                        if ((px * nx + py * ny) + pz * nz + plane[p * 4 + 3] > 0f) { outside = true; break; }
                    }
                    if (!outside)
                    {
                        if (!seen || bestDistance > distance) { bestCamera = at; seen = true; best = index; bestDistance = distance; }
                    }
                    else if (0f > bestDistance) bestDistance = distance;
                }
                var kept = (((byte*)_provincePointers[i])[ProvinceFlag] & 2) != 0;
                flags[i - start] = (byte)(_flags[i] | (seen ? 2 : 0) | 1 << (best + 2));
                if (seen || kept)
                {
                    visible.Add((i, bestCamera));
                    if (!seen) extra.Add(i);
                }
            }
            return (flags, visible, extra);
        }

        internal byte Flag(int province) => _flags[province];
        internal byte* CameraAt(int offset) => _cameras + offset;
        internal nint Context => (nint)_context;
        internal int VisibleCount => *_counts;
        internal int ExtraCount => _counts[1];
        internal (int Province, uint Pad, nint Camera) VisibleEntry(int at) => (_visible[at].Province, _visible[at].Pad, _visible[at].Camera);
        internal int ExtraEntry(int at) => _extra[at];

        public void Dispose()
        {
            foreach (var block in _blocks) NativeMemory.Free((void*)block);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TheCullingMatchesThePlainModel(int cameras)
    {
        using var scene = new Scene(new Random(1000 + cameras), cameras);
        foreach (var (start, end) in new[] { (0, 0), (37, 130), (100, 200), (299, 300), (0, 300) })
        {
            var (flags, visible, extra) = scene.Expected(start, end);
            scene.ResetCounts();
            scene.Cull(start, end);
            for (var i = start; i < end; i++) Assert.Equal(flags[i - start], scene.Flag(i));
            Assert.Equal(visible.Count, scene.VisibleCount);
            Assert.Equal(extra.Count, scene.ExtraCount);
            for (var i = 0; i < visible.Count; i++)
            {
                var (province, pad, camera) = scene.VisibleEntry(i);
                Assert.Equal(visible[i], (province, camera));
                Assert.Equal(0u, pad);
            }
            for (var i = 0; i < extra.Count; i++) Assert.Equal(extra[i], scene.ExtraEntry(i));
        }
    }

    [Fact]
    public void TheCullingSeesSomethingAndMissesSomething()
    {
        // Else the model comparison proves little: some provinces are seen, some only kept, some dropped.
        using var scene = new Scene(new Random(7), 3);
        scene.Cull(0, 300);
        Assert.InRange(scene.VisibleCount, 1, 299);
        Assert.InRange(scene.ExtraCount, 0, scene.VisibleCount);
    }

    [Fact]
    public void OfTwoCamerasAtTheSameSpotTheLowerSlotIsNamed()
    {
        // Three cameras at one spot: a province they all see is an exact tie of distance, broken by the slot.
        using var scene = new Scene(new Random(3), 3);
        const int main = 0x10, position = 0x180; // a camera's position and planes run to 0x80 bytes from here
        Buffer.MemoryCopy(scene.CameraAt(main + position), scene.CameraAt(0x230 + position), 0x80, 0x80);
        Buffer.MemoryCopy(scene.CameraAt(main + position), scene.CameraAt(0x450 + position), 0x80, 0x80);
        scene.Cull(0, 300);
        var seen = 0;
        for (var i = 0; i < scene.VisibleCount; i++)
        {
            var (province, _, camera) = scene.VisibleEntry(i);
            Assert.Equal((nint)scene.CameraAt(0x10), camera);
            Assert.Equal((scene.Flag(province) & 2) != 0 ? 6 : 4, scene.Flag(province) & 0x1E); // seen by, or nearest for: the main camera's bit
            if ((scene.Flag(province) & 2) != 0) seen++;
        }
        Assert.True(seen > 0);
    }

    [Fact]
    public void TheCullingHookTakesAContextAndARangeFromNativeCode()
    {
        var stub = Kernel.Executable([0xC3]); // a native function that returns at once
        Assert.NotEqual(0, stub);
        using var scene = new Scene(new Random(5), 2);
        var previous = Patches.Owner;
        Patches.Owner = "map render test";
        try
        {
            var hook = Patches.Hook<MapRender.CullFn>(stub, MapRender.Cull);
            var range = new MapRender.Range { Start = 10, End = 190 };
            var (flags, visible, extra) = scene.Expected(10, 190);
            ((delegate* unmanaged<nint, MapRender.Range*, void>)stub)(scene.Context, &range);
            hook.Disable();
            Assert.Equal(visible.Count, scene.VisibleCount);
            Assert.Equal(extra.Count, scene.ExtraCount);
            for (var i = 10; i < 190; i++) Assert.Equal(flags[i - 10], scene.Flag(i));
            for (var i = 0; i < visible.Count; i++) Assert.Equal(visible[i], (scene.VisibleEntry(i).Province, scene.VisibleEntry(i).Camera));
        }
        finally
        {
            Patches.Revert("map render test");
            Patches.Owner = previous;
        }
    }

    // ---- the radix sort ----

    private static MapRender.KeyVal16[] Keys(int count, int seed, int keyRange)
    {
        var random = new Random(seed);
        var values = Enumerable.Range(0, count).ToArray();
        random.Shuffle(values);
        var keys = new MapRender.KeyVal16[count];
        for (var i = 0; i < count; i++) keys[i] = new() { Key = random.Next(keyRange) - keyRange / 2, Pad = (uint)random.Next(), Val = (ulong)values[i] };
        return keys;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(100)]
    [InlineData(191)]
    [InlineData(192)]
    [InlineData(193)]
    [InlineData(511)]
    [InlineData(1000)]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(5000)]
    [InlineData(16393)]
    public void RenderKeysSortByKeyThenValue(int count)
    {
        // Few keys, many of each: the values order most of the list. Then every key its own.
        foreach (var keyRange in new[] { 50, int.MaxValue })
        {
            var keys = Keys(count, count, keyRange);
            var expected = keys.OrderBy(k => k.Key).ThenBy(k => k.Val).ToArray();
            fixed (MapRender.KeyVal16* first = keys) MapRender.Sort((nint)first, (nint)(first + count), count, 0);
            Assert.Equal(expected, keys);
        }
    }

    [Fact]
    public void KeysSharingTheirHighBytesTakeTheShortPasses()
    {
        // Every key in the top of the range: three of the four passes find one bucket and are skipped.
        var keys = Enumerable.Range(0, 6000).Select(i => new MapRender.KeyVal16 { Key = int.MinValue / 2 + i % 97, Pad = 0xBADC0DEu, Val = (ulong)(6000 - i) }).ToArray();
        var expected = keys.OrderBy(k => k.Key).ThenBy(k => k.Val).ToArray();
        fixed (MapRender.KeyVal16* first = keys) MapRender.Sort((nint)first, (nint)(first + keys.Length), keys.Length, 0);
        Assert.Equal(expected, keys);
    }

    [Fact]
    public void EqualKeysAndValuesStaySorted()
    {
        // Keys and values both repeated: the order of two equal ones is nobody's, the order itself is kept.
        var keys = Keys(9000, 99, 4);
        for (var i = 0; i < keys.Length; i++) keys[i].Val = (ulong)(i % 7);
        fixed (MapRender.KeyVal16* first = keys) MapRender.Sort((nint)first, (nint)(first + keys.Length), keys.Length, 0);
        for (var i = 1; i < keys.Length; i++)
        {
            var (a, b) = (keys[i - 1], keys[i]);
            Assert.True(a.Key < b.Key || a.Key == b.Key && a.Val <= b.Val, $"keys {i - 1} and {i} are out of order");
        }
    }

    [Fact]
    public void NothingSortsANullOrSingleKey()
    {
        MapRender.Sort(0, 0, 0, 0);
        var one = new MapRender.KeyVal16 { Key = 5, Pad = 1, Val = 2 };
        var first = &one;
        MapRender.Sort((nint)first, (nint)(first + 1), 1, 0);
        Assert.Equal(new MapRender.KeyVal16 { Key = 5, Pad = 1, Val = 2 }, one);
    }

    [Fact]
    public void TheSortHookTakesItsArgumentsFromNativeCode()
    {
        var stub = Kernel.Executable([0xC3]);
        var keys = Keys(5000, 42, 50);
        var expected = keys.OrderBy(k => k.Key).ThenBy(k => k.Val).ToArray();
        var previous = Patches.Owner;
        Patches.Owner = "map render test";
        try
        {
            var hook = Patches.Hook<MapRender.SortFn>(stub, MapRender.Sort);
            fixed (MapRender.KeyVal16* first = keys)
                ((delegate* unmanaged<nint, nint, nint, byte, void>)stub)((nint)first, (nint)(first + keys.Length), keys.Length, 0);
            hook.Disable();
            Assert.Equal(expected, keys);
        }
        finally
        {
            Patches.Revert("map render test");
            Patches.Owner = previous;
        }
    }

    [Theory]
    [InlineData(128, 0, 0, 5)]   // twelve at most, one of them the caller
    [InlineData(2, 0, 0, 1)]     // two CPUs: the caller and one more
    [InlineData(1, 0, 0, 1)]
    [InlineData(0, 16, 16, 5)]   // a hybrid CPU: its fast cores only
    public void TheSortsOwnThreadsFollowTheCpu(int logical, int fast, int hybrid, int own) =>
        Assert.Equal(own, MapRender.PoolThreads(new Cpu.Layout { LogicalCpus = logical, FastCpuSets = fast, Hybrid = hybrid > 0 }));

    [Fact]
    public void AllKeysAreSixteenBytes() => Assert.Equal(16, sizeof(MapRender.KeyVal16));

    // ---- the sort's own threads ----

    private static void Note((int Id, nint Sink) job, int chunk)
    {
        var sink = (int*)job.Sink;
        sink[chunk] = Environment.CurrentManagedThreadId;
        Interlocked.Increment(ref sink[4]);
        // Every chunk at once: each waits until the others have started, which only four threads can do.
        var until = Environment.TickCount64 + 5000;
        while (Volatile.Read(ref sink[4]) < 4)
            if (Environment.TickCount64 > until) throw new TimeoutException("four chunks did not run at once");
    }

    [Fact]
    public void FourChunksRunAtOnceOnThePoolAndItsCaller()
    {
        var pool = new SortThreads<(int, nint)>(3);
        var sink = stackalloc int[8];
        pool.Run((0, (nint)sink), Note);
        Assert.Equal(4, sink[4]);
        Assert.Equal(4, new[] { sink[0], sink[1], sink[2], sink[3] }.Distinct().Count());
    }

    [Fact]
    public void ASortOnABusyPoolRunsOnItsCallerAlone()
    {
        var pool = new SortThreads<(int, nint)>(2);
        var inner = stackalloc int[8];
        var caller = 0;
        pool.Run(default, (_, chunk) =>
        {
            if (chunk != 0) return;
            caller = Environment.CurrentManagedThreadId;
            pool.Run((0, (nint)inner), ((int Id, nint Sink) job, int c) => ((int*)job.Sink)[c] = Environment.CurrentManagedThreadId); // nested: the pool is busy
        });
        var ids = new[] { inner[0], inner[1], inner[2], inner[3] };
        Assert.All(ids, id => Assert.Equal(caller, id)); // the caller's id is never 0: every chunk ran
    }

    [Fact]
    public void AFailingChunksExceptionReachesTheCallerOnceAllAreDone()
    {
        var pool = new SortThreads<(int, nint)>(3);
        var sink = stackalloc int[8];
        Assert.Throws<InvalidOperationException>(() => pool.Run((0, (nint)sink), (_, chunk) =>
        {
            if (chunk == 2) throw new InvalidOperationException("chunk 2 failed");
            ((int*)sink)[chunk] = 1;
        }));
        Assert.Equal(1, sink[0]);
        Assert.Equal(1, sink[1]);
        Assert.Equal(0, sink[2]);
        Assert.Equal(1, sink[3]);
    }
}
