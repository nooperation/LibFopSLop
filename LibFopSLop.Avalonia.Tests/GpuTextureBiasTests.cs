using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// The GPU texture discard bias: over budget, off-screen textures shrink first and on-screen ones only as the bias
/// grows (official LLViewerTextureList::updateImageDecodePriority applies the bias to off-screen faces first).
/// </summary>
public sealed class GpuTextureBiasTests
{
    [Theory]
    // No bias: every bucket keeps the limit.
    [InlineData(0, 4, 1024)]
    [InlineData(0, 0, 1024)]
    // Bias 1: only off-screen textures shrink.
    [InlineData(1, 4, 128)]
    [InlineData(1, 3, 1024)]
    [InlineData(1, 0, 1024)]
    // Bias 2: medium and small on-screen textures drop to a quarter.
    [InlineData(2, 2, 256)]
    [InlineData(2, 3, 256)]
    [InlineData(2, 1, 1024)]
    // Bias 3: near/large textures are halved too.
    [InlineData(3, 0, 512)]
    [InlineData(3, 1, 512)]
    [InlineData(3, 4, 128)]
    public void CapFollowsBiasAndDemandBucket(int bias, int bucket, int expected)
    {
        Assert.Equal(expected, WorldViewport.SelectGpuTextureCap(1024, bias, bucket));
    }

    [Fact]
    public void TexturesWithoutDemandAreTreatedAsNear()
    {
        // Avatar bakes, HUD and sky textures have no demand entry; they must not shrink with off-screen ones.
        Assert.Equal(1024, WorldViewport.SelectGpuTextureCap(1024, 2, null));
        Assert.Equal(512, WorldViewport.SelectGpuTextureCap(1024, 3, null));
    }

    [Fact]
    public void CapNeverDropsBelowTheMinimumDimension()
    {
        Assert.Equal(128, WorldViewport.SelectGpuTextureCap(256, 3, 4));
        Assert.Equal(128, WorldViewport.SelectGpuTextureCap(128, 3, 4));
    }
}
