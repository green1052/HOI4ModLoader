using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The army's unit that needs supply: each unit's modifier is asked whether any of its entries counts (a child count
/// above zero, a non-zero field, or an entry whose definition's DLC is owned), as the game's own ask does, but
/// through what the modifier shadow remembers of the definitions instead of a call per unit. Without the shadow
/// nothing is installed.
/// </summary>
internal sealed unsafe class UnitSupplyScan
{
    [Function(CallingConventions.Microsoft)] internal delegate nint ScanFn(nint container);

    // The container: its groups (+0x18, their count +0x24); a group: its units (+0x1E0, their count +0x1EC); a unit:
    // its object (+0x1E0), what says it needs supply (+0x338) and its modifier (+0x130): a count (+0x78), a field
    // (+0x24), its entries (+0, their count +0xC; an entry 16 bytes, the definition's id first).
    private const int Groups = 0x18, GroupCount = 0x24, Units = 0x1E0, UnitCount = 0x1EC, Object = 0x1E0, Needs = 0x338, Modifier = 0x130;
    private const int Children = 0x78, Field = 0x24, Entries = 0x00, EntryCount = 0x0C;

    private IHook<ScanFn>? _hook;

    internal void Install(Logger log) => Part.Try(log, "the army's unit that needs supply", () =>
    {
        if (ModifierShadow.Definitions == null) throw new InvalidOperationException("the scan needs the modifier shadow's definitions");
        _hook = Patches.Hook<ScanFn>(Sig.Find(Signatures.UnitSupplyScan), Scan);
    });

    private nint Scan(nint container) => TryScan(container, ModifierShadow.Definitions, out var unit) ? unit : _hook!.OriginalFunction(container);

    /// <summary>
    /// The first unit of the container that needs supply, in <paramref name="unit"/>; false only without the
    /// definitions. A unit whose object says it needs nothing is passed over; its modifier counts when it has
    /// children, a non-zero field, or an entry that counts.
    /// </summary>
    internal static bool TryScan(nint container, ModifierShadow.DefinitionFlags definitions, out nint unit)
    {
        unit = 0;
        var groups = *(nint*)(container + Groups);
        var count = *(int*)(container + GroupCount);
        for (var g = 0; g < count; g++)
        {
            var group = *(nint*)(groups + (long)g * 8);
            var units = *(nint*)(group + Units);
            var unitsCount = *(int*)(group + UnitCount);
            for (var u = 0; u < unitsCount; u++)
            {
                var candidate = *(nint*)(units + (long)u * 8);
                var owner = *(nint*)(candidate + Object);
                if (*(long*)(owner + Needs) == 0) continue;
                var modifier = (byte*)owner + Modifier;
                if (*(int*)(modifier + Children) > 0 || *(int*)(modifier + Field) != 0)
                {
                    unit = candidate;
                    return true;
                }
                var entries = *(nint*)modifier;
                var entriesCount = *(int*)(modifier + EntryCount);
                for (var e = 0; e < entriesCount; e++)
                {
                    if (definitions.Allowed(*(uint*)(entries + (long)e * 16)))
                    {
                        unit = candidate;
                        return true;
                    }
                }
            }
        }
        return true;
    }
}
