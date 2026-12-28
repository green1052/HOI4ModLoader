using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A list of 4-byte entries (its data, its room, its size and its allocator) made longer: the game fills the added
/// entries one by one from the fill value (or clears them with a memset when it is zero); here they are filled at
/// once. A list that is only made shorter takes its size, and one that has to grow is the game's own.
/// </summary>
internal sealed unsafe class SupplyArray
{
    [Function(CallingConventions.Microsoft)] internal delegate void ResizeFn(byte* list, int size, int* fill);

    private const int Room = 8, Size = 0x0C;
    private IHook<ResizeFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the supply lists' resizing", () => _hook = Patches.Hook<ResizeFn>(Sig.Function(Sig.Find(Signatures.SupplyArrayResize)).Begin, Resize));

    private void Resize(byte* list, int size, int* fill)
    {
        if (!Grown(list, size, fill)) _hook!.OriginalFunction(list, size, fill);
    }

    /// <summary>
    /// The list at the new size: one that is only shorter takes the size; one longer within its room has its added
    /// entries filled with the value's low 4 bytes. False when the list has to grow, which is the game's own.
    /// </summary>
    internal static bool Grown(byte* list, int size, int* fill)
    {
        var old = *(int*)(list + Size);
        if (size <= old)
        {
            *(int*)(list + Size) = size;
            return true;
        }
        if (size > *(int*)(list + Room)) return false;
        new Span<int>(*(int**)list + old, size - old).Fill(*fill);
        *(int*)(list + Size) = size;
        return true;
    }
}
