using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldBlendLayerKeysTests
{
    private static readonly WorldSurfaceMaterial s_glass = new() { AlphaMode = WorldAlphaMode.Blend };
    private static readonly WorldSurfaceMaterial s_shiny = new() { AlphaMode = WorldAlphaMode.Blend, Glow = 0.5f };

    [Fact]
    public void TexturesOfOnePageShareAKeyAndKeepTheirLayers()
    {
        var keys = new WorldBlendLayerKeys();

        Assert.Equal(0, keys.Find(s_glass, page: 7, slot: 3, layer: 40));
        Assert.Equal(0, keys.Find(s_glass with { }, page: 7, slot: 5, layer: 41));
        Assert.Equal(0, keys.Find(s_glass, page: 7, slot: 3, layer: 40));
        Assert.Equal(1, keys.Count);
        Assert.Equal(40f, keys.Layers(0)[3]);
        Assert.Equal(41f, keys.Layers(0)[5]);
        Assert.Equal(0b11u, keys.UsedRows(0));
    }

    [Fact]
    public void AnotherPageMaterialOrOwnerOfTheSlotNeedsAnotherKey()
    {
        var keys = new WorldBlendLayerKeys();

        Assert.Equal(0, keys.Find(s_glass, page: 7, slot: 3, layer: 40));
        Assert.Equal(1, keys.Find(s_glass, page: 8, slot: 3, layer: 40));
        Assert.Equal(2, keys.Find(s_shiny, page: 7, slot: 3, layer: 40));
        Assert.Equal(3, keys.Find(s_glass, page: 7, slot: 3, layer: 41));
        // Both keys of the page could take it; the first does
        Assert.Equal(0, keys.Find(s_glass, page: 7, slot: 4, layer: 42));
        Assert.Equal(40f, keys.Layers(0)[3]);
        Assert.Equal(41f, keys.Layers(3)[3]);
    }

    [Fact]
    public void AResetLeavesNothingBehindAndManyKeysFit()
    {
        var keys = new WorldBlendLayerKeys();
        keys.Find(s_glass, page: 1, slot: 7, layer: 5);
        keys.Reset();
        for (var page = 0u; page < 50; page++)
        {
            Assert.Equal((int)page, keys.Find(s_glass, page, slot: 0, layer: (int)page));
        }

        Assert.Equal(0f, keys.Layers(0)[7]);
        Assert.Equal(1u, keys.UsedRows(0));
        Assert.Equal(49f, keys.Layers(49)[0]);
    }

    [Fact]
    public void ATextureHasTheSameSlotEverywhere()
    {
        var texture = Guid.Parse("c2b91cd2-3328-424c-6f18-65afed30ae0d");

        Assert.Equal(0x0d % WorldMeshBuilder.BlendLayerSlots, WorldMeshBuilder.BlendLayerSlot(texture));
        Assert.True(WorldMeshBuilder.BlendLayerSlots <= WorldBlendLayerKeys.Slots);
    }

    [Fact]
    public void BothSlotsOfAVertexSurviveTheSignedByte()
    {
        for (var merge = 0; merge < WorldMeshBuilder.StaticLayerMergeSlots; merge++)
        {
            for (var blend = 0; blend < WorldMeshBuilder.BlendLayerSlots; blend++)
            {
                var packed = WorldMeshBuilder.PackLayerSlots(merge, blend);
                Assert.NotEqual(0x80, packed);
                Assert.Equal((merge, blend), WorldMeshBuilder.UnpackLayerSlots(packed));
            }
        }

        // What the packer writes when nothing merges
        Assert.Equal(0, WorldMeshBuilder.PackLayerSlots(0, 0));
    }
}
