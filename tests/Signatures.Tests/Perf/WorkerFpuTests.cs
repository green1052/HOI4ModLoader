using Performance;

namespace Signatures.Tests.Perf;

/// <summary>The workers' FPU state on paper: only the control bits are forced, the status flags stay as they are.</summary>
public class WorkerFpuTests
{
    [Fact]
    public void TheControlBitsBecomeRoundToNearestWithAllMaskedAndTheFlagsStay()
    {
        Assert.Equal(0x1F80u, WorkerFpu.Canonicalised(0x1F80u));
        Assert.False(WorkerFpu.Needs(0x1F80u));
        Assert.False(WorkerFpu.Needs(0x1F80u | 0x3Fu));
        // Round down, an exception unmasked and flush-to-zero on: all forced back; the flags (low six bits) kept.
        Assert.Equal(0x1F80u | 0x21u, WorkerFpu.Canonicalised(0x2041u | 0x21u));
        Assert.True(WorkerFpu.Needs(0x2041u));
        // Bits above the control ones are kept too.
        Assert.Equal(0x1F80u | 0x10000u, WorkerFpu.Canonicalised(0x1F80u | 0x10000u));
    }
}
