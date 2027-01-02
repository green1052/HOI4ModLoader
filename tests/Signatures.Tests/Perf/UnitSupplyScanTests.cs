using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The army's unit that needs supply, on made-up data: a unit needing nothing is passed over, one whose modifier
/// counts is the answer; and the game's function as the installed game has it.
/// </summary>
public unsafe class UnitSupplyScanTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    /// <summary>A container of two groups of units: each unit's object with its need and its modifier's children, field and entries.</summary>
    private sealed class Army : IDisposable
    {
        private readonly nint _m = (nint)NativeMemory.AllocZeroed((nuint)0x4000);
        private int _units;
        private int _inFirst, _inSecond;
        internal nint Container => _m + 0x100;

        internal Army()
        {
            var groups = _m + 0x200;
            *(nint*)(Container + 0x18) = groups;
            *(int*)(Container + 0x24) = 2;
            *(nint*)(groups + 8) = _m + 0x300;                    // the second group
            *(nint*)groups = _m + 0x380;                          // the first group
            *(nint*)(_m + 0x380 + 0x1E0) = _m + 0x2000;           // their units, 8 bytes each
            *(nint*)(_m + 0x300 + 0x1E0) = _m + 0x2400;
        }

        /// <summary>A unit in the first or the second group, with its need, and its modifier's children, field and entries' ids.</summary>
        internal nint Unit(int group, int needs, int children = 0, int field = 0, params uint[] ids)
        {
            var index = _units++;
            var unit = _m + 0x1000 + (nint)((long)index * 0x20);
            var owner = _m + 0x2800 + (nint)((long)index * 0x400);
            var modifier = owner + 0x130;
            *(nint*)(unit + 0x1E0) = owner;
            *(long*)(owner + 0x338) = needs;
            *(int*)(modifier + 0x78) = children;
            *(int*)(modifier + 0x24) = field;
            *(int*)(modifier + 0x0C) = ids.Length;
            var entries = _m + 0x3000 + (nint)((long)index * 0x80);          // the entries, 16 bytes each, the id first
            *(nint*)modifier = entries;
            fixed (uint* p = ids)
            {
                for (var i = 0; i < ids.Length; i++) *(uint*)(entries + (nint)((long)i * 16)) = p[i];
            }
            var g = group == 1 ? _m + 0x380 : _m + 0x300;
            var place = group == 1 ? _inFirst++ : _inSecond++;
            *(nint*)(*(nint*)(g + 0x1E0) + (nint)((long)place * 8)) = unit;
            *(int*)(g + 0x1EC) = place + 1;
            return unit;
        }

        public void Dispose() => NativeMemory.Free((void*)_m);
    }
    [Fact]
    public void TheFirstUnitWhoseModifierCountsIsTheAnswerAndOneNeedingNothingIsPassedOver()
    {
        using var army = new Army();
        var definitions = new ModifierShadow.DefinitionFlags();          // no database: every entry counts
        // Nothing there.
        Assert.Equal((true, 0), Answer());
        // A unit needing nothing is passed over, whatever its modifier; one needing supply with an empty modifier too.
        var idle = army.Unit(1, 0, children: 3);
        Assert.Equal((true, 0), Answer());
        var empty = army.Unit(1, 5);
        Assert.Equal((true, 0), Answer());
        // Children, a field or an entry: each counts.
        var withChildren = army.Unit(1, 1, children: 1);
        Assert.Equal((true, withChildren), Answer());
        *(int*)(*(nint*)(idle + 0x1E0) + 0x130 + 0x78) = 0;
        *(int*)(*(nint*)(idle + 0x1E0) + 0x338 + 4) = 1;
        Assert.Equal((true, withChildren), Answer());                        // the unit before it, passed over, does not count
        var withEntry = army.Unit(2, 1, 0, 0, 7u, 9u);
        Assert.Equal((true, withChildren), Answer());                        // the first group comes first
        *(long*)(*(nint*)(withChildren + 0x1E0) + 0x338) = 0;
        Assert.Equal((true, withEntry), Answer());
        *(int*)(*(nint*)(withEntry + 0x1E0) + 0x130 + 0x0C) = 0;
        Assert.Equal((true, 0), Answer());
        var withField = army.Unit(2, 1, 0, -1);
        Assert.Equal((true, withField), Answer());

        (bool, nint) Answer()
        {
            var ok = UnitSupplyScan.TryScan(army.Container, definitions, out var unit);
            return (ok, unit);
        }
    }

    [Fact]
    public void TheFunctionIsWhereItsPatternSaysAndAsksTheModifierPerUnit()
    {
        var image = Game.Value;
        var at = image.FindAll(Performance.Signatures.UnitSupplyScan)[0];
        Assert.Equal(0xA26610, at - image.Base);
        // The object's need at +0x338 is compared, then its modifier at +0x130 asked; the unit is the answer when that says no.
        Assert.Equal((0x48, 0x83, 0xB9, 0x38, 0x03, 0x00, 0x00), (*(byte*)(at + 0x5A), *(byte*)(at + 0x5B), *(byte*)(at + 0x5C), *(byte*)(at + 0x5D), *(byte*)(at + 0x5E), *(byte*)(at + 0x5F), *(byte*)(at + 0x60)));
        Assert.Equal(image.Base + 0x6554D0, at + 0x6B + 5 + *(int*)(at + 0x6C));
        Assert.Equal((0x84, 0xC0, 0x74), (*(byte*)(at + 0x70), *(byte*)(at + 0x71), *(byte*)(at + 0x72)));
    }
}