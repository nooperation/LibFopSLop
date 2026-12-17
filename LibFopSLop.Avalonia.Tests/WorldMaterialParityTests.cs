using System.Numerics;
using System.Reflection;
using System.Text;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Material data, texture state, texture animation and bump parity (parity-todo O/M/R items).</summary>
public sealed class WorldMaterialParityTests
{
    private static ObjectSurfaceFace Face(Guid texture, byte alpha = 255, byte bump = 0, byte glow = 0, byte mediaFlags = 0)
    {
        return new ObjectSurfaceFace(texture, 255, 255, 255, alpha, 2, 3, 0, 0, 0, bump, mediaFlags, glow, Guid.Empty);
    }

    private static WorldTextureAsset Texture(Guid id, bool hasAlpha, bool alphaMask)
    {
        return new WorldTextureAsset(id, 4, 4, new byte[64], hasAlpha) { IsAlphaMask = alphaMask };
    }

    [Fact]
    public void BlendModeMaterialOnAnOpaqueTextureStaysOpaque()
    {
        // O1: DIFFUSE_ALPHA_MODE_BLEND is LLMaterial's default; getPoolTypeFromTE looks at it only
        // when the face is already alpha.
        var textureId = Guid.NewGuid();
        var face = MainViewModel.ToWorldMaterial(Face(textureId)) with { LegacyMaterialId = Guid.NewGuid() };
        var material = MainViewModel.ApplyLegacyMaterial(face, LegacyMaterial.Default with { DiffuseAlphaMode = 1 });

        Assert.Equal(WorldAlphaMode.Opaque, material.AlphaMode);
        Assert.Equal(WorldAlphaMode.Opaque, material.ResolveTextureAlpha(Texture(textureId, hasAlpha: false, alphaMask: false), allowAutoMask: true).AlphaMode);

        // A texture with alpha makes it blend, never an auto mask (canRenderAsMask refuses blend mode).
        Assert.Equal(WorldAlphaMode.Blend, material.ResolveTextureAlpha(Texture(textureId, hasAlpha: true, alphaMask: true), allowAutoMask: true).AlphaMode);

        // Colour alpha below 1 still forces the alpha pool; modes 0 and 3 never auto-detect.
        var tinted = MainViewModel.ApplyLegacyMaterial(face with { Color = new Vector4(1, 1, 1, 0.5f) }, LegacyMaterial.Default with { DiffuseAlphaMode = 1 });
        Assert.Equal(WorldAlphaMode.Blend, tinted.AlphaMode);
        var none = MainViewModel.ApplyLegacyMaterial(face, LegacyMaterial.Default with { DiffuseAlphaMode = 0 });
        Assert.Equal(WorldAlphaMode.Opaque, none.ResolveTextureAlpha(Texture(textureId, hasAlpha: true, alphaMask: false)).AlphaMode);
    }

    [Fact]
    public void PbrFacesKeepTextureEntryGlowPlanarMappingAndAnimation()
    {
        // M1/M2/O4: glow, texgen and the prim's texture animation stay TextureEntry properties.
        var animation = new WorldTextureAnimation(WorldTextureAnimation.On | WorldTextureAnimation.Loop | WorldTextureAnimation.Smooth, -1, 1, 1, 0, 1, 0.25f);
        var textureEntryFace = MainViewModel.ToWorldMaterial(Face(Guid.NewGuid(), glow: 51, mediaFlags: 0x02)) with
        {
            TextureAnimation = animation,
            PrimTextureAnimated = true,
        };
        var pbr = new WorldSurfaceMaterial { PbrMaterialId = Guid.NewGuid(), UsesCenteredTextureTransform = false, TextureScale = new Vector2(4, 4) };

        var merged = MainViewModel.WithTextureEntryState(pbr, textureEntryFace);

        Assert.Equal(51 / 255f, merged.Glow, 5);
        Assert.True(merged.PlanarMapping);
        Assert.Same(animation, merged.TextureAnimation);
        Assert.Equal(new Vector2(2, 3), merged.TextureEntryTransform?.Scale);
        // The glTF base transform is unchanged.
        Assert.Equal(new Vector2(4, 4), merged.TextureScale);

        // A later asset replacing a PBR face keeps the values carried by the previous PBR material.
        var replaced = MainViewModel.WithTextureEntryState(pbr with { Metallic = 0.5f }, merged);
        Assert.Equal(merged.TextureEntryTransform, replaced.TextureEntryTransform);
        Assert.Equal(merged.Glow, replaced.Glow);
    }

