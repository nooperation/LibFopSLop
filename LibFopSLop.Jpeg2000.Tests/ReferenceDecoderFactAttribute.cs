namespace LibFopSLop.Jpeg2000.Tests;

/// <summary>A cross-check against the reference decoder, reported as skipped (not passed) where it is not built.</summary>
internal sealed class ReferenceDecoderFactAttribute : FactAttribute
{
    public const string Tool = @"D:\libs\openjpeg\build\bin\Release\opj_decompress.exe";

    public ReferenceDecoderFactAttribute()
    {
        if (File.Exists(Tool) == false)
        {
            Skip = $"The reference decoder is not at {Tool}.";
        }
    }
}
