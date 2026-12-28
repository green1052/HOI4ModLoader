using System.Runtime.InteropServices;
using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>
/// The three scope kinds an effect wants most, on made-up scopes; and what the installed game's CEffect::Execute
/// calls, as its bytes show it.
/// </summary>
public unsafe class EffectChainTests
{
    private static readonly Lazy<Image> Game = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));

    [Fact]
    public void AScopeIsOneOfTheThreeKindsAnEffectWantsMost()
    {
        var scope = (nint)NativeMemory.AllocZeroed(0x100);
        try
        {
            Assert.False(EffectChain.ScopeMatches(2, scope));
            Assert.False(EffectChain.ScopeMatches(4, scope));
            Assert.False(EffectChain.ScopeMatches(0x40, scope));
            *(int*)(scope + 0xA8) = 3;                               // a state
            Assert.True(EffectChain.ScopeMatches(2, scope));
            Assert.False(EffectChain.ScopeMatches(4, scope));
            *(int*)(scope + 8) = 1;                                  // a country
            Assert.True(EffectChain.ScopeMatches(4, scope));
            Assert.True(EffectChain.ScopeMatches(2 | 4 | 8, scope)); // any one of the wanted kinds does
            *(nint*)(scope + 0x48) = (nint)0x1234;                   // an object
            Assert.True(EffectChain.ScopeMatches(0x40, scope));
            *(int*)(scope + 0xA8) = 0;
            *(int*)(scope + 8) = 0;
            *(nint*)(scope + 0x48) = 0;
            Assert.False(EffectChain.ScopeMatches(2 | 4 | 0x40, scope));
            Assert.False(EffectChain.ScopeMatches(8, scope));        // not one of the three: the game's check says
            *(int*)(scope + 8) = -1;
            Assert.False(EffectChain.ScopeMatches(4, scope));
        }
        finally { NativeMemory.Free((void*)scope); }
    }

    [Fact]
    public void ThePartsAreTheOnesTheGamesExecuteCalls()
    {
        var image = Game.Value;
        nint Find(string pattern) => image.FindAll(pattern)[0];
        var execute = Find(Performance.Signatures.EffectExecute);
        Assert.Equal(execute, image.Function(execute).Begin);
        // The scope guard's constructor and destructor: the first and the last function the formulas' evaluation calls.
        var formula = Find(Performance.Signatures.FormulaEvaluation);
        nint first = 0, last = 0;
        for (var i = 0; i + 5 <= 0x240; i++)
        {
            if (*(byte*)(formula + i) != 0xE8) continue;
            var target = formula + i + 5 + *(int*)(formula + i + 1);
            if (!image.InCode(target, 1)) continue;
            first = first == 0 ? target : first;
            last = target;
        }
        var parts = EffectChain.Read(execute, first);
        Assert.Equal(first, parts.GuardConstructor);
        Assert.Equal(parts.ScopeCheck, image.Function(parts.ScopeCheck).Begin);
        Assert.True(image.InCode(parts.ScopeCheck, 1) && image.InData(parts.EffectLog, 1));
        // The destructor is called too, after the effect's own execution.
        var called = false;
        for (var i = 0; i + 5 <= 0x749; i++)
            if (*(byte*)(execute + i) == 0xE8 && execute + i + 5 + *(int*)(execute + i + 1) == last) called = true;
        Assert.True(called);
        Assert.Throws<InvalidOperationException>(() => EffectChain.Read(execute, execute));
        var list = Find(Performance.Signatures.ScriptedEffectList);
        Assert.Equal(list, image.Function(list).Begin);
    }
}