    [Fact]
    public void PbrTextureAnimationUsesTheAnimatedTextureEntryTransform()
    {
        // O4: texture_matrix0 = animated channels + the TE values for the others, centred.
        var rotate = new WorldTextureAnimation(WorldTextureAnimation.On | WorldTextureAnimation.Loop | WorldTextureAnimation.Smooth | WorldTextureAnimation.Rotate, -1, 1, 1, 0, MathF.Tau, 1);
        var material = new WorldSurfaceMaterial
        {
            UsesCenteredTextureTransform = false,
            TextureAnimation = rotate,
            TextureEntryTransform = new WorldTextureTransform(new Vector2(2, 2), Vector2.Zero, 0),
        };

        Assert.True(material.TryGetPbrTextureAnimationTransform(0.5f, out var transform));
        var expected = WorldSurfaceMaterial.CenterLegacyTextureTransform(new Vector2(2, 2), Vector2.Zero, rotate.ComputeFrame(0.5f));
        Assert.Equal(expected, transform);

        // Legacy faces fold the animation into their base transform; no animation leaves it off.
        Assert.False((material with { UsesCenteredTextureTransform = true }).TryGetPbrTextureAnimationTransform(0.5f, out _));
        Assert.False((material with { TextureAnimation = null }).TryGetPbrTextureAnimationTransform(0.5f, out _));
    }

    [Fact]
    public void AnimatedPrimsMakeLegacyMapsFollowTheDiffuseTransform()
    {
        // O5: llface.cpp tex_anim overrides the normal/specular coordinates with the diffuse ones.
        var legacy = new WorldSurfaceMaterial { LegacyMaterialId = Guid.NewGuid() };
        Assert.False(legacy.MapsFollowBaseTransform);
        Assert.True((legacy with { PrimTextureAnimated = true }).MapsFollowBaseTransform);
        Assert.False((legacy with { PrimTextureAnimated = true, UsesCenteredTextureTransform = false }).MapsFollowBaseTransform);
        Assert.False(new WorldSurfaceMaterial { PrimTextureAnimated = true }.MapsFollowBaseTransform);
    }

    [Fact]
    public void StandardBumpCodesReferenceGeneratedNormalMaps()
    {
        // O6: codes 3-17 come from std_bump.ini; 3 is woodgrain, 17 weave.
        Assert.Equal(new Guid("058c75c0-a0d5-f2f8-43f3-e9699a89c2fc"), WorldStandardBumpMaps.SourceTextureId(3));
        Assert.Equal(new Guid("735198cf-6ea0-2550-e222-21d3c6a341ae"), WorldStandardBumpMaps.SourceTextureId(17));
        Assert.Equal(Guid.Empty, WorldStandardBumpMaps.NormalMapId(2));
        Assert.Equal(Guid.Empty, WorldStandardBumpMaps.NormalMapId(18));
        for (byte code = 3; code <= 17; code++)
        {
            Assert.True(WorldStandardBumpMaps.TryGetCode(WorldStandardBumpMaps.NormalMapId(code), out var roundTrip));
            Assert.Equal(code, roundTrip);
        }

        var face = MainViewModel.ToWorldMaterial(Face(Guid.NewGuid(), bump: 5));
        Assert.Equal(WorldStandardBumpMaps.NormalMapId(5), face.NormalTextureId);
        Assert.Null(face.NormalTextureTransform);
        Assert.Equal(0, WorldViewport.SelectLegacyEmbossBump(face));
        Assert.Equal(Guid.Empty, MainViewModel.ToWorldMaterial(Face(Guid.NewGuid(), bump: 1)).NormalTextureId);
        Assert.Equal(1, WorldViewport.SelectLegacyEmbossBump(MainViewModel.ToWorldMaterial(Face(Guid.NewGuid(), bump: 1))));
        Assert.Equal(2, WorldViewport.SelectLegacyEmbossBump(MainViewModel.ToWorldMaterial(Face(Guid.NewGuid(), bump: 2))));

        // A legacy material without a normal map keeps the TE bump (POOL_BUMP); one with a map wins.
        var withoutMap = MainViewModel.ApplyLegacyMaterial(face with { LegacyMaterialId = Guid.NewGuid() }, LegacyMaterial.Default);
        Assert.Equal(WorldStandardBumpMaps.NormalMapId(5), withoutMap.NormalTextureId);
        var normal = Guid.NewGuid();
        var withMap = MainViewModel.ApplyLegacyMaterial(face with { LegacyMaterialId = Guid.NewGuid() }, LegacyMaterial.Default with { NormalMap = normal });
        Assert.Equal(normal, withMap.NormalTextureId);
    }

