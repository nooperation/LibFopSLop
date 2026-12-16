using System.Text;
using CoreJ2K;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// JPEG2000 streams with 1, 2 or 5 components map like LLImageJ2COJ::decodeImpl: the first min(n, 4)
/// components become the raw image's channels, and the GL upload treats one channel as luminance and two as
/// luminance-alpha.
/// </summary>
public sealed class Jpeg2000ComponentTests
{
    private const int Size = 16;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void DecodesComponentCountsLikeTheOfficialViewer(int components)
    {
        var values = new byte[] { 200, 90, 40, 120, 77 };
        var codestream = Encode(components, values);

        var decoded = WorldTextureAssetService.DecodeTextureRgba(codestream, 0, strictPrefix: false);

        Assert.NotNull(decoded);
        Assert.Equal(Size, decoded.Width);
        Assert.Equal(Size, decoded.Height);
        var pixel = decoded.Rgba.AsSpan(((Size / 2) * Size + (Size / 2)) * 4, 4).ToArray();
        byte[] expected = components switch
        {
            1 => [values[0], values[0], values[0], 255],
            2 => [values[0], values[0], values[0], values[1]],
            3 => [values[0], values[1], values[2], 255],
            _ => [values[0], values[1], values[2], values[3]],
        };

        for (var channel = 0; channel < 4; channel++)
        {
            Assert.InRange(pixel[channel], expected[channel] - 3, expected[channel] + 3);
        }

        Assert.Equal(components is 2 or >= 4, decoded.HasAlpha);
    }

    [Fact]
    public void ReadsComponentCountFromTheSizMarker()
    {
        Assert.True(LibFopSLop.Jpeg2000.Jpeg2000Decoder.TryReadInfo(Encode(2, [10, 20]), out var two));
        Assert.Equal(2, two.Components);
        Assert.True(LibFopSLop.Jpeg2000.Jpeg2000Decoder.TryReadInfo(Encode(5, [1, 2, 3, 4, 5]), out var five));
        Assert.Equal(5, five.Components);
        Assert.False(LibFopSLop.Jpeg2000.Jpeg2000Decoder.TryReadInfo([1, 2, 3], out _));
    }

    private static byte[] Encode(int components, byte[] values)
    {
        var streams = new List<Stream>();
        for (var component = 0; component < components; component++)
        {
            var header = Encoding.ASCII.GetBytes($"P5\n{Size} {Size}\n255\n");
            var data = new byte[header.Length + (Size * Size)];
            header.CopyTo(data, 0);
            Array.Fill(data, values[component], header.Length, Size * Size);
            streams.Add(new MemoryStream(data));
        }

        var parameters = J2kImage.GetDefaultEncoderParameterList();
        parameters["lossless"] = "on";
        parameters["file_format"] = "off";
        return J2kImage.ToBytes(J2kImage.CreateEncodableSource(streams), parameters);
    }
}
