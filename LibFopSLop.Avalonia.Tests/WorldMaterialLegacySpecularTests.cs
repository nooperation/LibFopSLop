using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldMaterialLegacySpecularTests
{
    [Fact]
    public void AlphaRampTexturesBecomeWaterExclusionSurfaces()
    {
        var face = new ObjectSurfaceFace(
            MainViewModel.AlphaGradientTextureId,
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

        // IMG_ALPHA_GRAD / IMG_ALPHA_GRAD_2D are the GL_ALPHA ramps the official draws only into the
        // water mask (PASS_INVISIBLE); they are viewer-local, so no texture request either (O3).
        var material = MainViewModel.ToWorldMaterial(face);
        Assert.True(material.WaterExclusion);
        Assert.Equal(Guid.Empty, material.TextureId);
        Assert.True(MainViewModel.ToWorldMaterial(face with { TextureId = MainViewModel.AlphaGradient2DTextureId }).WaterExclusion);

        // An alpha face with a ramp texture goes to the alpha pool instead.
        var translucent = MainViewModel.ToWorldMaterial(face with { Alpha = 128 });
        Assert.False(translucent.WaterExclusion);
        Assert.Equal(Guid.Empty, translucent.TextureId);

        // IMG_INVISIBLE on a prim is an ordinary (transparent) dataserver texture.
        var invisible = MainViewModel.ToWorldMaterial(face with { TextureId = SecondLifeAvatarTextureIds.Invisible });
        Assert.False(invisible.WaterExclusion);
        Assert.Equal(SecondLifeAvatarTextureIds.Invisible, invisible.TextureId);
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
        // Blend mode on a full-alpha face stays opaque until the texture shows alpha (O1).
        Assert.Equal(WorldAlphaMode.Opaque, result.AlphaMode);
        Assert.True(result.AutoDetectAlpha);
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

    /// <summary>The textures of such a face are not loaded, so nothing but an object update may show it.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AMaterialDoesNotMakeAnInvisibleFaceVisible(byte alphaMode)
    {
        var material = new WorldSurfaceMaterial { Color = new Vector4(1, 1, 1, 0), AlphaMode = WorldAlphaMode.Blend };

        Assert.True(MainViewModel.ApplyLegacyMaterial(material, LegacyMaterial.Default with { DiffuseAlphaMode = alphaMode }).IsFullyTransparent);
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
