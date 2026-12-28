using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TextureColorsTests
{
    [Fact]
    public void AClearPixelHasNoSayInTheAverage()
    {
        Assert.Equal(0xFF0000FFu, TextureColors.Average([255, 0, 0, 255]));
        Assert.Equal(0x80203040u, TextureColors.Average([0x40, 0x30, 0x20, 255, 255, 255, 255, 0]));
        Assert.Equal(0xFF000080u, TextureColors.Average([0, 0, 0, 255, 255, 0, 0, 255]));
        Assert.Equal(0u, TextureColors.Average([1, 2, 3, 0]) >> 24);
    }

    [Theory]
    [InlineData(WorldTextureCompression.Bc1)]
    [InlineData(WorldTextureCompression.Bc3)]
    public void TheAverageIsReadFromTheSmallestLevel(WorldTextureCompression format)
    {
        // 5:6:5 red, then blue; the first texel has the first colour
        byte[] color = [0x00, 0xF8, 0x1F, 0x00, 0, 0, 0, 0];
        byte[] block = format == WorldTextureCompression.Bc1 ? color : [128, 0, 0, 0, 0, 0, 0, 0, .. color];
        var texture = new WorldCompressedTexture(format, 4, 4, [new byte[block.Length], new byte[block.Length], block]);
        Assert.True(TextureColors.TryReadAverage(texture, out var average));
        Assert.Equal(format == WorldTextureCompression.Bc1 ? 0xFF0000FFu : 0x800000FFu, average);

        color[4] = 2;
        block = format == WorldTextureCompression.Bc1 ? color : [128, 0, 0, 0, 0, 0, 0, 0, .. color];
        Assert.True(TextureColors.TryReadAverage(texture with { Levels = [[0], [0], block] }, out average));
        Assert.Equal(0x5500AAu, average & 0xFFFFFF);
    }

    [Fact]
    public void OtherFormatsAndShortChainsHaveNoAverage()
    {
        Assert.False(TextureColors.TryReadAverage(new WorldCompressedTexture(WorldTextureCompression.Etc2Rgb, 1, 1, [new byte[8]]), out _));
        Assert.False(TextureColors.TryReadAverage(new WorldCompressedTexture(WorldTextureCompression.Bc1, 4, 4, [new byte[8]]), out _));
        Assert.False(TextureColors.TryReadAverage(new WorldCompressedTexture(WorldTextureCompression.Bc1, 1, 1, [[]]), out _));
    }

    [Fact]
    public async Task ColorsAreKeptOnDisk()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fopslop-colors-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ids = Enumerable.Range(0, TextureColors.BatchSize + 5).Select(static _ => Guid.NewGuid()).ToArray();
            var first = new TextureColors();
            await first.OpenAsync(directory);
            for (var index = 0; index < ids.Length; index++)
            {
                first.Learn(ids[index], (uint)index);
            }

            // What is known stays
            first.Learn(ids[3], 77);
            first.Flush();

            var second = new TextureColors();
            var serial = second.Serial;
            await second.OpenAsync(directory);
            Assert.NotEqual(serial, second.Serial);
            Assert.Equal(ids.Length, second.Count);
            Assert.True(second.TryGet(ids[3], out var color));
            Assert.Equal(3u, color);
            Assert.True(second.TryGet(ids[^1], out color));
            Assert.Equal((uint)ids.Length - 1, color);

            Assert.True(second.Clear() > 0);
            Assert.Equal(0, second.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(2048, 2016)]
    [InlineData(256, 252)]
    public void EveryLayerOfThePaletteIsItsOwnNearestColor(int layers, int expected)
    {
        var palette = new TextureColorPalette(layers);
        Assert.Equal(expected, palette.Count);
        var pixels = palette.Pixels();
        Assert.Equal(expected * 4, pixels.Length);
        for (var layer = 0; layer < palette.Count; layer++)
        {
            Assert.Equal(layer, palette.LayerOf(BitConverter.ToUInt32(pixels, layer * 4)));
        }

        Assert.Equal(0, palette.LayerOf(0xFF000000));
        Assert.Equal(expected - 1, palette.LayerOf(0xFFFFFFFF));
    }

    [Fact]
    public async Task TheLineTakesWhoMattersMostWhenAPlaceGetsFree()
    {
        var line = new PriorityLine(1);
        await line.EnterAsync(static () => 9);
        var priorities = new[] { 2, 3, 3 };
        var waits = Enumerable.Range(0, 3).Select(index => line.EnterAsync(() => priorities[index])).ToArray();
        Assert.Equal(3, line.Waiting);

        // The camera turned meanwhile
        priorities[2] = 0;
        line.Leave();
        await waits[2];
        Assert.False(waits[0].IsCompleted);
        line.Leave();
        await waits[0];
        line.Leave();
        await waits[1];
        line.Leave();
        Assert.True(line.EnterAsync(static () => 0).IsCompleted);
        Assert.Equal(0, line.Waiting);
    }

    [Fact]
    public async Task CoarseFirstLearnsTheColorOfAWorldTexture()
    {
        using var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(64, 64, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul));
        bitmap.Erase(new SkiaSharp.SKColor(200, 100, 50));
        var bytes = TestJpeg2000.Encode(bitmap);
        var id = Guid.NewGuid();
        Assert.NotNull(await new WorldTextureAssetService().DecodeForTestAsync(bytes, 128, pixelsRequired: true, id));
        Assert.False(TextureColors.Shared.Knows(id));

        Assert.NotNull(await new WorldTextureAssetService { CoarseFirst = true }.DecodeForTestAsync(bytes, 128, pixelsRequired: true, id));
        Assert.True(TextureColors.Shared.TryGet(id, out var color));
        Assert.Equal(200, (double)(color & 255), tolerance: 3.0);
        Assert.Equal(100, (double)((color >> 8) & 255), tolerance: 3.0);
        Assert.Equal(50, (double)((color >> 16) & 255), tolerance: 3.0);
    }
}
