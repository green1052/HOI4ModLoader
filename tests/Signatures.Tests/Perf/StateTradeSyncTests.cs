using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The state trade sync on paper: the hash table answers what a scan of the list answers, and a state may trade on what the game asks of it.</summary>
public unsafe class StateTradeSyncTests
{
    [Fact]
    public void TheHashTableHoldsWhatAScanOfTheListHolds()
    {
        Span<nint> table = stackalloc nint[1024];
        var random = new Random(11);
        for (var round = 0; round < 200; round++)
        {
            table.Clear();
            var members = new List<nint>();
            for (var i = 0; i < random.Next(0, 200); i++)
            {
                // Addresses as the game's: aligned, over a wide range; repeats allowed.
                var state = (nint)(random.NextInt64(0x10000, 0x7FFFFFFFFFFFL) & ~0xFL);
                StateTradeSync.Put(table, state);
                if (!members.Contains(state)) members.Add(state);
            }
            foreach (var state in members) Assert.True(StateTradeSync.In(table, state));
            for (var i = 0; i < 100; i++)
            {
                var state = (nint)(random.NextInt64(0x10000, 0x7FFFFFFFFFFFL) & ~0xFL);
                Assert.Equal(members.Contains(state), StateTradeSync.In(table, state));
            }
        }
    }

    [UnmanagedCallersOnly]
    private static byte Active(byte* state) => *(byte*)(state + 0x3F0);

    [Fact]
    public void AStateMayTradeOnWhatTheGameAsksOfIt()
    {
        var state = (byte*)NativeMemory.AllocZeroed(0x400);
        var definition = (byte*)NativeMemory.AllocZeroed(0x200);
        var resources = (byte*)NativeMemory.AllocZeroed(4 * 16);
        *(nint*)(state + 0x30) = (nint)definition;
        *(nint*)(state + 0x1C0) = (nint)resources;
        nint active = (nint)(delegate* unmanaged<byte*, byte>)&Active;
        Assert.False(StateTradeSync.Eligible(state, active));                                  // nothing and no active item
        *(int*)(definition + 0x104) = 1;
        Assert.True(StateTradeSync.Eligible(state, active));                                   // the definition's count
        *(int*)(definition + 0x104) = -1;
        Assert.False(StateTradeSync.Eligible(state, active));
        state[0x1B4] = 1;
        Assert.True(StateTradeSync.Eligible(state, active));                                   // the state's byte
        state[0x1B4] = 0;
        *(int*)(state + 0x1CC) = 3;
        *(long*)(resources + 2 * 16) = 1;
        Assert.True(StateTradeSync.Eligible(state, active));                                   // the third resource's value
        *(long*)(resources + 2 * 16) = -1;
        Assert.False(StateTradeSync.Eligible(state, active));
        state[0x3F0] = 1;
        Assert.True(StateTradeSync.Eligible(state, active));                                   // the game's ask
        state[0x3F0] = 0;
        Assert.False(StateTradeSync.Eligible(state, active));
    }

    [Fact]
    public void TheSyncAndItsHelpersAreFoundInTheInstalledGame()
    {
        var game = Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe"));
        var at = game.FindAll(Performance.Signatures.StateTradeSync, 1)[0];
        Assert.Equal(0xD1D4D0, at - game.Base);
        var (create, item, destroy, erase, active) = StateTradeSync.Parts(at);
        Assert.Equal(0x25AA6FC, create - game.Base);
        Assert.Equal(0xD07CA0, item - game.Base);
        Assert.Equal(0xD17E40, destroy - game.Base);
        Assert.Equal(0xD21120, erase - game.Base);
        Assert.Equal(0xA28A30, active - game.Base);
    }
}
