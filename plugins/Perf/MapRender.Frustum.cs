using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using HOI4ModLoader;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace Performance;

/// <summary>
/// The map's frustum culling (FrustumCull): for a range of provinces, which camera sees each, their visibility flags,
/// the list of the visible ones and the list of those kept without being seen.
/// </summary>
internal static unsafe partial class MapRender
{
    /// <summary>The range of provinces one call culls: from <see cref="Start"/> up to <see cref="End"/>.</summary>
    [StructLayout(LayoutKind.Sequential)] internal struct Range { internal int Start, End; }

    [Function(CallingConventions.Microsoft)] internal delegate void CullFn(nint ctx, ref Range range);

    /// <summary>One entry of the visible list: the province, a pad, and the camera that sees it.</summary>
    [StructLayout(LayoutKind.Sequential)] internal struct Visible { internal int Province; internal uint Pad; internal nint Camera; }

    /// <summary>A camera's four planes with their coefficients side by side, and the rest the culling needs of it.</summary>
    private readonly struct Planes
    {
        internal readonly nint Camera;
        internal readonly int Index;
        internal readonly float X, Z, HeightSquared;
        internal readonly Vector128<float> X4, YRoof4, Z4, D4, PositiveX, PositiveZ;

        internal Planes(byte* camera, int index)
        {
            Camera = (nint)camera;
            Index = index;
            X = *(float*)(camera + CameraX);
            Z = *(float*)(camera + CameraZ);
            var height = (*(float*)(camera + CameraY) - 9.5f) * 0.5f; // the camera's height above the ground, halved
            HeightSquared = height * height;
            var plane = (float*)(camera + CameraPlanes);
            X4 = Vector128.Create(plane[0], plane[4], plane[8], plane[12]);
            var y = Vector128.Create(plane[1], plane[5], plane[9], plane[13]);
            Z4 = Vector128.Create(plane[2], plane[6], plane[10], plane[14]);
            D4 = Vector128.Create(plane[3], plane[7], plane[11], plane[15]);
            PositiveX = Sse.CompareGreaterThan(X4, Vector128<float>.Zero);
            PositiveZ = Sse.CompareGreaterThan(Z4, Vector128<float>.Zero);
            YRoof4 = Sse.Multiply(y, Sse.AndNot(Sse.CompareGreaterThan(y, Vector128<float>.Zero), Vector128.Create(Roof)));
        }
    }

    private const int Batch = 64, MaxCameras = 3;
    private const float Roof = 70f; // how high what stands on a province reaches

    // ---- the context: the system, the bounds, the flags, and the two lists with their counts ----
    private const int SystemAt = 0x00, BoundsAt = 0x08, FlagsAt = 0x10, VisibleCountAt = 0x18, VisibleListAt = 0x20, ExtraCountAt = 0x28, ExtraListAt = 0x30;
    // ---- the system: the cameras and the provinces ----
    private const int CamerasAt = 0x20, ProvincesAt = 0x68;
    // ---- a camera: its position, its four planes (x, y, z, d each); the second and the third follow the first at 0x220, and a split view's flags ----
    private const int CameraX = 0x180, CameraY = 0x184, CameraZ = 0x188, CameraPlanes = 0x1B8;
    private const int MainCamera = 0x10, SecondCamera = 0x230, ThirdCamera = 0x450, SplitView = 0x6F8, SecondSlotOn = 0x670, ThirdSlotOn = 0x671;
    // ---- a province's bounds: the square it covers on the map, and its centre ----
    private const int MinX = 0x88, MinZ = 0x8C, SizeX = 0x90, SizeZ = 0x94, CentreX = 0xB8, CentreZ = 0xBC;
    private const int ProvinceFlag = 0x1761; // the province's byte whose bit 2 keeps it in the list whatever the planes say

