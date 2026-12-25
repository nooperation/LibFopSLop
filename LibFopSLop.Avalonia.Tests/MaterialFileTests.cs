using System.Numerics;
using System.Text.Json;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client.Models;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MaterialFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("libfopslop-materials-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void ReadsValuesAndPicturesWithoutAnyShape()
    {
        File.WriteAllBytes(Path.Combine(_folder, "wood.png"), Png(8, 8, new SKColor(10, 20, 30)));
        var file = Load("""
            {"asset":{"version":"2.0"},
             "materials":[
              {"name":"Wood","doubleSided":true,"alphaMode":"MASK","alphaCutoff":0.25,"emissiveFactor":[0.5,0,1],
               "pbrMetallicRoughness":{"baseColorFactor":[0.1,0.2,0.3,0.4],"metallicFactor":0,"roughnessFactor":0.75,
                "baseColorTexture":{"index":0,"extensions":{"KHR_texture_transform":{"scale":[2,2]}}},"metallicRoughnessTexture":{"index":1}},
               "occlusionTexture":{"index":1},"normalTexture":{"index":2}},
              {}],
             "textures":[{"source":0},{"extensions":{"EXT_texture_webp":{"source":0}}},{"source":1}],
             "images":[{"uri":"wood.png"},{"uri":"gone.png"}]}
            """);

        Assert.Equal(2, file.Surfaces.Count);
        var wood = file.Surfaces[0];
        Assert.Equal(("Wood", new Vector4(0.1f, 0.2f, 0.3f, 0.4f), 0f, 0.75f), (wood.Name, wood.BaseColor, wood.Metallic, wood.Roughness));
        Assert.Equal((new Vector3(0.5f, 0, 1), PbrAlphaMode.Mask, 0.25f, true), (wood.Emissive, wood.AlphaMode, wood.AlphaCutoff, wood.DoubleSided));
        Assert.Equal("wood.png", wood.BaseColorPicture!.Name);
        Assert.Same(wood.BaseColorPicture, wood.MetallicRoughnessPicture);
        Assert.True(wood.OcclusionIsPacked);
        Assert.Null(wood.NormalPicture);
        Assert.Equal(new ImportedSurface((string?)null), file.Surfaces[1]);
        Assert.Contains(file.Notes, static note => note.Contains("gone.png", StringComparison.Ordinal));
        Assert.Contains(file.Notes, static note => note.Contains("Repeats", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"asset":{"version":"2.0"}}""", "no materials")]
    [InlineData("""{"materials":[{"normalTexture":{"index":4}}]}""", "damaged")]
    [InlineData("not json", "damaged")]
    public void SaysWhyAFileCannotBeUsed(string text, string reason)
    {
        Assert.Contains(reason, Assert.Throws<ModelImportException>(() => Load(text)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PacksOcclusionIntoTheRed()
    {
        var metal = new ImportedPicture("metal.png", Png(8, 8, new SKColor(1, 100, 200, 128)));
        var shade = new ImportedPicture("shade.png", Png(4, 4, new SKColor(60, 61, 62)));

        Assert.Equal([60, 100, 200, 255], Pixel(new ImportedSurface("a") { MetallicRoughnessPicture = metal, OcclusionPicture = shade }));
        // Without occlusion the red says nothing, and has to be full.
        Assert.Equal([255, 100, 200, 255], Pixel(new ImportedSurface("a") { MetallicRoughnessPicture = metal }));
        Assert.Equal([1, 100, 200, 255], Pixel(new ImportedSurface("a") { MetallicRoughnessPicture = metal, OcclusionIsPacked = true }));
        Assert.Equal([60, 255, 255, 255], Pixel(new ImportedSurface("a") { OcclusionPicture = shade }));

        static byte[] Pixel(ImportedSurface surface)
        {
            var texture = Assert.Single(SurfaceTexturePreparation.Plan(surface, allow2k: false).Textures);
            Assert.Equal(SurfaceMap.MetallicRoughness, texture.Map);
            return SurfaceTexturePreparation.Render(texture)[..4];
        }
    }

    [Fact]
    public void SharedTexturesArePaidForOnce()
    {
        var picture = new ImportedPicture("skin.png", Png(300, 200, SKColors.Red));
        var benefits = new ViewerBenefits { TextureUploadCost = 10 };
        var first = SurfaceTexturePreparation.Plan(new ImportedSurface("a") { BaseColorPicture = picture, EmissivePicture = picture }, false).Textures;
        var second = SurfaceTexturePreparation.Plan(new ImportedSurface("b") { BaseColorPicture = picture, NormalPicture = new ImportedPicture("bad", [1, 2, 3]) }, false);

        Assert.Equal((256, 128), (first[0].Width, first[0].Height));
        // The base colour may have alpha and the glow may not, so those two differ.
        Assert.Equal(20, SurfaceTexturePreparation.Cost([.. first, .. second.Textures], [], benefits));
        Assert.Equal(10, SurfaceTexturePreparation.Cost([.. first, .. second.Textures], [first[0].Key], benefits));
        Assert.Contains("bad", Assert.Single(second.Notes), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("textures/Wood_Normal.png", "Normal", "Wood_Normal")]
    [InlineData("a\\oak.jpg", "Base Color", "oak (Base Color)")]
    [InlineData("oak basecolor.jpg", "Base Color", "oak basecolor")]
    [InlineData("", "Emissive", "Emissive")]
    public void NamesTexturesAsTheOfficialViewerDoes(string picture, string label, string expected)
    {
        Assert.Equal(expected, SurfaceTexturePreparation.TextureName(picture, label));
    }

    [Theory]
    [InlineData("Wood", "Scene", 1, "chair (Wood)")]
    [InlineData(null, "Scene", 1, "chair (Scene)")]
    [InlineData(null, null, 1, "chair")]
    [InlineData(null, "Scene", 3, "chair (Material 2)")]
    public void NamesMaterialsAfterTheFile(string? material, string? scene, int count, string expected)
    {
        Assert.Equal(expected, SurfaceUploader.ItemName("chair", material, scene, 1, count));
    }

    [Fact]
    public void AMaterialOfItsOwnCarriesNoOverrideMarks()
    {
        var id = Guid.NewGuid();
        var json = PbrMaterialOverrideCodec.EncodeAsset(SurfaceUploader.Describe(new ImportedSurface("a"), false, map => map == SurfaceMap.MetallicRoughness ? id : null));

        using var document = JsonDocument.Parse(json);
        var material = document.RootElement.GetProperty("materials")[0];
        Assert.False(material.TryGetProperty("extras", out _));
        Assert.False(material.TryGetProperty("normalTexture", out _));
        Assert.True(material.TryGetProperty("occlusionTexture", out _));
        Assert.Equal(1f, material.GetProperty("pbrMetallicRoughness").GetProperty("metallicFactor").GetSingle());
        Assert.Equal(0f, material.GetProperty("emissiveFactor")[0].GetSingle());
        Assert.Equal(id, PbrMaterialOverrideCodec.Decode(json).MetallicRoughnessTexture.TextureId);
    }

    private ImportedSurfaces Load(string text)
    {
        var path = Path.Combine(_folder, "thing.gltf");
        File.WriteAllText(path, text);
        return ImportedSurfaces.Load(path);
    }

    private static byte[] Png(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
