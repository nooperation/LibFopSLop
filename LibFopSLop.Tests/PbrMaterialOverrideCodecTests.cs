using System.Numerics;
using System.Text.Json;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests;

public sealed class PbrMaterialOverrideCodecTests
{
    [Fact]
    public void DefaultOverrideEncodesTheOfficialEpsilonSentinels()
    {
        var json = PbrMaterialOverrideCodec.Encode(PbrMaterialOverride.Default);
        using var document = JsonDocument.Parse(json);
        var material = document.RootElement.GetProperty("materials")[0];
        var pbr = material.GetProperty("pbrMetallicRoughness");
        var extras = material.GetProperty("extras");

        Assert.Equal("OPAQUE", material.GetProperty("alphaMode").GetString());
        Assert.False(material.GetProperty("doubleSided").GetBoolean());
        Assert.True(extras.GetProperty("override_alpha_mode").GetBoolean());
        Assert.True(extras.GetProperty("override_double_sided").GetBoolean());
        // Defaults are nudged off their values so the grid verifier sees explicit overrides.
        Assert.True(pbr.GetProperty("baseColorFactor")[3].GetSingle() < 1f);
        Assert.True(pbr.GetProperty("metallicFactor").GetSingle() < 1f);
        Assert.True(pbr.GetProperty("roughnessFactor").GetSingle() < 1f);
        Assert.True(material.GetProperty("alphaCutoff").GetSingle() < 0.5f);
        Assert.True(material.GetProperty("emissiveFactor")[0].GetSingle() > 0f);
        Assert.False(document.RootElement.TryGetProperty("textures", out _));
    }

    [Fact]
    public void TexturesEncodeAsUuidImageUrisInTheOfficialOrder()
    {
        var baseId = Guid.NewGuid();
        var metallicId = Guid.NewGuid();
        var emissiveId = Guid.NewGuid();
        var material = PbrMaterialOverride.Default with
        {
            BaseColorTexture = new PbrTextureBinding(
                PbrTextureState.Texture,
                baseId,
                new PbrTextureTransform(new Vector2(0.1f, 0.2f), new Vector2(2f, 3f), 0.5f)),
            NormalTexture = PbrTextureBinding.None,
            MetallicRoughnessTexture = new PbrTextureBinding(PbrTextureState.Texture, metallicId),
            EmissiveTexture = new PbrTextureBinding(PbrTextureState.Texture, emissiveId),
            AlphaMode = PbrAlphaMode.Blend,
            AlphaCutoff = 0.3f,
            DoubleSided = true,
        };

        var json = PbrMaterialOverrideCodec.Encode(material);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var mat = root.GetProperty("materials")[0];
        var pbr = mat.GetProperty("pbrMetallicRoughness");
        var images = root.GetProperty("images");

        Assert.Equal(0, pbr.GetProperty("baseColorTexture").GetProperty("index").GetInt32());
        Assert.Equal(1, mat.GetProperty("normalTexture").GetProperty("index").GetInt32());
        Assert.Equal(2, pbr.GetProperty("metallicRoughnessTexture").GetProperty("index").GetInt32());
        Assert.Equal(3, mat.GetProperty("emissiveTexture").GetProperty("index").GetInt32());
        // The ORM compliance copy duplicates the metallic-roughness image (no deduplication).
        Assert.Equal(4, mat.GetProperty("occlusionTexture").GetProperty("index").GetInt32());
        Assert.Equal(baseId.ToString("D"), images[0].GetProperty("uri").GetString());
        Assert.Equal(PbrMaterialOverrideCodec.OverrideNullTextureId.ToString("D"), images[1].GetProperty("uri").GetString());
        Assert.Equal(metallicId.ToString("D"), images[2].GetProperty("uri").GetString());
        Assert.Equal(emissiveId.ToString("D"), images[3].GetProperty("uri").GetString());
        Assert.Equal(metallicId.ToString("D"), images[4].GetProperty("uri").GetString());

        var transform = pbr.GetProperty("baseColorTexture")
            .GetProperty("extensions")
            .GetProperty("KHR_texture_transform");
        Assert.Equal(0.1f, transform.GetProperty("offset")[0].GetSingle(), 5);
        Assert.Equal(0.2f, transform.GetProperty("offset")[1].GetSingle(), 5);
        Assert.Equal(2f, transform.GetProperty("scale")[0].GetSingle(), 5);
        Assert.Equal(3f, transform.GetProperty("scale")[1].GetSingle(), 5);
        Assert.Equal(0.5f, transform.GetProperty("rotation").GetSingle(), 5);
        Assert.Equal("BLEND", mat.GetProperty("alphaMode").GetString());
        Assert.False(mat.TryGetProperty("extras", out _));
    }

