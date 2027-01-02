using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// A country's hourly loop over its armies on made-up data and in the installed game: the game's own loop while
/// nothing moves, and the list read again at every army so that an army gone, or a list moved, shortened or gone
/// meanwhile, ends the loop or is passed over; where the loop ends and what it asks are the game's code.
/// </summary>
public unsafe class ArmyLoopShieldTests
{
    private static Action? _onHourly;

    [UnmanagedCallersOnly] private static byte InCombat(nint army) => *(byte*)(army + 8);
    [UnmanagedCallersOnly] private static void Hourly(nint army) { ++*(int*)(army + 16); _onHourly?.Invoke(); }

    /// <summary>
    /// A made-up country (its armies at 0x290, their count at 0x29C, those in combat at 0x1328) whose armies share a
    /// vtable with the hourly update in slot 18: each army counts its updates at 0x10 and says at 8 whether it is in combat.
    /// </summary>
    private sealed class Country : IDisposable
    {
        private const int Most = 8;
        private readonly byte* _self = (byte*)NativeMemory.AllocZeroed(0x1400);
        private readonly nint* _vtable = (nint*)NativeMemory.AllocZeroed((nuint)((Most * 2 + 3) * sizeof(nint)));
        private readonly byte* _armies = (byte*)NativeMemory.AllocZeroed((nuint)Most * 0x20);
        private readonly nint* _list = (nint*)NativeMemory.AllocZeroed((nuint)(Most * sizeof(nint)));
        private nint* _moved = null;

        internal Country(params bool[] inCombat)
        {
            _vtable[18] = (nint)(delegate* unmanaged<nint, void>)&Hourly;
            for (var i = 0; i < inCombat.Length; i++)
            {
                var army = _armies + i * 0x20;
                *(nint*)army = (nint)_vtable;
                army[8] = inCombat[i] ? (byte)1 : (byte)0;
                _list[i] = (nint)army;
            }
            *(nint*)(_self + 0x290) = (nint)_list;
            *(int*)(_self + 0x29C) = inCombat.Length;
        }

        internal nint Self => (nint)_self;
        internal int Count { get => *(int*)(_self + 0x29C); set => *(int*)(_self + 0x29C) = value; }
        internal int InCombat => *(int*)(_self + 0x1328);
        internal int Updates(int i) => *(int*)(_armies + i * 0x20 + 16);
        internal nint Army(int i) => (nint)(_armies + i * 0x20);
        internal void Set(int i, nint army) => _list[i] = army;
        internal void DropList() => *(nint*)(_self + 0x290) = 0;

        /// <summary>The list moved elsewhere, as a list made longer is: the country points at a copy, whose second army is now the first one's object.</summary>
        internal void Move()
        {
            _moved = (nint*)NativeMemory.AllocZeroed((nuint)(Most * sizeof(nint)));
            Buffer.MemoryCopy(_list, _moved, Most * sizeof(nint), Most * sizeof(nint));
            _moved[1] = Army(0);
            *(nint*)(_self + 0x290) = (nint)_moved;
        }

        public void Dispose()
        {
            NativeMemory.Free(_self);
            NativeMemory.Free(_vtable);
            NativeMemory.Free(_armies);
            NativeMemory.Free(_list);
            if (_moved != null) NativeMemory.Free(_moved);
        }
    }

    private static void Walk(nint country) => ArmyLoopShield.Walk(country, &InCombat);

    [Fact]
    public void WhileNothingMovesItIsTheGamesOwnLoop()
    {
        using var c = new Country(true, false, true);
        Walk(c.Self);
        Assert.Equal(new[] { 1, 1, 1 }, new[] { c.Updates(0), c.Updates(1), c.Updates(2) });
        Assert.Equal(2, c.InCombat);
        Walk(c.Self);
        Assert.Equal(4, c.InCombat);
    }

    [Fact]
    public void AnArmyGoneMeanwhileIsPassedOver()
    {
        using var c = new Country(true, false, true);
        c.Set(1, 0);
        Walk(c.Self);
        Assert.Equal(new[] { 1, 0, 1 }, new[] { c.Updates(0), c.Updates(1), c.Updates(2) });
        Assert.Equal(2, c.InCombat);
    }

    [Fact]
    public void AListShortenedMovedOrGoneMeanwhileIsReadAgain()
    {
        using (var c = new Country(true, true, true))
        {
            // The first army's update shortens the list: the loop ends there, where the game would have gone on to what lies past the count.
            _onHourly = () => { c.Count = 1; _onHourly = null; };
            Walk(c.Self);
            Assert.Equal(new[] { 1, 0, 0 }, new[] { c.Updates(0), c.Updates(1), c.Updates(2) });
            Assert.Equal(1, c.InCombat);
        }
        using (var c = new Country(true, true, true))
        {
            // The list is gone after the first army's update: the loop ends there.
            _onHourly = () => { c.DropList(); _onHourly = null; };
            Walk(c.Self);
            Assert.Equal(new[] { 1, 0, 0 }, new[] { c.Updates(0), c.Updates(1), c.Updates(2) });
            Assert.Equal(1, c.InCombat);
        }
        using (var c = new Country(true, true, true))
        {
            // The list moved after the first army's update: the rest comes from where it is now.
            _onHourly = () => { c.Move(); _onHourly = null; };
            Walk(c.Self);
            Assert.Equal(new[] { 2, 0, 1 }, new[] { c.Updates(0), c.Updates(1), c.Updates(2) });
            Assert.Equal(3, c.InCombat);
        }
    }

    [Fact]
    public void NothingIsDoneForNoCountryOrNoneCounted()
    {
        Walk(0);
        using var c = new Country(true);
        Assert.Equal(1, c.Count);
        c.Count = 0;
        Walk(c.Self);
        c.Count = -1;
        Walk(c.Self);
        Assert.Equal(0, c.Updates(0));
        Assert.Equal(0, c.InCombat);
    }

    [Fact]
    public void WhereTheLoopEndsAndWhatItAsksIsCodeOfTheInstalledGame()
    {
        var image = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var site = image.FindAll(Performance.Signatures.CountryArmyLoop)[0];
        var function = image.Function(site);
        Assert.Equal(image.Base + 0x7612E0, function.Begin);
        Assert.Equal(image.Base + 0x76145E, site);
        var (resume, inCombat) = ArmyLoopShield.Read(site, function);
        Assert.Equal(image.Base + 0x7614AA, resume);
        Assert.Equal(image.Base + 0xC59850, inCombat);
        Assert.True(image.InCode(inCombat, 1));
        // The loop's head ends in the short jump to where the loop ends: je +35.
        Assert.Equal("7435", Convert.ToHexString(new ReadOnlySpan<byte>((void*)(site + 21), 2)));
    }
}