    // The game calls this on its task workers for as long as it runs: nothing here allocates.
    internal static void Cull(nint ctx, ref Range range)
    {
        var start = range.Start;
        var end = range.End;
        if (start == end) return;

        var system = *(nint*)(ctx + SystemAt);
        var provinces = (byte**)(*(nint*)(system + ProvincesAt));
        var cameras = *(byte**)(system + CamerasAt);
        var bounds = *(nint**)(*(nint*)(ctx + BoundsAt));
        var flags = *(byte**)(*(nint*)(ctx + FlagsAt));
        var visibleCount = *(int**)(ctx + VisibleCountAt);
        var visibleList = *(Visible**)(*(nint*)(ctx + VisibleListAt));
        var extraCount = *(int**)(ctx + ExtraCountAt);
        var extraList = *(int**)(*(nint*)(ctx + ExtraListAt));

        // The main camera; with a split view, the second and the third where their flags are set.
        Span<Planes> planes = stackalloc Planes[MaxCameras];
        var count = 1;
        planes[0] = new Planes(cameras + MainCamera, 0);
        if (cameras[SplitView] != 0)
        {
            if (cameras[SecondSlotOn] != 0) planes[count++] = new Planes(cameras + SecondCamera, 1);
            if (cameras[ThirdSlotOn] != 0) planes[count++] = new Planes(cameras + ThirdCamera, 2);
        }
        var main = (nint)(cameras + MainCamera);

        var visible = stackalloc Visible[Batch];
        var extra = stackalloc int[Batch];
        int queued = 0, queuedExtra = 0;

        for (var index = start; index != end; index++)
        {
            var bound = bounds[index];
            var minX = *(int*)(bound + MinX);
            var minZ = *(int*)(bound + MinZ);
            var maxX = minX + *(int*)(bound + SizeX);
            var maxZ = minZ + *(int*)(bound + SizeZ);
            var minX4 = Vector128.Create((float)minX);
            var maxX4 = Vector128.Create((float)maxX);
            var minZ4 = Vector128.Create((float)minZ);
            var maxZ4 = Vector128.Create((float)maxZ);

            var bestCamera = main;
            var best = 0;
            bool seen;
            if (count == 1) seen = Inside(planes[0], minX4, maxX4, minZ4, maxZ4);
            else
            {
                // Of the cameras that see the province, the nearest; an exact tie of distance goes to the lower slot.
                seen = false;
                var bestDistance = -1f;
                var centreX = *(int*)(bound + CentreX);
                var centreZ = *(int*)(bound + CentreZ);
                for (var c = 0; c < count; c++)
                {
                    var dx = planes[c].X - centreX;
                    var dz = planes[c].Z - centreZ;
                    var distance = (planes[c].HeightSquared + dx * dx) + dz * dz;
                    if (Inside(planes[c], minX4, maxX4, minZ4, maxZ4))
                    {
                        if (!seen || bestDistance > distance)
                        {
                            bestCamera = planes[c].Camera;
                            seen = true;
                            best = planes[c].Index;
                            bestDistance = distance;
                        }
                    }
                    else if (0f > bestDistance) bestDistance = distance;
                }
            }

            var kept = (provinces[index][ProvinceFlag] & 2) != 0;
            var flag = flags + index;
            *flag = (byte)(*flag | (seen ? 2 : 0) | 1 << (best + 2));

            if (seen || kept)
            {
                visible[queued++] = new Visible { Province = index, Camera = bestCamera };
                if (queued == Batch) { Flush(visible, queued, visibleCount, visibleList); queued = 0; }
                if (!seen)
                {
                    extra[queuedExtra++] = index;
                    if (queuedExtra == Batch) { Flush(extra, queuedExtra, extraCount, extraList); queuedExtra = 0; }
                }
            }
        }
        Flush(visible, queued, visibleCount, visibleList);
        Flush(extra, queuedExtra, extraCount, extraList);
    }

    /// <summary>The province's corner farthest along each of the four planes: seen when none lies beyond its plane.</summary>
    private static bool Inside(in Planes p, Vector128<float> minX, Vector128<float> maxX, Vector128<float> minZ, Vector128<float> maxZ)
    {
        var x = Sse.Or(Sse.And(p.PositiveX, minX), Sse.AndNot(p.PositiveX, maxX));
        var z = Sse.Or(Sse.And(p.PositiveZ, minZ), Sse.AndNot(p.PositiveZ, maxZ));
        var dot = Sse.Add(Sse.Add(Sse.Add(Sse.Multiply(x, p.X4), p.YRoof4), Sse.Multiply(z, p.Z4)), p.D4);
        return Sse.MoveMask(Sse.CompareGreaterThan(dot, Vector128<float>.Zero)) == 0;
    }

    /// <summary>
    /// Claims <paramref name="count"/> places at the shared counter, one locked step for the whole batch, and copies
    /// the batch there. Nothing for an empty batch.
    /// </summary>
    private static void Flush<T>(T* items, int count, int* counter, T* list) where T : unmanaged
    {
        if (count <= 0) return;
        var first = Interlocked.Add(ref *counter, count) - count;
        new ReadOnlySpan<T>(items, count).CopyTo(new Span<T>(list + first, count));
    }
}
