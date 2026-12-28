using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// A sound that is fading in or out asks its object for its fade flag and sets it there through two calls, and,
/// while fading out, asks for its play time through another that looks the time source up first. Here the flag
/// (the byte at +0xE8) is read and, when nothing is playing on the sound (the count at +0x8C not above 0), set
/// without a call; the time source's checks are made here too, and only the time itself is still asked for.
/// </summary>
internal sealed unsafe class SoundFade
{
    [Function(CallingConventions.Microsoft)] internal delegate void FadeFn(nint self, byte flag);
    [Function(CallingConventions.Microsoft)] internal delegate void SetFlagFn(nint sound, byte flag);
    [Function(CallingConventions.Microsoft)] internal delegate void DestroyFn(nint sound);
    [Function(CallingConventions.Microsoft)] internal delegate double TimeFn(nint source, double* duration);

    private const int Object = 0x10, Active = 8, Flag = 0xE8, Playing = 0x8C, Voice = 0x50, Kind = 0x58, Buffer = 0x48, SourceAt = 0x70;
    private SetFlagFn _setFlag = null!;
    private DestroyFn _destroy = null!;
    private TimeFn _time = null!;
    private IHook<FadeFn>? _fade;

    internal void Install(Logger log)
    {
        Part.Try(log, "a sound's fade", () =>
        {
            // The match is the read of the sound object, 0x10 into the function; the three calls follow it.
            var anchor = Sig.Find(Signatures.SoundFadeUpdate);
            var setFlag = (byte*)anchor + 0x1B;
            var time = (byte*)anchor + 0x3D;
            var destroy = (byte*)anchor + 0x4E;
            if (*setFlag != 0xE8 || *time != 0xE8 || *destroy != 0xE8) throw new InvalidOperationException("the fade's calls are not where they were expected");
            _setFlag = Patches.Function<SetFlagFn>(Target(setFlag));
            _destroy = Patches.Function<DestroyFn>(Target(destroy));
            // The time's function checks the voice's kind and the buffer, then jumps to the time source's own.
            var jump = (byte*)Target(time) + 0x1F;
            if (*jump != 0x0F || jump[1] != 0x85) throw new InvalidOperationException("the time source's call is not where it was expected");
            _time = Patches.Function<TimeFn>(Target(jump));
            _fade = Patches.Hook<FadeFn>(Sig.Function(anchor).Begin, Fade);
        });
    }

    /// <summary>Where the <c>call rel32</c> at <paramref name="call"/> goes.</summary>
    private static nint Target(byte* call) => (nint)(call + 5 + *(int*)(call + 1));

    private void Fade(nint self, byte flag)
    {
        var p = *(byte**)(self + Object);
        if (p == null) return;
        if (Settle((byte*)self, p, flag)) return;
        Slow((byte*)self, flag);
    }

    /// <summary>
    /// Whether the fade ends here: the flag already is <paramref name="flag"/> and nothing is to be done for it, or
    /// it is set here (nothing playing on the sound) and then nothing is to be done.
    /// </summary>
    internal static bool Settle(byte* self, byte* p, byte flag)
    {
        if (p[Flag] == flag) return flag == 0 || self[Active] == 0;
        if (*(int*)(p + Playing) <= 0)
        {
            p[Flag] = flag;
            return flag == 0 || self[Active] == 0;
        }
        return false;
    }

    private void Slow(byte* self, byte flag)
    {
        var p = *(byte**)(self + Object);
        if (p[Flag] != flag)
        {
            if (*(int*)(p + Playing) <= 0) p[Flag] = flag;
            else
            {
                _setFlag((nint)p, flag);
                p = *(byte**)(self + Object);
            }
        }
        if (flag == 0 || self[Active] == 0) return;
        var current = 0.0;
        var duration = 0.0;
        if (Source(p, out var source)) current = _time(source, &duration);
        if (current >= duration)
        {
            _destroy((nint)p);
            *(byte**)(self + Object) = null;
        }
    }

    /// <summary>Whether the sound's time may be asked for: a voice of kind 0x180 with a buffer and a time source.</summary>
    internal static bool Source(byte* p, out nint source)
    {
        source = 0;
        var voice = *(byte**)(p + Voice);
        var kind = *(byte**)(voice + Kind);
        if (*(int*)(kind + 8) != 0x180 || *(byte**)(p + Buffer) == null) return false;
        source = *(nint*)(voice + SourceAt);
        return source != 0;
    }
}
