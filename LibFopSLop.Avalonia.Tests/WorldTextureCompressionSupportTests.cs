using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTextureCompressionSupportTests
{
    private const string AngleD3D11Renderer = "ANGLE (NVIDIA, NVIDIA GeForce RTX 3070 Direct3D11 vs_5_0 ps_5_0, D3D11)";
    private const string AngleD3D11Extensions =
        "GL_OES_element_index_uint GL_EXT_texture_compression_dxt1 GL_ANGLE_texture_compression_dxt3 "
        + "GL_ANGLE_texture_compression_dxt5 GL_EXT_texture_filter_anisotropic";

    [Fact]
    public void AngleOnD3D11ReportsBcAndEmulatedEtc2()
    {
        var capabilities = WorldTextureCompressionSupport.Detect(
            AngleD3D11Extensions,
            AngleD3D11Renderer,
            isOpenGlEs: true,
            majorVersion: 3,
            compressedUploadAvailable: true);

        Assert.True(capabilities.Bc);
        Assert.True(capabilities.Angle);
        // GLES 3 makes ETC2 mandatory, but ANGLE on D3D11 decompresses it to RGBA on upload.
        Assert.True(capabilities.Etc2Available);
        Assert.False(capabilities.Etc2Native);
    }

    [Fact]
    public void AngleDxt5WithoutCompressedEntryPointReportsNoFormats()
    {
        var capabilities = WorldTextureCompressionSupport.Detect(
            AngleD3D11Extensions,
            AngleD3D11Renderer,
            isOpenGlEs: true,
            majorVersion: 3,
            compressedUploadAvailable: false);

        Assert.False(capabilities.Bc);
        Assert.False(capabilities.Etc2Available);
        Assert.False(capabilities.Etc2Native);
    }

    [Fact]
    public void NativeMobileGles3PrefersEtc2WithoutS3tc()
    {
        var capabilities = WorldTextureCompressionSupport.Detect(
            "GL_OES_EGL_image GL_KHR_texture_compression_astc_ldr GL_EXT_color_buffer_float",
            "Mali-G78",
            isOpenGlEs: true,
            majorVersion: 3,
            compressedUploadAvailable: true);

        Assert.False(capabilities.Bc);
        Assert.False(capabilities.Angle);
        Assert.True(capabilities.Etc2Available);
        Assert.True(capabilities.Etc2Native);
    }

    [Fact]
    public void DesktopGlTreatsEs3CompatibilityEtc2AsEmulated()
    {
        var capabilities = WorldTextureCompressionSupport.Detect(
            "GL_ARB_ES3_compatibility GL_EXT_texture_compression_s3tc",
            "NVIDIA GeForce RTX 3070/PCIe/SSE2",
            isOpenGlEs: false,
            majorVersion: 4,
            compressedUploadAvailable: true);

        Assert.True(capabilities.Bc);
        Assert.True(capabilities.Etc2Available);
        Assert.False(capabilities.Etc2Native);
    }

    [Fact]
    public void AngleNonD3DBackendWithNativeEtcExtensionIsNative()
    {
        var capabilities = WorldTextureCompressionSupport.Detect(
            "GL_ANGLE_compressed_texture_etc GL_OES_element_index_uint",
            "ANGLE (ARM, Vulkan 1.1.0 (Mali-G78 (0x92020010)), Mali-G78)",
            isOpenGlEs: true,
            majorVersion: 3,
            compressedUploadAvailable: true);

        Assert.False(capabilities.Bc);
        Assert.True(capabilities.Etc2Available);
        Assert.True(capabilities.Etc2Native);
    }

    [Fact]
    public void Gles2WithoutEtc2ExtensionReportsNoEtc2()
    {
        var capabilities = WorldTextureCompressionSupport.Detect(
            "GL_OES_compressed_ETC1_RGB8_texture",
            "Adreno (TM) 306",
            isOpenGlEs: true,
            majorVersion: 2,
            compressedUploadAvailable: true);

        Assert.False(capabilities.Bc);
        Assert.False(capabilities.Etc2Available);
        Assert.False(capabilities.Etc2Native);
    }

    [Fact]
    public void NullStringsReportNothing()
    {
        var capabilities = WorldTextureCompressionSupport.Detect(
            null,
            null,
            isOpenGlEs: false,
            majorVersion: 3,
            compressedUploadAvailable: true);

        Assert.Equal(new WorldTextureCompressionCapabilities(false, false, false, false), capabilities);
    }

    [Theory]
    [InlineData(1024, 1024, false)]
    [InlineData(1024, 1024, true)]
    [InlineData(4, 4, false)]
    [InlineData(4, 4, true)]
    [InlineData(2, 2, false)]
    [InlineData(4, 1, false)]
    [InlineData(4, 2, true)]
    [InlineData(517, 513, true)]
    public void CompressesWhenBcIsSmallerOnBcCapableOrUnknownHost(int width, int height, bool hasAlpha)
    {
        Assert.Equal(
            WorldBcCompressionDecision.Compress,
            WorldTextureCompressionSupport.Decide(width, height, hasAlpha, hostWantsBc: true));
    }

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(2, 1, false)]
    [InlineData(1, 2, false)]
    [InlineData(1, 1, true)]
    [InlineData(2, 2, true)]
    [InlineData(4, 1, true)]
    [InlineData(1, 4, true)]
    public void SkipsSubBlockTexturesWhereBcIsNotSmaller(int width, int height, bool hasAlpha)
    {
        Assert.Equal(
            WorldBcCompressionDecision.SkipNotSmaller,
            WorldTextureCompressionSupport.Decide(width, height, hasAlpha, hostWantsBc: true));
    }

    [Fact]
    public void SkipsEveryTextureOnHostWithoutBc()
    {
        Assert.Equal(
            WorldBcCompressionDecision.SkipNoBcHost,
            WorldTextureCompressionSupport.Decide(1024, 1024, hasAlpha: false, hostWantsBc: false));
        Assert.Equal(
            WorldBcCompressionDecision.SkipNoBcHost,
            WorldTextureCompressionSupport.Decide(512, 256, hasAlpha: true, hostWantsBc: false));
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(4, -1)]
    [InlineData(16385, 4)]
    public void RejectsInvalidDimensions(int width, int height)
    {
        Assert.Equal(
            WorldBcCompressionDecision.SkipInvalid,
            WorldTextureCompressionSupport.Decide(width, height, hasAlpha: false, hostWantsBc: true));
    }

    [Fact]
    public void SkippedSubBlockSizesMatchCompressorPayloadSize()
    {
        // The decision's size model must agree with what the compressor actually emits.
        foreach (var (width, height, hasAlpha) in new[] { (1, 1, false), (2, 1, false), (2, 2, false), (4, 2, true), (2, 2, true) })
        {
            var rgba = new byte[width * height * 4];
            var compressed = WorldTextureCompressor.Compress(width, height, rgba, hasAlpha, mipLevels: null);
            Assert.NotNull(compressed);
            var smaller = compressed.Levels[0].Length < rgba.Length;
            var decision = WorldTextureCompressionSupport.Decide(width, height, hasAlpha, hostWantsBc: true);
            Assert.Equal(smaller, decision == WorldBcCompressionDecision.Compress);
        }
    }
}