    [Fact]
    public void DecodeReversesTheEncoding()
    {
        var material = new PbrMaterialOverride(
            new PbrTextureBinding(PbrTextureState.Texture, Guid.NewGuid()),
            PbrTextureBinding.Inherit,
            new PbrTextureBinding(PbrTextureState.None),
            new PbrTextureBinding(
                PbrTextureState.Texture,
                Guid.NewGuid(),
                new PbrTextureTransform(new Vector2(-0.25f, 0.75f), new Vector2(0.5f, 4f), -1.5f)),
            new Vector4(0.2f, 0.4f, 0.6f, 0.8f),
            0.5f,
            0.25f,
            new Vector3(0.1f, 0.2f, 0.3f),
            PbrAlphaMode.Mask,
            0.35f,
            DoubleSided: true);

        var decoded = PbrMaterialOverrideCodec.Decode(PbrMaterialOverrideCodec.Encode(material));

        Assert.Equal(PbrTextureState.Texture, decoded.BaseColorTexture.State);
        Assert.Equal(material.BaseColorTexture.TextureId, decoded.BaseColorTexture.TextureId);
        Assert.Equal(PbrTextureState.Inherit, decoded.NormalTexture.State);
        Assert.Equal(PbrTextureState.None, decoded.MetallicRoughnessTexture.State);
        Assert.Equal(PbrTextureState.Texture, decoded.EmissiveTexture.State);
        Assert.Equal(material.EmissiveTexture.TextureId, decoded.EmissiveTexture.TextureId);
        Assert.Equal(-0.25f, decoded.EmissiveTexture.EffectiveTransform.Offset.X, 5);
        Assert.Equal(0.75f, decoded.EmissiveTexture.EffectiveTransform.Offset.Y, 5);
        Assert.Equal(0.5f, decoded.EmissiveTexture.EffectiveTransform.Scale.X, 5);
        Assert.Equal(4f, decoded.EmissiveTexture.EffectiveTransform.Scale.Y, 5);
        Assert.Equal(-1.5f, decoded.EmissiveTexture.EffectiveTransform.Rotation, 5);
        Assert.Equal(0.2f, decoded.BaseColor.X, 5);
        Assert.Equal(0.8f, decoded.BaseColor.W, 5);
        Assert.Equal(0.5f, decoded.MetallicFactor, 5);
        Assert.Equal(0.25f, decoded.RoughnessFactor, 5);
        Assert.Equal(0.1f, decoded.EmissiveColor.X, 5);
        Assert.Equal(PbrAlphaMode.Mask, decoded.AlphaMode);
        Assert.Equal(0.35f, decoded.AlphaCutoff, 5);
        Assert.True(decoded.DoubleSided);
    }

    [Fact]
    public void DefaultSentinelValuesDecodeBackToTheDefaults()
    {
        var decoded = PbrMaterialOverrideCodec.Decode(
            PbrMaterialOverrideCodec.Encode(PbrMaterialOverride.Default));

        Assert.Equal(Vector4.One, decoded.BaseColor);
        Assert.Equal(1f, decoded.MetallicFactor);
        Assert.Equal(1f, decoded.RoughnessFactor);
        Assert.Equal(0f, decoded.EmissiveColor.X);
        Assert.Equal(0f, decoded.EmissiveColor.Y);
        Assert.Equal(0f, decoded.EmissiveColor.Z);
        Assert.Equal(PbrMaterialOverride.DefaultAlphaCutoff, decoded.AlphaCutoff);
        Assert.True(decoded.AlphaModeSpecified);
        Assert.True(decoded.DoubleSidedSpecified);
    }

    [Fact]
    public void MissingAlphaSpecificationDecodesAsInheritedAndRoundTrips()
    {
        // A hand-written OPAQUE document without the extra flag means "inherit the base mode".
        const string json = """
            {"asset":{"version":"2.0"},"materials":[{"pbrMetallicRoughness":{},"alphaMode":"OPAQUE","doubleSided":true}]}
            """;
        var decoded = PbrMaterialOverrideCodec.Decode(json);
        Assert.False(decoded.AlphaModeSpecified);
        Assert.True(decoded.DoubleSidedSpecified);

        using var reencoded = JsonDocument.Parse(PbrMaterialOverrideCodec.Encode(decoded));
        var reencodedMaterial = reencoded.RootElement.GetProperty("materials")[0];
        // With neither flag set the writer emits no extras at all.
        Assert.False(reencodedMaterial.TryGetProperty("extras", out _));
    }

    [Fact]
    public void DecodeRejectsAMissingTextureImage()
    {
        const string json = """
            {"asset":{"version":"2.0"},"materials":[{"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}]}
            """;
        Assert.Throws<FormatException>(() => PbrMaterialOverrideCodec.Decode(json));
    }

    [Fact]
    public void EncodeRejectsOutOfRangeFactorsAndEmptyTextureIds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PbrMaterialOverrideCodec.Encode(
            PbrMaterialOverride.Default with { BaseColor = new Vector4(2, 0, 0, 1) }));
        Assert.Throws<ArgumentException>(() => PbrMaterialOverrideCodec.Encode(
            PbrMaterialOverride.Default with
            {
                BaseColorTexture = new PbrTextureBinding(PbrTextureState.Texture, Guid.Empty),
            }));
    }
}
