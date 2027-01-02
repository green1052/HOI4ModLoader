using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A ring buffer of rows of int64 values is added into an array of as many: every row the buffer holds (all of them
/// when it is full, else those written up to its head) is added word by word, each sum held between -0x53E2D620FB40
/// and 0x53E2D620FB40; when asked, the buffer's current row is added too unless it was one of them. The game takes
/// the row's place as (head + i) modulo the capacity with a division at every row; here the place starts at the
/// remainder of the head and turns back to 0 at the capacity.
/// </summary>
internal sealed unsafe class RingBufAccum64
{
    [Function(CallingConventions.Microsoft)] internal delegate void AccumFn(nint array, nint ring, byte includeCurrent);

    private IHook<AccumFn>? _accum;

    internal void Install(Logger log) =>
        Part.Try(log, "the ring buffer's sum", () => _accum = Patches.Hook<AccumFn>(Sig.Find(Signatures.RingBufAccum64), OnAccum));

    private void OnAccum(nint array, nint ring, byte includeCurrent) => Accumulate((byte*)array, (byte*)ring, includeCurrent != 0);

    /// <summary>
    /// Adds the rows of the ring (<paramref name="ring"/>: the rows at +8, the capacity at +0x20, the head at +0x24,
    /// the full byte at +0x28, the current row at +0x30) into the array (<paramref name="array"/>: the data at +0,
    /// the count at +0xC), each of its words clamped to the bounds; the current row also when <paramref name="includeCurrent"/> and not among them.
    /// </summary>
    internal static void Accumulate(byte* array, byte* ring, bool includeCurrent)
    {
        var full = ring[0x28] != 0;
        var capacity = *(int*)(ring + 0x20);
        var head = *(int*)(ring + 0x24);
        var rows = full ? capacity : head;
        var destination = *(long**)array;
        var count = *(int*)(array + 0x0C);
        var current = *(byte**)(ring + 0x30);
        var seen = false;
        if (rows > 0 && capacity > 0)
        {
            var list = *(byte***)(ring + 0x08);
            if (list != null)
            {
                var index = full ? head % capacity : 0;
                for (var i = 0; i < rows; i++)
                {
                    var row = list[index];
                    if (++index == capacity) index = 0;
                    if (row == current) seen = true;
                    if (row != null && count > 0 && destination != null && *(long**)row != null) AddRow(destination, *(long**)row, count);
                }
            }
        }
        if (includeCurrent && !seen && current != null && count > 0 && destination != null && *(long**)current != null) AddRow(destination, *(long**)current, count);
    }

    /// <summary>Adds a row's words onto the destination's, each sum held between the bounds.</summary>
    private static void AddRow(long* destination, long* source, int count)
    {
        const long Max = 0x53E2D620FB40L, Min = -0x53E2D620FB40L;
        for (var k = 0; k < count; k++)
        {
            var sum = unchecked(destination[k] + source[k]);
            destination[k] = sum > Max ? Max : sum < Min ? Min : sum;
        }
    }
}
