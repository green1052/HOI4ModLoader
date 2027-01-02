using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The temporary variable map's guard on made-up data: made without the game when a map is taken already, dropped
/// without it when it took no map or only has a map to release; and the two functions as the installed game has them.
/// </summary>
public unsafe class ScopeGuardTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [Fact]
    public void AGuardIsMadeWithoutTheMapAndDroppedByReleasingIt()
    {
        var storage = (nint)NativeMemory.AllocZeroed((nuint)0x40);
        var guard = (nint)NativeMemory.Alloc((nuint)0x20);
        try
        {
            new Span<byte>((void*)guard, 0x20).Fill(0xAA);
            // No map taken: the game's own constructor.
            Assert.False(ScopeGuard.Make(guard, 1, storage, out _));
            Assert.Equal(0xAA, *(byte*)(guard + 0x1F));                            // untouched
            // A map taken already: the guard zeroed and marked, nothing else.
            *(byte*)(storage + 0x28) = 1;
            Assert.True(ScopeGuard.Make(guard, 1, storage, out var made));
            Assert.Equal(guard, made);
            Assert.Equal((256L, 0L, 0L), (*(long*)guard, *(long*)(guard + 8), *(long*)(guard + 0x10))); // the effect's byte at +1, as the game's guard keeps it
            Assert.Equal((byte)1, *(byte*)(guard + 1));
            Assert.Equal((byte)1, *(byte*)(storage + 0x28));                       // kept
            // Dropped: nothing when it took no map, the flag kept.
            Assert.True(ScopeGuard.Drop(guard, storage));
            Assert.Equal((byte)1, *(byte*)(storage + 0x28));
            // It took a map and is no effect's: released, without the game's destructor.
            *(byte*)guard = 1;
            *(byte*)(guard + 1) = 0;
            *(nint*)(guard + 8) = 0x1234;
            Assert.True(ScopeGuard.Drop(guard, storage));
            Assert.Equal((byte)0, *(byte*)(storage + 0x28));
            // It took a map, is an effect's and has a scope map: the game's own destructor.
            *(byte*)guard = 1;
            *(byte*)(guard + 1) = 1;
            *(byte*)(storage + 0x28) = 1;
            Assert.False(ScopeGuard.Drop(guard, storage));
            Assert.Equal((byte)1, *(byte*)(storage + 0x28));
            // An effect's without a scope map: released.
            *(nint*)(guard + 8) = 0;
            Assert.True(ScopeGuard.Drop(guard, storage));
            Assert.Equal((byte)0, *(byte*)(storage + 0x28));
        }
        finally { NativeMemory.Free((void*)storage); NativeMemory.Free((void*)guard); }
    }

    [Fact]
    public void TheFunctionsAreWhereTheirPatternsSayAndTheOnesTheFormulasMake()
    {
        var image = Game.Value;
        var game = JitLayout.Resolve(image);
        Assert.Equal(game.ScopeGuardConstructor, image.FindAll(Performance.Signatures.ScopeGuardConstructor)[0]);
        Assert.Equal(game.ScopeGuardDestructor, image.FindAll(Performance.Signatures.ScopeGuardDestructor)[0]);
        // The constructor asks for the map first; the destructor releases it through the thread's flag.
        var construct = (byte*)game.ScopeGuardConstructor;
        Assert.Equal(0xE8, construct[0x23]);
        Assert.Equal(image.Base + 0x5995D0, (nint)construct + 0x23 + 5 + *(int*)(construct + 0x24));
        var destruct = (byte*)game.ScopeGuardDestructor;
        Assert.Equal(0xE8, destruct[0x123]);
        Assert.Equal(image.Base + 0x5995B0, (nint)destruct + 0x123 + 5 + *(int*)(destruct + 0x124));
    }
}
