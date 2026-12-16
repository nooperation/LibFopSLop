using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldMaterialLegacySpecularTests
{
    [Fact]
    public void InvisibleTextureFacesBecomeWaterExclusionSurfaces()
    {
        var face = new ObjectSurfaceFace(
            SecondLifeAvatarTextureIds.Invisible,
            255,
            255,
            255,
            255,
            1,
            1,
            0,
            0,
            0,
            0,
            0,
            0,
            Guid.Empty);

        var material = MainViewModel.ToWorldMaterial(face);

        // IMG_INVISIBLE is the legacy invisiprim/water-exclusion sentinel: it must not request or
        // render a texture, and the flag keeps it distinguishable from a textureless face.
        Assert.True(material.WaterExclusion);
        Assert.Equal(Guid.Empty, material.TextureId);

        var ordinary = MainViewModel.ToWorldMaterial(face with { TextureId = Guid.NewGuid() });
        Assert.False(ordinary.WaterExclusion);
        Assert.NotEqual(Guid.Empty, ordinary.TextureId);
    }

    [Fact]
    public void NonFiniteTextureEntryTransformsAreSanitized()
    {
        // A malformed attachment can carry NaN/infinite repeat values on the wire; those UVs would
        // turn every fragment sample in the face into NaN in the shader.
        var face = new ObjectSurfaceFace(
            Guid.NewGuid(),
            255,
            255,
            255,
            255,
            float.NaN,
            float.PositiveInfinity,
            0,
            0,
            0,
            0,
            0,
            0,
            Guid.Empty);

        var material = MainViewModel.ToWorldMaterial(face);

        Assert.Equal(Vector2.One, material.TextureScale);
        Assert.Equal(Vector2.Zero, material.TextureOffset);
        Assert.Equal(0f, material.TextureRotation);
    }

    [Fact]
    public void LegacyMaterialMapsExponentAndEnvironmentIntensitySeparately()
    {
        var material = new WorldSurfaceMaterial { LegacyMaterialId = Guid.NewGuid(), Color = Vector4.One };
        var legacy = new LegacyMaterial(
            Guid.Empty, 0, 0, 1, 1, 0,
            Guid.Empty, 0, 0, 1, 1, 0,
            SpecularRed: 128, SpecularGreen: 64, SpecularBlue: 32, SpecularAlpha: 255,
            SpecularExponent: 51, EnvironmentIntensity: 128,
            DiffuseAlphaMode: 1, AlphaMaskCutoff: 0);

        var result = MainViewModel.ApplyLegacyMaterial(material, legacy);

        // materialF.glsl takes glossiness from specular exponent / 255 (the uniform's alpha);
        // environment intensity is the separate uniform from llvovolume.cpp:5583.
        Assert.Equal(51 / 255f, result.SpecularGlossiness, 5);
        Assert.Equal(51 / 255f, result.SpecularStrength, 5);
        Assert.Equal(128 / 255f, result.EnvironmentIntensity, 5);
        Assert.Equal(new Vector3(128, 64, 32) / 255f, result.SpecularColor);
        Assert.NotEqual(Guid.Empty, result.LegacyMaterialId);
        Assert.Equal(WorldAlphaMode.Blend, result.AlphaMode);
    }

    [Fact]
    public void LegacyMaterialDoesNotConflateGlossinessWithReflectivity()
    {
        // The old mapping summed exponent + environment intensity into SpecularStrength, so a
        // non-reflective glossy material or a matte mirror-like one could not be expressed.
        var material = new WorldSurfaceMaterial { LegacyMaterialId = Guid.NewGuid() };
        var glossy = MainViewModel.ApplyLegacyMaterial(
            material,
            LegacyMaterial.Default with { SpecularExponent = 255, EnvironmentIntensity = 0 });
        var reflective = MainViewModel.ApplyLegacyMaterial(
            material,
            LegacyMaterial.Default with { SpecularExponent = 0, EnvironmentIntensity = 255 });

        Assert.Equal(1f, glossy.SpecularGlossiness, 5);
        Assert.Equal(0f, glossy.EnvironmentIntensity, 5);
        Assert.Equal(0f, reflective.SpecularGlossiness, 5);
        Assert.Equal(1f, reflective.EnvironmentIntensity, 5);
    }

    [Fact]
    public void EmissiveAlphaModeIsOpaqueWithAnEmissiveMask()
    {
        // DIFFUSE_ALPHA_MODE_EMISSIVE (3): the face stays opaque and the diffuse alpha drives
        // materialF.glsl getEmissive; a translucent TextureEntry tint still forces blending.
        var opaque = MainViewModel.ApplyLegacyMaterial(
            new WorldSurfaceMaterial { Color = Vector4.One },
            LegacyMaterial.Default with { DiffuseAlphaMode = 3 });
        var tinted = MainViewModel.ApplyLegacyMaterial(
            new WorldSurfaceMaterial { Color = new Vector4(1, 1, 1, 0.5f) },
            LegacyMaterial.Default with { DiffuseAlphaMode = 3 });
        var masked = MainViewModel.ApplyLegacyMaterial(
            new WorldSurfaceMaterial { Color = Vector4.One },
            LegacyMaterial.Default with { DiffuseAlphaMode = 2 });

        Assert.Equal(WorldAlphaMode.Opaque, opaque.AlphaMode);
        Assert.True(opaque.EmissiveMask);
        Assert.Equal(WorldAlphaMode.Blend, tinted.AlphaMode);
        Assert.False(tinted.EmissiveMask);
        Assert.False(masked.EmissiveMask);
    }

    [Fact]
    public void NonLegacyMaterialDefaultsToNoLegacySpecular()
    {
        var material = new WorldSurfaceMaterial();

        Assert.Equal(0f, material.SpecularGlossiness);
        Assert.Equal(0f, material.EnvironmentIntensity);
        Assert.Equal(Guid.Empty, material.LegacyMaterialId);
    }
}
