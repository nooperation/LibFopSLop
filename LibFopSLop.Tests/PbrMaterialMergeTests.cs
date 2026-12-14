using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests;

public sealed class PbrMaterialMergeTests
{
    [Fact]
    public void DeltaOverridesOnlyTheFieldsItCarries()
    {
        var baseTexture = Guid.NewGuid();
        var overrideTexture = Guid.NewGuid();
        var baseMaterial = PbrMaterialOverride.Default with
        {
            BaseColorTexture = new PbrTextureBinding(PbrTextureState.Texture, baseTexture),
            BaseColor = new Vector4(0.25f, 0.5f, 0.75f, 1f),
            AlphaMode = PbrAlphaMode.Opaque,
            AlphaModeSpecified = false,
        };
        var delta = new ObjectMaterialFaceOverride(
            0,
            [overrideTexture],
            [1.0, 1.0, 1.0, 0.99999988],
            [],
            0.5,
            null)
        {
            AlphaMode = 1,
            DoubleSided = false,
            TextureTransforms =
            [
                new ObjectTextureTransformOverride([0.25, 0.0], [2.0, 3.0], 0.5),
            ],
        };

        var merged = PbrMaterialMerge.Apply(baseMaterial, delta);

        Assert.Equal(PbrTextureState.Texture, merged.BaseColorTexture.State);
        Assert.Equal(overrideTexture, merged.BaseColorTexture.TextureId);
        Assert.Equal(0.25f, merged.BaseColorTexture.EffectiveTransform.Offset.X, 5);
        Assert.Equal(0f, merged.BaseColorTexture.EffectiveTransform.Offset.Y, 5);
        Assert.Equal(2f, merged.BaseColorTexture.EffectiveTransform.Scale.X, 5);
        Assert.Equal(3f, merged.BaseColorTexture.EffectiveTransform.Scale.Y, 5);
        Assert.Equal(0.5f, merged.BaseColorTexture.EffectiveTransform.Rotation, 5);
        // The sentinel alpha snaps back to 1, while RGB keep the delta's values.
        Assert.Equal(1f, merged.BaseColor.W);
        Assert.Equal(0.5f, merged.MetallicFactor, 5);
        // An untouched texture and roughness keep the base values.
        Assert.Equal(PbrTextureState.Inherit, merged.NormalTexture.State);
        Assert.Equal(baseMaterial.RoughnessFactor, merged.RoughnessFactor);
        Assert.Equal(PbrAlphaMode.Blend, merged.AlphaMode);
        Assert.True(merged.AlphaModeSpecified);
        Assert.False(merged.DoubleSided);
        Assert.True(merged.DoubleSidedSpecified);
    }

    [Fact]
    public void TheOverrideNullTextureSentinelClearsTheSlot()
    {
        var baseMaterial = PbrMaterialOverride.Default with
        {
            BaseColorTexture = new PbrTextureBinding(PbrTextureState.Texture, Guid.NewGuid()),
        };
        var delta = new ObjectMaterialFaceOverride(
            0,
            [PbrMaterialOverrideCodec.OverrideNullTextureId],
            [],
            [],
            null,
            null);

        var merged = PbrMaterialMerge.Apply(baseMaterial, delta);

        Assert.Equal(PbrTextureState.None, merged.BaseColorTexture.State);
        Assert.Equal(Guid.Empty, merged.BaseColorTexture.TextureId);
    }

    [Fact]
    public void AMissingDeltaLeavesTheBaseMaterialUntouched()
    {
        var baseMaterial = PbrMaterialOverride.Default with
        {
            BaseColor = new Vector4(0.1f, 0.2f, 0.3f, 0.4f),
            AlphaMode = PbrAlphaMode.Mask,
        };

        Assert.Same(baseMaterial, PbrMaterialMerge.Apply(baseMaterial, null));
    }

    [Fact]
    public void AnEmptyDeltaKeepsEveryBaseTexture()
    {
        var baseTexture = Guid.NewGuid();
        var baseMaterial = PbrMaterialOverride.Default with
        {
            BaseColorTexture = new PbrTextureBinding(PbrTextureState.Texture, baseTexture),
        };
        var delta = new ObjectMaterialFaceOverride(0, [], [], [], null, null);

        var merged = PbrMaterialMerge.Apply(baseMaterial, delta);

        Assert.Equal(PbrTextureState.Texture, merged.BaseColorTexture.State);
        Assert.Equal(baseTexture, merged.BaseColorTexture.TextureId);
    }
}
