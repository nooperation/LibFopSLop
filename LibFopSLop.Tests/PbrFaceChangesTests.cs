using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests;

public sealed class PbrFaceChangesTests
{
    private static readonly PbrTextureTransform s_twice = new(new Vector2(0.5f, 0.25f), new Vector2(2, 3), 0.5f);

    [Fact]
    public void APlacementAloneLeavesTheMaterialItsTexturesAndValues()
    {
        var json = PbrFaceChanges.Encode(null, [s_twice, s_twice, s_twice, s_twice]);
        Assert.DoesNotContain("Factor", json);
        Assert.DoesNotContain("alphaMode", json);
        var read = PbrMaterialOverrideCodec.Decode(json);
        Assert.Equal(PbrTextureState.Inherit, read.BaseColorTexture.State);
        Assert.Equal(s_twice, read.BaseColorTexture.EffectiveTransform);
        Assert.Equal(s_twice, read.EmissiveTexture.EffectiveTransform);
    }

    [Fact]
    public void EarlierChangesOfAFaceAreKept()
    {
        var texture = Guid.NewGuid();
        var changes = new ObjectMaterialFaceOverride(2, [texture, Guid.Empty, PbrMaterialOverrideCodec.OverrideNullTextureId, Guid.Empty], [1, 0.5, 0.25, 1], [], 0.75, null)
        {
            AlphaMode = 0,
            DoubleSided = true,
            TextureTransforms = [new([], [2, 3], null)],
        };
        Assert.Equal(new PbrTextureTransform(Vector2.Zero, new Vector2(2, 3), 0), PbrFaceChanges.Placement(changes, 0));
        Assert.Equal(PbrTextureTransform.Default, PbrFaceChanges.Placement(changes, 1));
        var json = PbrFaceChanges.Encode(changes, [s_twice, PbrTextureTransform.Default, PbrTextureTransform.Default, PbrTextureTransform.Default]);
        Assert.DoesNotContain("roughnessFactor", json);
        Assert.DoesNotContain("normalTexture", json);
        Assert.Contains("override_alpha_mode", json);
        var read = PbrMaterialOverrideCodec.Decode(json);
        Assert.Equal((PbrTextureState.Texture, texture), (read.BaseColorTexture.State, read.BaseColorTexture.TextureId));
        Assert.Equal(PbrTextureState.None, read.MetallicRoughnessTexture.State);
        Assert.Equal(0.75f, read.MetallicFactor);
        Assert.True(read.DoubleSided);
    }

    [Fact]
    public void TheEditorKeepsThePlacementOfAnInheritedTexture()
    {
        var material = PbrMaterialOverride.Default with { NormalTexture = new PbrTextureBinding(PbrTextureState.Inherit, default, s_twice) };
        var read = PbrMaterialOverrideCodec.Decode(PbrMaterialOverrideCodec.Encode(material));
        Assert.Equal(material.NormalTexture, read.NormalTexture);
        Assert.Equal(PbrTextureBinding.Inherit, read.BaseColorTexture);
    }
}
