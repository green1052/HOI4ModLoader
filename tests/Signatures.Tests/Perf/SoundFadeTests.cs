using Performance;

namespace Signatures.Tests.Perf;

/// <summary>A sound's fade on paper: the flag is read and set without a call when nothing plays on the sound, and the time is asked for only through a voice of the right kind.</summary>
public class SoundFadeTests
{
    [Fact]
    public unsafe void TheFadeEndsOnceTheFlagIsOffOrTheSelfIsIdleAndTheFlagIsOnlySetHereWhenNothingPlays()
    {
        fixed (byte* memory = new byte[0x200])
        {
            var self = memory;
            var p = memory + 0x20;
            *(byte**)(self + 0x10) = p;
            *(int*)(p + 0x8C) = 0;
            self[8] = 1;

            // Fading in on an active self: the flag is set here, then the time is asked for; set already, the same.
            Assert.False(SoundFade.Settle(self, p, 1));
            Assert.Equal(1, p[0xE8]);
            Assert.False(SoundFade.Settle(self, p, 1));

            // Fading out ends at once, the flag set here on the way.
            Assert.True(SoundFade.Settle(self, p, 0));
            Assert.Equal(0, p[0xE8]);

            // Fading in on an inactive self ends at once too.
            self[8] = 0;
            Assert.True(SoundFade.Settle(self, p, 1));
            Assert.Equal(1, p[0xE8]);

            // Something playing on the sound: the flag is left to the game's call, and the fade goes on.
            self[8] = 1;
            *(int*)(p + 0x8C) = 2;
            Assert.False(SoundFade.Settle(self, p, 0));
            Assert.Equal(1, p[0xE8]);
            self[8] = 0;
            Assert.False(SoundFade.Settle(self, p, 0));
            Assert.Equal(1, p[0xE8]);

            // With the flag already as asked for, fading out ends at once whatever plays.
            p[0xE8] = 0;
            self[8] = 1;
            Assert.True(SoundFade.Settle(self, p, 0));
            Assert.Equal(0, p[0xE8]);
        }
    }

    [Fact]
    public unsafe void TheTimeIsAskedForOnlyThroughAVoiceOfTheRightKindWithABufferAndASource()
    {
        fixed (byte* memory = new byte[0x200])
        {
            var p = memory + 0x20;
            var voice = memory + 0x120;
            var kind = memory + 0x180;
            var source = memory + 0x1A0;
            *(byte**)(p + 0x50) = voice;
            *(byte**)(voice + 0x58) = kind;
            *(int*)(kind + 8) = 0x180;
            *(byte**)(voice + 0x70) = source;
            *(nint*)(p + 0x48) = 1;
            Assert.True(SoundFade.Source(p, out var found));
            Assert.Equal((nint)source, found);

            *(nint*)(p + 0x48) = 0;
            Assert.False(SoundFade.Source(p, out _));
            *(nint*)(p + 0x48) = 1;
            *(int*)(kind + 8) = 0x17F;
            Assert.False(SoundFade.Source(p, out _));
            *(int*)(kind + 8) = 0x180;
            *(byte**)(voice + 0x70) = null;
            Assert.False(SoundFade.Source(p, out _));
        }
    }
}
