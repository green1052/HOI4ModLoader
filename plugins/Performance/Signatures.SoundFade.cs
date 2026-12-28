using HOI4ModLoader;

namespace Performance;

public static partial class Signatures
{
    // ---- a sound's fade (SoundFade): the per-frame update of a sound fading in or out ----

    /// <summary>
    /// CSoundFade::Update(self, flag) -> void: the sound object at +0x10 asked for its fade flag (a call), the
    /// flag set by a call when it differs, then for a fade-out with the self active (its byte at +8) the play
    /// time asked for through a call, and the sound destroyed when the time is up. The match is the object's
    /// read 0x10 into the function, so the calls' offsets from it are fixed.
    /// </summary>
    [Signature] public const string SoundFadeUpdate =
        "48 8B 49 10 48 85 C9 74 ?? E8 ?? ?? ?? ?? 40 3A C7 74 ?? 48 8B 4B 10 40 0F B6 D7 E8 ?? ?? ?? ?? 40 84 FF 74 ?? 80 7B 08 00 74";
}
