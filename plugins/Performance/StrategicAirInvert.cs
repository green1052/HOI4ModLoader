using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The strategic air manager's hourly worker: the game goes through the countries of its chunk and, for each, the
/// regions and their wings, looking for the wing that names the country; here the chunk's countries are taken 64 at a
/// time, and each region's wings are gone through once for all of them, with the same writes to the same flags.
/// </summary>
internal sealed unsafe class StrategicAirInvert
{
    [Function(CallingConventions.Microsoft)] internal delegate void WorkerFn(nint function);

    private IHook<WorkerFn>? _hook;

    /// <summary>Installs the worker; without the game's code as expected it stays off.</summary>
    internal void Install(Logger log) => Part.Try(log, "the strategic air's hourly worker", () => _hook = Patches.Hook<WorkerFn>(Sig.Find(Signatures.StrategicAirWorker), Update));

    /// <summary>
    /// The worker over the state at +0x8 of the function object: chunks are taken from the shared cursor (the int at
    /// +0) by a lock xadd of the step (the int at +0x20) until the end (the int at +0x18); a chunk's countries, 64 at
    /// a time, are matched against each region's wings (the regions at +0x28: their array at +0, the count at +0xC; a
    /// region's wings at +0xB0, the count at +0xBC, and its country data at +0xE0, 0xA0 bytes per country with the
    /// flag at +0x9A). A country whose flag is set is left; the first wing (one whose int at +0x14 is set) whose
    /// targets (at +0x58, the count at +0x64, an int every 8 bytes) name the country, and whose owner (the object at
    /// +0x30, its id at +0x60) is not the country, gives the flag its value: the wing's byte at +0x12 inverted, its
    /// lowest bit.
    /// </summary>
    internal static void Update(nint function)
    {
        var state = (byte*)(*(nint*)(function + 8));
        var cursor = (int*)state;
        var end = *(int*)(state + 0x18);
        var step = *(int*)(state + 0x20);
        var regions = (byte*)(*(nint*)(state + 0x28));
        var regionList = (byte**)(*(nint*)regions);
        var regionCount = *(int*)(regions + 0xC);
        while (true)
        {
            var chunkStart = Interlocked.Add(ref *cursor, step) - step;
            if (chunkStart >= end) break;
            var chunkEnd = chunkStart + step;
            if (chunkEnd > end) chunkEnd = end;
            if (regionCount <= 0) continue;
            for (var subStart = chunkStart; subStart < chunkEnd; subStart += 64)
            {
                var subLength = chunkEnd - subStart > 64 ? 64 : chunkEnd - subStart;
                for (var r = 0; r < regionCount; r++)
                {
                    var region = regionList[r];
                    var wingCount = *(int*)(region + 0xBC);
                    if (wingCount <= 0) continue;
                    var countryData = *(byte**)(region + 0xE0);
                    ulong remaining = 0;
                    var flag = countryData + subStart * 0xA0L + 0x9A;
                    for (var k = 0; k < subLength; k++, flag += 0xA0)
                        if (*flag == 0) remaining |= 1UL << k;
                    if (remaining == 0) continue;
                    var wings = (byte**)(*(nint*)(region + 0xB0));
                    for (var w = 0; w < wingCount; w++)
                    {
                        var wing = wings[w];
                        if (*(int*)(wing + 0x14) == 0) continue;
                        var targetCount = *(int*)(wing + 0x64);
                        if (targetCount <= 0) continue;
                        var ownerId = *(int*)(*(nint*)(wing + 0x30) + 0x60);
                        var value = (byte)(~wing[0x12] & 1);
                        var targets = (int*)(*(nint*)(wing + 0x58));
                        for (var t = 0; t < targetCount; t++)
                        {
                            var country = *(int*)((byte*)targets + t * 8L);
                            var relative = (uint)(country - subStart);
                            if (relative >= (uint)subLength) continue;
                            var bit = 1UL << (int)relative;
                            if ((remaining & bit) == 0 || country == ownerId) continue;
                            countryData[country * 0xA0L + 0x9A] = value;
                            remaining &= ~bit;
                            if (remaining == 0) break;
                        }
                        if (remaining == 0) break;
                    }
                }
            }
        }
    }
}
