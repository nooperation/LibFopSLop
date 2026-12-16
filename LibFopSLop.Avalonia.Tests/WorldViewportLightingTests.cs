using System.Numerics;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldViewportLightingTests
{
    [Fact]
    public void LegacyShininessUsesTheOfficialShinyTable()
    {
        Assert.Equal(0f, WorldViewport.LegacyShininess(0));
        Assert.Equal(0.25f, WorldViewport.LegacyShininess(1));
        Assert.Equal(0.5f, WorldViewport.LegacyShininess(2));
        Assert.Equal(0.75f, WorldViewport.LegacyShininess(3));
    }

    [Fact]
    public void LegacySpecularUsesTheMaterialOnlyWithASpecularMap()
    {
        // llvovolume.cpp: a legacy material without a specular map still takes the shiny table.
        var shinyOnly = new WorldSurfaceMaterial
        {
            Shiny = 2,
            LegacyMaterialId = Guid.NewGuid(),
            SpecularColor = new Vector3(0.1f, 0.2f, 0.3f),
            SpecularGlossiness = 0.9f,
            EnvironmentIntensity = 0.8f,
        };
        var shinyResult = WorldViewport.SelectLegacySpecular(shinyOnly);
        Assert.Equal(new Vector3(0.5f), shinyResult.Color);
        Assert.Equal(0.5f, shinyResult.Glossiness);
        Assert.Equal(0.5f, shinyResult.EnvironmentIntensity);

        var mapped = shinyOnly with { SpecularTextureId = Guid.NewGuid() };
        var mappedResult = WorldViewport.SelectLegacySpecular(mapped);
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), mappedResult.Color);
        Assert.Equal(0.9f, mappedResult.Glossiness);
        Assert.Equal(0.8f, mappedResult.EnvironmentIntensity);
    }

    [Fact]
    public void DataTexturesUploadUncompressedWhileTheirPixelsAreResident()
    {
        var compressed = new WorldCompressedTexture(WorldTextureCompression.Bc1, 4, 4, [new byte[8]]);
        var resident = new WorldTextureAsset(Guid.NewGuid(), 4, 4, new byte[64], false) { Compressed = compressed };
        var released = resident with { Rgba = [] };

        // Colour textures keep BC; normal/specular/ORM maps upload RGBA (T3).
        Assert.Same(compressed, WorldViewport.SelectUploadCompression(resident, bcAvailable: true, dataTexture: false));
        Assert.Null(WorldViewport.SelectUploadCompression(resident, bcAvailable: true, dataTexture: true));
        // Released pixels fall back to the BC payload rather than uploading nothing.
        Assert.Same(compressed, WorldViewport.SelectUploadCompression(released, bcAvailable: true, dataTexture: true));
        Assert.Null(WorldViewport.SelectUploadCompression(resident, bcAvailable: false, dataTexture: false));
    }

    [Fact]
    public void DataTextureIdsCoverNormalSpecularAndOrmMaps()
    {
        var material = new WorldSurfaceMaterial
        {
            TextureId = Guid.NewGuid(),
            NormalTextureId = Guid.NewGuid(),
            SpecularTextureId = Guid.NewGuid(),
            PbrMetallicRoughnessTextureId = Guid.NewGuid(),
            OcclusionTextureId = Guid.NewGuid(),
            PbrEmissiveTextureId = Guid.NewGuid(),
        };
        var ids = new HashSet<Guid>();
        WorldViewport.AddDataTextureIds(ids, material);
        Assert.Equal(4, ids.Count);
        Assert.Contains(material.NormalTextureId, ids);
        Assert.Contains(material.SpecularTextureId, ids);
        Assert.Contains(material.PbrMetallicRoughnessTextureId, ids);
        Assert.Contains(material.OcclusionTextureId, ids);
        Assert.DoesNotContain(material.TextureId, ids);
        Assert.DoesNotContain(material.PbrEmissiveTextureId, ids);
    }
}
