using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- the hashes (HashAccel): the streaming MurmurHash3 and MD5's block transform ----

    /// <summary>
    /// MurmurHash3_stream(hash, carry, data, length) -> void: the running hash and the partial block at carry (its low
    /// two bits: how many bytes it holds) take the data. The match runs from the saves to the compare of the bytes
    /// that would fill the partial block with the length.
    /// </summary>
    [Signature] public const string MurmurHash3Stream =
        "48 89 5C 24 08 48 89 74 24 10 48 89 7C 24 18 4C 89 74 24 20 44 8B 12 48 8B F2 8B 39 45 8B DA 41 83 E3 03 4C 8B F1 41 8B DB F7 DB 83 E3 03 74 58 41 3B D9 7F 53 44 2B CB";

    /// <summary>
    /// MD5::transform(context, block) -> void: the four state words (at +0, +4, +8 and +0xC) go through one 64-byte
    /// block whose sixteen words are read byte by byte from the block (at +2 of it, by fours). The match is the
    /// function's first bytes, to the third state word.
    /// </summary>
    [Signature] public const string Md5Transform =
        "48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 48 89 4C 24 08 57 41 54 41 55 41 56 41 57 48 83 EC 60 8B 29 48 8D 42 02 8B 59 04 4C 8B D1 8B 79 08";
}
