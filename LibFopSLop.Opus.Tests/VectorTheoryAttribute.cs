using Xunit;

namespace LibFopSLop.Opus.Tests;

/// <summary>A theory over the official test vectors, reported as skipped (not passed) where they are not present.</summary>
internal sealed class VectorTheoryAttribute : TheoryAttribute
{
    public VectorTheoryAttribute()
    {
        if (Directory.Exists(OpusVectorTests.VectorDirectory) == false)
        {
            Skip = $"The Opus test vectors are not at {OpusVectorTests.VectorDirectory} (set LIBFOPSLOP_OPUS_VECTORS).";
        }
    }
}
