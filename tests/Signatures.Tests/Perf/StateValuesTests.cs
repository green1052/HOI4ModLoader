using HOI4ModLoader;
using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The state's values on paper: the bucket a tag's modifier is in, the base amount of a resource, and where the game asks the modifier's value.</summary>
public unsafe class StateValuesTests
{
    private static readonly Lazy<Image> Exe = new(() => Image.Load(Path.Combine(InstalledGame.Dir, "hoi4.exe")));
    private const int TagToIndex = 0x340, Table = 0x348;

    /// <summary>A game state whose tag table maps the raw tags 1 and 2 to the country 0 and 3 to the country 1.</summary>
    private static byte[] Game()
    {
        var game = new byte[0x400];
        fixed (byte* g = game)
        {
            *(nint*)(g + TagToIndex) = (nint)(g + Table);
            *(int*)(g + Table + 4) = 0;
            *(int*)(g + Table + 8) = 0;
            *(int*)(g + Table + 12) = 1;
        }
        return game;
    }

    [Fact]
    public void TheBucketIsFoundByTheTagOrItsCountryAndOtherwiseTheStatesOwnModifierIsGiven()
    {
        var game = Game();
        var state = stackalloc byte[0x900];
        var buckets = stackalloc byte[0xD0 * 6];
        var tag = stackalloc byte[8];
        fixed (byte* g = game)
        {
            var s = (nint)state;
            *(nint*)(state + 0x8D0) = (nint)buckets;
            *(int*)(state + 0x8DC) = 3;                                    // the mask leaves four buckets
            buckets[4] = 0xFF;                                             // the bucket 0 is empty
            buckets[0xD0 + 4] = 0;                                         // the bucket 1 holds nothing
            // A bucket's byte at +4 is one more than the distance of its tag from its place: the tag 3 (place 1) one past it, the tag 2 (place 0) three past it.
            buckets[2 * 0xD0 + 4] = 2; *(uint*)(buckets + 2 * 0xD0 + 8) = 3;
            buckets[3 * 0xD0 + 4] = 4; *(uint*)(buckets + 3 * 0xD0 + 8) = 2;
            *(int*)tag = 3;
            Assert.Equal(s + 0x558, StateValues.Bucket(s, (nint)tag, (nint)g, TagToIndex)); // index 1: the empty bucket ends the search
            *(int*)tag = 1;
            Assert.Equal(s + 0x558, StateValues.Bucket(s, (nint)tag, (nint)g, TagToIndex)); // index 0: the same

            buckets[4] = 4; *(uint*)(buckets + 8) = 3;                     // the bucket 0: the tag 3 three past its place
            buckets[0xD0 + 4] = 2; *(uint*)(buckets + 0xD0 + 8) = 1;       // the bucket 1: the tag 1 one past its place
            *(int*)tag = 1;
            Assert.Equal((nint)(buckets + 0xD0 + 0x20), StateValues.Bucket(s, (nint)tag, (nint)g, TagToIndex)); // its own tag, past another
            *(int*)tag = 2;
            Assert.Equal((nint)(buckets + 0xD0 + 0x20), StateValues.Bucket(s, (nint)tag, (nint)g, TagToIndex)); // the tag 1 is of the same country
            *(int*)tag = 3;
            Assert.Equal((nint)(buckets + 2 * 0xD0 + 0x20), StateValues.Bucket(s, (nint)tag, (nint)g, TagToIndex)); // index 1, past the tag 1
            *(int*)tag = 0;
            Assert.Equal(s + 0x558, StateValues.Bucket(s, (nint)tag, (nint)g, TagToIndex)); // the tag 0 (index 0) matches no other tag

            *(nint*)(state + 0x8D0) = 0;
            *(int*)tag = 1;
            Assert.Equal(s + 0x558, StateValues.Bucket(s, (nint)tag, (nint)g, TagToIndex)); // no buckets
            *(nint*)(state + 0x8D0) = (nint)buckets;
            *(int*)(state + 0x8DC) = -1;
            Assert.Equal(s + 0x558, StateValues.Bucket(s, (nint)tag, (nint)g, TagToIndex)); // no mask
        }
    }

    [Fact]
    public void TheResourceBaseIsTheFirstPairsAmountForItsIdAndZeroWhenItIsNotThere()
    {
        var state = stackalloc byte[0x40];
        var definition = stackalloc byte[0x110];
        var pairs = stackalloc byte[16 * 3];
        var resource = stackalloc byte[0x10];
        *(nint*)(state + 0x30) = (nint)definition;
        *(nint*)(definition + 0xF8) = (nint)pairs;
        *(int*)(definition + 0x104) = 3;
        (long Amount, int Id)[] data = [(100, 5), (-7, 9), (123456789, 5)];
        for (var i = 0; i < 3; i++)
        {
            *(long*)(pairs + 16 * i) = data[i].Amount;
            *(int*)(pairs + 16 * i + 8) = data[i].Id;
        }
        *(int*)(resource + 8) = 5;
        Assert.Equal(100, StateValues.Base((nint)state, (nint)resource));
        *(int*)(resource + 8) = 9;
        Assert.Equal(-7, StateValues.Base((nint)state, (nint)resource));
        *(int*)(resource + 8) = 8;
        Assert.Equal(0, StateValues.Base((nint)state, (nint)resource));
        *(int*)(definition + 0x104) = 0;
        Assert.Equal(0, StateValues.Base((nint)state, (nint)resource));
    }

    /// <summary>
    /// The hook calls what the game calls: CState::GetModifierValue asks CModifier::GetValue through the one call to
    /// it in its body, which lands at +0xEE in the installed exe (not +0x1EE, where nothing is called), and the
    /// target is the function the modifier shadow hooks too.
    /// </summary>
    [Fact]
    public void TheModifiersValueIsAskedThroughTheFunctionsOneCallToTheGamesGetValue()
    {
        var image = Exe.Value;
        var at = image.FindAll(Performance.Signatures.StateModifierValue)[0];
        var value = image.FindAll(Performance.Signatures.ModifierGetValue)[0];
        Assert.Equal(0x5A68B0, value - image.Base);
        var whole = (int)(image.Function(at).End - at);
        var call = StateValues.Called((byte*)at, whole, value);
        Assert.Equal(0xEE, call - (byte*)at);
        Assert.Equal(value, (nint)call + 5 + *(int*)(call + 1));
        Assert.Throws<InvalidOperationException>(() => StateValues.Called((byte*)at, whole, at));           // no call goes to the function itself
        Assert.Throws<InvalidOperationException>(() => StateValues.Called((byte*)at, 0xEE, value));         // the call is not before where it is
    }
}
