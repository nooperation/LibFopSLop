using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Jpeg2000.Tests;

public sealed class ApiTests
{
    private static byte[] Load(string file) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file));

    [Fact]
    public void ReadsHeaderInfo()
    {
        Assert.True(Jpeg2000Decoder.TryReadInfo(Load("m001.j2k"), out var info));
        Assert.Equal(96, info.Width);
        Assert.Equal(64, info.Height);
        Assert.Equal(3, info.Components);
        Assert.Equal(6, info.ResolutionLevels);
        Assert.Equal(1, info.Layers);
    }

    [Fact]
    public void DecodingIsUnchangedAcrossAPoolTrim()
    {
        var bytes = Load("m001.j2k");
        var before = Jpeg2000Decoder.DecodeRgba(bytes).Rgba;
        Jpeg2000Decoder.TrimPooledBuffers();
        var after = Jpeg2000Decoder.DecodeRgba(bytes).Rgba;
        Jpeg2000Decoder.TrimPooledBuffers();
        Assert.Equal(before, after);
        Assert.Equal(before, Jpeg2000Decoder.DecodeRgba(bytes).Rgba);
    }

    [Fact]
    public void RgbaMatchesComponentsForEightBitRgb()
    {
        var bytes = Load("m001.j2k");
        var image = Jpeg2000Decoder.DecodeRgba(bytes);
        var comps = Jpeg2000Decoder.DecodeComponents(bytes, 0, 0, out _, out _, out _, out _);
        Assert.Equal(96, image.Width);
        Assert.Equal(64, image.Height);
        Assert.False(image.HasAlpha);
        for (var i = 0; i < 96 * 64; i++)
        {
            Assert.Equal((byte)comps[0][i], image.Rgba[i * 4]);
            Assert.Equal((byte)comps[1][i], image.Rgba[i * 4 + 1]);
            Assert.Equal((byte)comps[2][i], image.Rgba[i * 4 + 2]);
            Assert.Equal(255, image.Rgba[i * 4 + 3]);
        }
    }

    [Fact]
    public void FourComponentsCarryAlpha()
    {
        var image = Jpeg2000Decoder.DecodeRgba(Load("m004.j2k"));
        Assert.Equal(4, image.Components);
        Assert.True(image.HasAlpha);
    }

    [Fact]
    public void GrayIsReplicated()
    {
        var image = Jpeg2000Decoder.DecodeRgba(Load("m045.j2k"));
        Assert.Equal(1, image.Components);
        for (var i = 0; i < image.Width * image.Height; i++)
        {
            Assert.Equal(image.Rgba[i * 4], image.Rgba[i * 4 + 1]);
            Assert.Equal(image.Rgba[i * 4], image.Rgba[i * 4 + 2]);
        }
    }

    [Fact]
    public void ReductionHalvesDimensions()
    {
        var bytes = Load("m001.j2k");
        Assert.True(Jpeg2000Decoder.TryReadInfo(bytes, out var info));
        Assert.Equal(2, Jpeg2000Decoder.SelectReduction(info, 24));
        Assert.Equal(1, Jpeg2000Decoder.SelectReduction(info, 25));
        Assert.Equal(0, Jpeg2000Decoder.SelectReduction(info, 0));
        var image = Jpeg2000Decoder.DecodeRgba(bytes, reduce: 2);
        Assert.Equal(24, image.Width);
        Assert.Equal(16, image.Height);
    }

    [Fact]
    public void DecodesConcurrently()
    {
        var bytes = Load("m002.j2k");
        var expected = Jpeg2000Decoder.DecodeRgba(bytes).Rgba;
        Parallel.For(0, 32, _ => Assert.Equal(expected, Jpeg2000Decoder.DecodeRgba(bytes).Rgba));
    }

    [Fact]
    public void UnwrapsJp2Files()
    {
        var codestream = Load("m001.j2k");
        using var jp2 = new MemoryStream();
        void Box(uint type, ReadOnlySpan<byte> contents)
        {
            Span<byte> header = stackalloc byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(contents.Length + 8));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header[4..], type);
            jp2.Write(header);
            jp2.Write(contents);
        }
        Box(0x6a502020, [0x0d, 0x0a, 0x87, 0x0a]);
        Box(0x66747970, "jp2 \0\0\0\0jp2 "u8);
        Box(0x6a703263, codestream);
        var expected = Jpeg2000Decoder.DecodeRgba(codestream).Rgba;
        Assert.Equal(expected, Jpeg2000Decoder.DecodeRgba(jp2.ToArray()).Rgba);
        Assert.True(Jpeg2000Decoder.TryReadInfo(jp2.ToArray(), out var info));
        Assert.Equal(96, info.Width);
    }
}