    [Fact]
    public void StandardBumpNormalMapFollowsGenerateNormalMapFromAlpha()
    {
        const int size = 8;
        var flat = new byte[size * size * 4];
        Array.Fill(flat, (byte)200);
        var flatNormal = WorldStandardBumpMaps.GenerateNormalMap(size, size, flat, heightInAlpha: true);
        Assert.Equal(new byte[] { 127, 127, 255, 255 }, flatNormal[..4]);

        // Height rising to the right (+u) tilts the normal toward -x. Rows are top-down; a height that
        // rises toward the top of the image (+v) tilts it toward -y.
        var rampU = new byte[size * size * 4];
        var rampV = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                rampU[((y * size) + x) * 4 + 2] = (byte)(x * 10);
                rampV[((y * size) + x) * 4 + 2] = (byte)((size - 1 - y) * 10);
            }
        }

        var normalU = WorldStandardBumpMaps.GenerateNormalMap(size, size, rampU, heightInAlpha: false);
        var normalV = WorldStandardBumpMaps.GenerateNormalMap(size, size, rampV, heightInAlpha: false);
        var centre = ((3 * size) + 3) * 4;
        Assert.True(normalU[centre] < 127);
        Assert.InRange(normalU[centre + 1], 126, 128);
        Assert.True(normalV[centre + 1] < 127);
        Assert.InRange(normalV[centre], 126, 128);

        // Expected x for a 10-per-texel slope: normalize(-2*64*10*2... ) == (-20, 0, 128) direction.
        var expected = Vector3.Normalize(new Vector3(-20, 0, 128)) * 0.5f + new Vector3(0.5f);
        Assert.Equal((byte)(expected.X * 255), normalU[centre]);
        Assert.Equal((byte)(expected.Z * 255), normalU[centre + 2]);
    }

    [Fact]
    public void StandardBumpNormalMapAssetIsMipmappedAndUncompressed()
    {
        var id = WorldStandardBumpMaps.NormalMapId(4);
        var source = new WorldTextureAsset(Guid.NewGuid(), 4, 4, new byte[64], HasAlpha: false);
        var generated = MainViewModel.CreateStandardBumpNormalMap(id, source);

        Assert.Equal(id, generated.Id);
        Assert.False(generated.HasAlpha);
        Assert.Null(generated.Compressed);
        Assert.NotNull(generated.MipLevels);
    }

    [Fact]
    public void AlphaZeroOpaqueFacesStayVisible()
    {
        // M7: only blend-mode faces with alpha 0 and no glow leave every pool.
        Assert.False(new WorldSurfaceMaterial { Color = new Vector4(1, 1, 1, 0), AlphaMode = WorldAlphaMode.Opaque, PbrMaterialId = Guid.NewGuid() }.IsFullyTransparent);
        Assert.True(new WorldSurfaceMaterial { Color = new Vector4(1, 1, 1, 0), AlphaMode = WorldAlphaMode.Blend, PbrMaterialId = Guid.NewGuid() }.IsFullyTransparent);
    }

    [Fact]
    public void MaterialAssetsReadOnlyTheOfficialGltfFields()
    {
        // M5/M8: setFromModel reads four slots on UV 0, no occlusion texture, normal scale, unlit;
        // cutoff, metallic and roughness are clamped.
        var json = """
            {
              "asset": { "version": "2.0" },
              "images": [ { "uri": "11111111-1111-1111-1111-111111111111" }, { "uri": "22222222-2222-2222-2222-222222222222" }, { "uri": "33333333-3333-3333-3333-333333333333" } ],
              "textures": [ { "source": 0 }, { "source": 1 }, { "source": 2 } ],
              "materials": [ {
                "pbrMetallicRoughness": {
                  "baseColorTexture": { "index": 0, "texCoord": 1 },
                  "metallicRoughnessTexture": { "index": 1, "texCoord": 2 },
                  "metallicFactor": 3.0,
                  "roughnessFactor": -1.0
                },
                "normalTexture": { "index": 0, "scale": 4.0, "texCoord": 3 },
                "occlusionTexture": { "index": 2, "strength": 0.25 },
                "alphaCutoff": 2.0,
                "extensions": { "KHR_materials_unlit": {} }
              } ]
            }
            """;
        var material = SecondLifeGltfMeshDecoder.DecodeMaterial(Encoding.UTF8.GetBytes(json));

        Assert.Equal(0, material.TextureCoordinateSet);
        Assert.Equal(0, material.NormalTextureCoordinateSet);
        Assert.Equal(0, material.PbrMetallicRoughnessTextureCoordinateSet);
        Assert.Equal(1f, material.NormalScale);
        Assert.Equal(Guid.Empty, material.OcclusionTextureId);
        Assert.Equal(1f, material.OcclusionStrength);
        Assert.False(material.IsUnlit);
        Assert.Equal(1f, material.Metallic);
        Assert.Equal(0f, material.Roughness);
        Assert.Equal(1f, material.AlphaCutoff);
        Assert.Equal(new Guid("22222222-2222-2222-2222-222222222222"), material.PbrMetallicRoughnessTextureId);
    }

    [Theory]
    [InlineData(1f, 1f, 1f)]
    [InlineData(8f, 8f, 0.125f)]
    [InlineData(0.5f, 0.5f, 2f)]
    public void TextureDemandScalesWithTheTexelAreaAFaceCovers(float repeatU, float repeatV, float expected)
    {
        // R29: getTextureVirtualSize divides the pixel area by pi * |repeats / 2|^2 (clamped).
        Assert.Equal(expected, MainViewModel.TextureRepeatDemandScale(new Vector2(repeatU, repeatV)), 4);
    }

    [Fact]
    public void TextureDemandScaleIsClampedLikeTheOfficialTexelArea()
    {
        // texel_area is clamped to [1/64, 128].
        var huge = MainViewModel.TextureRepeatDemandScale(new Vector2(1000, 1000));
        Assert.Equal(MathF.Sqrt(MathF.PI * 0.5f / 128f), huge, 5);
        var tiny = MainViewModel.TextureRepeatDemandScale(new Vector2(0.001f, 0.001f));
        Assert.Equal(MathF.Sqrt(MathF.PI * 0.5f * 64f), tiny, 4);
        Assert.Equal(MathF.Sqrt(MathF.PI * 0.5f), MainViewModel.TextureRepeatDemandScale(Vector2.Zero), 5);
    }

    [Fact]
    public void TerrainAlphaRampDecodesTheViewerRamp()
    {
        // R31: alpha_gradient_2d is 256x256 and every row falls non-linearly from 254 to 4.
        var assembly = typeof(WorldViewport).Assembly;
        using var stream = assembly.GetManifestResourceStream("LibFopSLop.Avalonia.Shaders.alpha_gradient_2d.bin");
        Assert.NotNull(stream);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var (pixels, width, height) = WorldViewport.DecodeTerrainAlphaRamp(memory.ToArray());

        Assert.Equal(256, width);
        Assert.Equal(256, height);
        Assert.Equal(254, pixels[0]);
        Assert.InRange(pixels[(255 * 4) + 3], (byte)0, (byte)10);
        // Not a linear ramp: at the quarter column row 0 is still near the top.
        Assert.True(pixels[64 * 4] > 200);
    }

    [Fact]
    public void ShaderCarriesTheMaterialParityTerms()
    {
        var method = typeof(WorldViewport).GetMethod("GetShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var shaders = Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [GlProfileType.OpenGLES]));
        var fragment = shaders[0].FragmentShader;

        // O4: texture_matrix0 on UV set 0 of PBR faces.
        Assert.Contains("uniform vec3 uTextureAnimationRotation;", fragment, StringComparison.Ordinal);
        Assert.Contains("* uTextureAnimation.xy + uTextureAnimation.zw", fragment, StringComparison.Ordinal);
        // O6: normgenF luminance on the stored sRGB texel; no third "both" code.
        Assert.Contains("vec3(0.2995, 0.5875, 0.1145)", fragment, StringComparison.Ordinal);
        Assert.DoesNotContain("uLegacyBump > 2.5", fragment, StringComparison.Ordinal);
        // O6: the emboss step follows the pixel footprint and keeps the per-texel slope (mipmapped normgen map).
        Assert.Contains("bumpStep = max(uBaseTexel, max(abs(dFdx(uv)), abs(dFdy(uv))));", fragment, StringComparison.Ordinal);
        Assert.Contains("(lumLeft - lumRight) * polarity * 4.0 * slopeScale.x", fragment, StringComparison.Ordinal);
        // M5: ORM red is the occlusion of material assets.
        Assert.Contains("ambientOcclusion = specularMapSample.r;", fragment, StringComparison.Ordinal);
        // R31: the terrain blend reads the alpha ramp.
        Assert.Contains("layerBlend = 1.0 - texture(uOcclusionTexture, vec2(layerBlend, rampRow)).r;", fragment, StringComparison.Ordinal);
        Assert.Contains("uOcclusionTextureEnabled > 0.5 && uRenderMode == 0", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public void PendingTexturesUseTheOfficialDefaultGrey()
    {
        // O12/M6: LLViewerFetchedTexture::sDefaultImagep is 0x77 grey.
        Assert.Equal(0x77, WorldViewport.PendingTextureGrey);
    }
}
