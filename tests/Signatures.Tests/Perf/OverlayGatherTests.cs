using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The overlay widgets' gather on made-up objects: the same widgets in the same order as a plain model of the game's
/// loop gives, and the shape of the hook against a native function.
/// </summary>
[Collection("Patches")] // with every other class that hooks through Patches: they share its bookkeeping
public unsafe class OverlayGatherTests
{
    private const int ObjectBytes = 0x150, WidgetBytes = 0x80;

    /// <summary>The graphics' list of objects, each with or without a widget of random flags, in unmanaged memory.</summary>
    private sealed class Objects : IDisposable
    {
        private readonly List<IntPtr> _blocks = [];
        private readonly int _count;
        private readonly byte* _self;
        private readonly byte** _list;
        private readonly void** _output, _expected;

        internal Objects(Random random, int count)
        {
            _count = count;
            _self = Block(0x78);
            var objects = Block(ObjectBytes * (count + 1));
            var widgets = Block(WidgetBytes * (count + 1));
            _list = (byte**)Block(sizeof(nint) * (count + 1));
            _output = (void**)Block(sizeof(nint) * (count + 1));
            _expected = (void**)Block(sizeof(nint) * (count + 1));
            *(nint*)(_self + 0x68) = (nint)_list;
            *(int*)(_self + 0x74) = count;
            for (var i = 0; i < count; i++)
            {
                _list[i] = objects + ObjectBytes * (i + 1);
                // Most objects have a widget; every ninth one has none.
                if (i % 9 == 8) continue;
                var widget = widgets + WidgetBytes * (i + 1);
                *(byte**)(_list[i] + 0x148) = widget;
                widget[0x74] = (byte)random.Next(256);
                widget[0x75] = (byte)random.Next(256);
            }
        }

        private byte* Block(int size)
        {
            var block = (byte*)NativeMemory.AllocZeroed((nuint)size);
            _blocks.Add((nint)block);
            return block;
        }

        /// <summary>The plain model of the game's loop: the last object first, a widget with the three flags goes into the output.</summary>
        internal int Expected()
        {
            var last = *(int*)(_self + 0x74) - 1;
            var found = 0;
            if (last < 0) return 0;
            for (var i = last; i >= 0; i--)
            {
                var widget = *(byte**)(_list[i] + 0x148);
                if (widget == null) continue;
                if ((widget[0x75] & 8) == 0) continue;
                if ((widget[0x74] & 4) == 0) continue;
                if ((widget[0x75] & 4) != 0) continue;
                _expected[found++] = widget;
            }
            return found;
        }

        internal int Gather()
        {
            new Span<byte>(_output, sizeof(nint) * (_count + 1)).Clear();
            return OverlayGather.Gather(_self, _output);
        }

        internal byte* Self => _self;
        internal void** Output => _output;
        internal nint ExpectedAt(int at) => (nint)_expected[at];
        internal nint OutputAt(int at) => (nint)_output[at];
        internal void SetCount(int count) => *(int*)(_self + 0x74) = count;

        public void Dispose()
        {
            foreach (var block in _blocks) NativeMemory.Free((void*)block);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(64)]
    [InlineData(299)]
    public void TheWidgetsComeLastFirstAsTheGamesLoopGivesThem(int count)
    {
        using var objects = new Objects(new Random(count), count);
        var expected = objects.Expected();
        Assert.Equal(expected, objects.Gather());
        for (var i = 0; i < expected; i++) Assert.Equal(objects.ExpectedAt(i), objects.OutputAt(i));
    }

    [Fact]
    public void SomeWidgetsAreTakenAndMostAreNot()
    {
        // Else the comparison with the model proves little: of 299 random widgets some are taken, and each of the
        // three flags turns a widget away somewhere.
        using var objects = new Objects(new Random(5), 299);
        var expected = objects.Expected();
        Assert.InRange(expected, 5, 120);
    }

    [Fact]
    public void ACountOfNothingOrLessPutsNothingThere()
    {
        using var objects = new Objects(new Random(1), 10);
        objects.SetCount(0);
        Assert.Equal(0, objects.Gather());
        objects.SetCount(-3);
        Assert.Equal(0, objects.Gather());
    }

    [Fact]
    public void TheGatherHookTakesTheGraphicsAndTheBufferFromNativeCode()
    {
        var stub = Kernel.Executable([0xC3]); // a native function that returns at once
        Assert.NotEqual(0, stub);
        using var objects = new Objects(new Random(11), 120);
        var expected = objects.Expected();
        var previous = Patches.Owner;
        Patches.Owner = "overlay gather test";
        try
        {
            var hook = Patches.Hook<OverlayGather.GatherFn>(stub, (self, output) => OverlayGather.Gather((byte*)self, (void**)output));
            var found = ((delegate* unmanaged<nint, nint, int>)stub)((nint)objects.Self, (nint)objects.Output);
            hook.Disable();
            Assert.Equal(expected, found);
            for (var i = 0; i < expected; i++) Assert.Equal(objects.ExpectedAt(i), objects.OutputAt(i));
        }
        finally
        {
            Patches.Revert("overlay gather test");
            Patches.Owner = previous;
        }
    }
}
