using System.Numerics;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using SkiaSharp;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PanoramaComposerTests
{
    private const int Side = 65;

    // Every pixel holds the direction it was seen in, as a renderer with this camera would draw it
    private static WorldViewportCapture Picture(PanoramaComposer.Side side)
    {
        var pixels = new byte[Side * Side * 4];
        for (var row = 0; row < Side; row++)
        {
            for (var column = 0; column < Side; column++)
            {
                var x = (column * 2f / (Side - 1)) - 1;
                var y = (row * 2f / (Side - 1)) - 1;
                var color = (Vector3.Normalize(side.Look + (side.Right * x) + (side.Up * y)) + Vector3.One) * 127.5f;
                var offset = ((row * Side) + column) * 4;
                pixels[offset] = (byte)MathF.Round(color.X);
                pixels[offset + 1] = (byte)MathF.Round(color.Y);
                pixels[offset + 2] = (byte)MathF.Round(color.Z);
            }
        }

        return new WorldViewportCapture(Side, Side, pixels);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(2.1f)]
    public void EveryDirectionLandsInItsPlaceWithoutSeams(float heading)
    {
        const int Width = 256;
        var image = PanoramaComposer.Compose(PanoramaComposer.Sides(heading).Select(Picture).ToArray(), Width);

        Assert.Equal((Width, Width / 2), (image.Width, image.Height));
        for (var row = 0; row < image.Height; row++)
        {
            for (var column = 0; column < Width; column++)
            {
                // To the right of the middle is clockwise from the heading
                var turn = heading - ((((column + 0.5f) / Width) - 0.5f) * MathF.Tau);
                var latitude = (((row + 0.5f) / image.Height) - 0.5f) * MathF.PI;
                var expected = new Vector3(MathF.Cos(latitude) * MathF.Cos(turn), MathF.Cos(latitude) * MathF.Sin(turn), MathF.Sin(latitude));
                var offset = ((row * Width) + column) * 4;
                var actual = (new Vector3(image.RgbaPixelsBottomUp[offset], image.RgbaPixelsBottomUp[offset + 1], image.RgbaPixelsBottomUp[offset + 2]) / 127.5f) - Vector3.One;
                Assert.True(Vector3.Distance(expected, actual) < 0.02f, $"{column}, {row}: {expected} but {actual}");
            }
        }
    }

    [Theory]
    [InlineData(0f, 90)]
    [InlineData(MathF.PI / 2, 0)]
    [InlineData(MathF.PI, 270)]
    [InlineData(-MathF.PI / 2, 180)]
    public void TheMiddleHasACompassDirection(float heading, double expected)
    {
        Assert.Equal(expected, PanoramaComposer.CompassDegrees(heading), 0.01);
    }

    [Fact]
    public void AMarkedPictureIsStillAPicture()
    {
        var jpeg = SnapshotEncoder.Encode(new WorldViewportCapture(64, 32, new byte[64 * 32 * 4]), SnapshotFormat.Jpeg);
        var marked = PanoramaComposer.AddMetadata(jpeg, 64, 32, 12.5);

        using var image = SKBitmap.Decode(marked);
        Assert.Equal((64, 32), (image.Width, image.Height));
        Assert.Contains("GPano:PoseHeadingDegrees=\"12.5\"", System.Text.Encoding.UTF8.GetString(marked));
        Assert.Equal(marked.Length - jpeg.Length, (marked[4] << 8) + marked[5] + 2);
    }
}
