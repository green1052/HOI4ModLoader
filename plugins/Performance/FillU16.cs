using System.Runtime.Intrinsics;
using System.Runtime.InteropServices;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The fill of a range of 16-bit words with a value is the game's rep stosw. Here a value whose two bytes are the same
/// is written a byte at a time, any other 32 words at a time, then 8, then one.
/// </summary>
internal sealed unsafe class FillU16
{
    [Function(CallingConventions.Microsoft)] internal delegate void FillFn(nint first, nint last, nint value);

    private IHook<FillFn>? _fill;

    internal void Install(Logger log) =>
        Part.Try(log, "the fill of 16-bit words", () => _fill = Patches.Hook<FillFn>(Sig.Find(Signatures.FillU16), OnFill));

    private void OnFill(nint first, nint last, nint value) => Fill((ushort*)first, (ushort*)last, *(ushort*)value);

    /// <summary>Fills the words from <paramref name="first"/> up to <paramref name="last"/> with <paramref name="value"/>.</summary>
    internal static void Fill(ushort* first, ushort* last, ushort value)
    {
        if (first >= last) return;
        var low = (byte)value;
        var high = (byte)(value >> 8);
        if (low == high)
        {
            NativeMemory.Fill((byte*)first, (nuint)((last - first) * 2), low);
            return;
        }
        var wide = Vector128.Create(value);
        var p = first;
        while (p + 32 <= last)
        {
            Put(wide, p);
            Put(wide, p + 8);
            Put(wide, p + 16);
            Put(wide, p + 24);
            p += 32;
        }
        while (p + 8 <= last) { Put(wide, p); p += 8; }
        while (p < last) *p++ = value;
    }

    private static void Put(Vector128<ushort> wide, ushort* p) => wide.StoreUnsafe(ref *p);
}
