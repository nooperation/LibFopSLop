using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client.Models;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ModelUploadWindowTests
{
    [Fact]
    public void ASharedPictureIsSentOnceAtAGridSize()
    {
        var model = Import([
            new ImportedMaterial("a", Vector4.One) { ImageName = "bark.png", Image = Picture(1500, 300) },
            new ImportedMaterial("b", Vector4.One) { ImageName = "bark.png", Image = Picture(1500, 300) },
            new ImportedMaterial("c", Vector4.One) { ImageName = "broken.png", Image = [1, 2, 3] },
            new ImportedMaterial("d", Vector4.One)]);
        var built = ModelBuilder.Build(model, new ModelBuildOptions());
        var (instances, textures, notes) = ModelTexturePreparation.Prepare(model, built);

        var texture = Assert.Single(textures);
        Assert.Equal(("bark", 1024, 128), (texture.Name, texture.Width, texture.Height));
        Assert.Contains("broken.png", Assert.Single(notes));
        var looks = built.Materials[instances[0].Mesh].Zip(instances[0].Faces).ToDictionary(static pair => pair.First, static pair => pair.Second.Texture);
        Assert.Equal([0, 0, null, null], Enumerable.Range(0, 4).Select(material => looks[material]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(ModelPreviewRenderer.PhysicsView)]
    public void ThePreviewShowsTheNearSide(int view)
    {
        // Four quads one behind the other, the first (red) nearest to the eye at -y.
        var model = Import([
            new ImportedMaterial("a", new Vector4(1, 0, 0, 1)), new ImportedMaterial("b", new Vector4(0, 1, 0, 1)),
            new ImportedMaterial("c", new Vector4(0, 1, 0, 1)), new ImportedMaterial("d", new Vector4(0, 1, 0, 1))]);
        var built = ModelBuilder.Build(model, new ModelBuildOptions { LowestShare = 1, LowShare = 1, MediumShare = 1 });
        var pixels = ModelPreviewRenderer.Draw(ModelPreviewRenderer.Triangles(built, view), built.Size, 0, 0, 64, 64);

        var middle = ((32 * 64) + 30) * 4;
        var (blue, green, red) = (pixels[middle], pixels[middle + 1], pixels[middle + 2]);
        if (view == ModelPreviewRenderer.PhysicsView)
        {
            Assert.True(blue > green && green > red && blue > 60);
        }
        else
        {
            Assert.True(red > 60 && green == 0 && blue == 0);
        }

        // The corner is background.
        Assert.Equal([58, 50, 46, 255], pixels[..4]);
    }

    [Fact]
    public void ThePreviewShowsPicturesTheRightWayUpAndThroughHoles()
    {
        // Red above, a hole below; what is behind the hole is green.
        using var bitmap = new SKBitmap(new SKImageInfo(2, 2, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.SetPixel(0, 0, SKColors.Red);
        bitmap.SetPixel(1, 0, SKColors.Red);
        bitmap.SetPixel(0, 1, SKColors.Transparent);
        bitmap.SetPixel(1, 1, SKColors.Transparent);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var model = Import([
            new ImportedMaterial("a", Vector4.One) { ImageName = "half.png", Image = data.ToArray() },
            new ImportedMaterial("b", new Vector4(0, 1, 0, 1)),
            new ImportedMaterial("c", Vector4.One) { ImageName = "broken.png", Image = [1, 2, 3] }]);
        var textures = ModelPreviewTexture.Load(model);
        Assert.Equal([0], textures.Keys);
        var built = ModelBuilder.Build(model, new ModelBuildOptions());
        var pixels = ModelPreviewRenderer.Draw(ModelPreviewRenderer.Triangles(built, 0, textures), built.Size, 0, 0, 64, 64);

        Assert.True(Pixel(27) is { Red: > 60, Green: 0 });
        Assert.True(Pixel(37) is { Red: 0, Green: > 60 });

        (byte Red, byte Green) Pixel(int row)
        {
            var at = ((row * 64) + 30) * 4;
            return (pixels[at + 2], pixels[at + 1]);
        }
    }

    private static ImportedModel Import(IReadOnlyList<ImportedMaterial> materials)
    {
        var faces = materials.Select((_, index) => new ModelFace(
            [new(-1, index, -1), new(1, index, -1), new(1, index, 1), new(-1, index, 1)],
            [-Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitY],
            [new(0, 0), new(1, 0), new(1, 1), new(0, 1)],
            [0, 1, 2, 0, 2, 3]) { Material = index }).ToArray();
        return new ImportedModel("quads", materials, [new ImportedMesh("quads", new ModelGeometry(faces))], [new ImportedInstance(0, "quads", Matrix4x4.Identity)]);
    }

    private static byte[] Picture(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SaddleBrown);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }
}
