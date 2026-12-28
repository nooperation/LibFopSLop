using System.Runtime.Versioning;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DirectTextureWriterTests
{
    private const int Dxt1 = 0x83F0;
    private const int Dxt5 = 0x83F3;

    [Theory]
    [SupportedOSPlatform("windows")]
    [InlineData(Dxt1, 256, 256, 0, 512, 32768)]
    [InlineData(Dxt5, 256, 128, 1, 512, 8192)]
    [InlineData(Dxt1, 256, 4, 5, 16, 16)]
    [InlineData(Dxt5, 8, 8, 3, 16, 16)]
    public void LevelSizesAreWholeBlocks(int format, int width, int height, int level, int rowPitch, int bytes)
    {
        Assert.Equal((rowPitch, bytes), DirectTextureWriter.LevelSize(new WorldTextureArrayClass(format, width, height, 6), level));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void OnlyTheTextureThatWasAskedForMatches()
    {
        var shape = new WorldTextureArrayClass(Dxt1, 256, 128, 6);
        var description = new DirectTextureWriter.TextureDescription
        {
            Width = 256,
            Height = 128,
            MipLevels = 6,
            ArraySize = 32,
            Format = 71,
            SampleCount = 1,
        };
        Assert.True(DirectTextureWriter.Matches(description, shape, 32));
        Assert.False(DirectTextureWriter.Matches(description, shape, 64));
        Assert.False(DirectTextureWriter.Matches(description, shape with { Levels = 5 }, 32));
        Assert.False(DirectTextureWriter.Matches(description, shape with { Width = 128 }, 32));
        Assert.False(DirectTextureWriter.Matches(description, shape with { InternalFormat = Dxt5 }, 32));
        // BC3, for DXT5; and one that cannot be written this way
        Assert.True(DirectTextureWriter.Matches(description with { Format = 77 }, shape with { InternalFormat = Dxt5 }, 32));
        Assert.False(DirectTextureWriter.Matches(description with { Usage = 1 }, shape, 32));
        // Not compressed: RGBA8
        Assert.False(DirectTextureWriter.Matches(description with { Format = 28 }, shape, 32));
    }

    [Fact]
    public void LiteShadingLeavesOutTheMapsItDoesNotRead()
    {
        var material = new WorldSurfaceMaterial
        {
            TextureId = Guid.NewGuid(),
            NormalTextureId = Guid.NewGuid(),
            SpecularTextureId = Guid.NewGuid(),
            PbrMetallicRoughnessTextureId = Guid.NewGuid(),
            PbrEmissiveTextureId = Guid.NewGuid(),
            OcclusionTextureId = Guid.NewGuid(),
        };
        var read = new HashSet<Guid>();
        WorldViewport.AddMaterialTextureIds(read, material, withMaps: false);
        Assert.Equal([material.TextureId, material.PbrEmissiveTextureId], read);

        WorldViewport.AddMaterialTextureIds(read, material, withMaps: true);
        Assert.Equal(6, read.Count);
    }

    [Fact]
    public void AMapThatWasLeftOutIsAskedForOnceSomethingInUseRefersToIt()
    {
        var scene = new WorldScene { AreSurfaceMapsUnread = true };
        var map = Guid.NewGuid();
        Assert.True(scene.DeferTextureUntilReferenced(map));

        var asked = new List<Guid>();
        scene.SetActiveTextureIds(new HashSet<Guid> { Guid.NewGuid() });
        scene.DrainTextureReloadRequests(asked);
        Assert.Empty(asked);

        scene.SetActiveTextureIds(new HashSet<Guid> { map });
        scene.DrainTextureReloadRequests(asked);
        Assert.Equal([map], asked);
    }
}
