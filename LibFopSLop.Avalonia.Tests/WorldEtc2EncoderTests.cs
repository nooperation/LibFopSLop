using System.Buffers.Binary;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldEtc2EncoderTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(255, 255, 255)]
    [InlineData(255, 0, 0)]
    [InlineData(17, 130, 201)]
    [InlineData(128, 128, 128)]
    public void SolidColorBlocksDecodeClosely(int red, int green, int blue)
    {
        var block = new byte[64];
        for (var pixel = 0; pixel < 16; pixel++)
        {
            block[pixel * 4] = (byte)red;
            block[pixel * 4 + 1] = (byte)green;
            block[pixel * 4 + 2] = (byte)blue;
            block[pixel * 4 + 3] = 255;
        }

        var decoded = RoundTripColor(block);
        for (var pixel = 0; pixel < 16; pixel++)
        {
            Assert.InRange(Math.Abs(decoded[pixel * 3] - red), 0, 4);
            Assert.InRange(Math.Abs(decoded[pixel * 3 + 1] - green), 0, 4);
            Assert.InRange(Math.Abs(decoded[pixel * 3 + 2] - blue), 0, 4);
        }
    }

    [Fact]
    public void RandomAndGradientBlocksNeverBecomeTheModesThatAreNotWrittenAndStayClose()
    {
        var random = new Random(1234);
        var block = new byte[64];
        double gradientError = 0;
        var gradientSamples = 0;
        for (var iteration = 0; iteration < 4000; iteration++)
        {
            var gradient = iteration % 2 == 0;
            var start = random.Next(0, 200);
            var step = random.Next(1, 14);
            for (var y = 0; y < 4; y++)
            {
                for (var x = 0; x < 4; x++)
                {
                    var offset = ((y * 4) + x) * 4;
                    for (var channel = 0; channel < 3; channel++)
                    {
                        block[offset + channel] = gradient
                            ? (byte)Math.Clamp(start + (x + y) * step + channel * 7, 0, 255)
                            : (byte)random.Next(256);
                    }

                    block[offset + 3] = 255;
                }
            }

            // Reference decoding throws for T and H blocks.
            var decoded = RoundTripColor(block);
            if (gradient)
            {
                for (var pixel = 0; pixel < 16; pixel++)
                {
                    for (var channel = 0; channel < 3; channel++)
                    {
                        var difference = decoded[pixel * 3 + channel] - block[pixel * 4 + channel];
                        gradientError += difference * difference;
                        gradientSamples++;
                    }
                }
            }
        }

        // A slope is what the planar mode is for.
        var psnr = 10 * Math.Log10(255.0 * 255.0 / (gradientError / gradientSamples));
        Assert.True(psnr > 45, $"gradient PSNR {psnr:F1} dB");
    }

    [Fact]
    public void DarkSmoothColoursDoNotFallIntoTiles()
    {
        // Dark grass: a slow change of colour. Each 4x4 block is encoded by itself, so what shows is the step between
        // the last pixel of one block and the first of the next.
        var worst = 0;
        var previous = Array.Empty<int>();
        for (var blockX = 0; blockX < 64; blockX++)
        {
            var block = new byte[64];
            for (var pixel = 0; pixel < 16; pixel++)
            {
                var x = (blockX * 4) + (pixel % 4);
                block[pixel * 4] = (byte)Math.Round(52 + (9 * Math.Sin(x / 17.0)));
                block[(pixel * 4) + 1] = (byte)Math.Round(58 + (7 * Math.Sin(x / 23.0)));
                block[(pixel * 4) + 2] = (byte)Math.Round(34 + (6 * Math.Cos(x / 19.0)));
                block[(pixel * 4) + 3] = 255;
            }

            var decoded = RoundTripColor(block);
            for (var channel = 0; channel < 3 && previous.Length > 0; channel++)
            {
                worst = Math.Max(worst, Math.Abs(decoded[channel] - previous[9 + channel]));
            }

            previous = decoded;
        }

        Assert.InRange(worst, 0, 5);
    }

    [Fact]
    public void TwoToneBlocksUseTheSubBlockSplit()
    {
        // Left half dark, right half bright: flip 0 separates them exactly into the two sub-blocks.
        var block = new byte[64];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var offset = ((y * 4) + x) * 4;
                var value = (byte)(x < 2 ? 20 : 220);
                block[offset] = value;
                block[offset + 1] = value;
                block[offset + 2] = value;
                block[offset + 3] = 255;
            }
        }

        var decoded = RoundTripColor(block);
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var expected = x < 2 ? 20 : 220;
                Assert.InRange(Math.Abs(decoded[((y * 4) + x) * 3] - expected), 0, 6);
            }
        }
    }

    [Fact]
    public void ReferenceDecoderReadsAHandBuiltDifferentialBlock()
    {
        // Differential, flip 0: base1 = (16, 8, 4) in 5 bits, delta (+1, −1, 0), tables 0 and 7, all pixels index 0
        // (+small modifier): sub-block 1 = expand5(16,8,4) + 2, sub-block 2 = expand5(17,7,4) + 47.
        ulong word = 0;
        word |= 16UL << 59;
        word |= 1UL << 56;
        word |= 8UL << 51;
        word |= 7UL << 48; // −1 in 3-bit two's complement
        word |= 4UL << 43;
        word |= 0UL << 40;
        word |= 0UL << 37;
        word |= 7UL << 34;
        word |= 1UL << 33;
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, word);
        var decoded = DecodeColor(bytes);
        static int Expand5(int value) => (value << 3) | (value >> 2);
        Assert.Equal(Expand5(16) + 2, decoded[0]);
        Assert.Equal(Expand5(8) + 2, decoded[1]);
        Assert.Equal(Expand5(4) + 2, decoded[2]);
        var right = (0 * 4 + 3) * 3; // pixel (3, 0)
        Assert.Equal(Expand5(17) + 47, decoded[right]);
        Assert.Equal(Expand5(7) + 47, decoded[right + 1]);
        Assert.Equal(Expand5(4) + 47, decoded[right + 2]);
    }

    [Fact]
    public void UniformAlphaIsExactAndVaryingAlphaIsClose()
    {
        var block = new byte[64];
        foreach (var value in new[] { 0, 1, 77, 128, 254, 255 })
        {
            for (var pixel = 0; pixel < 16; pixel++)
            {
                block[pixel * 4 + 3] = (byte)value;
            }

            var decoded = RoundTripAlpha(block);
            Assert.All(decoded, alpha => Assert.Equal(value, alpha));
        }

        var random = new Random(99);
        for (var iteration = 0; iteration < 500; iteration++)
        {
            var low = random.Next(0, 200);
            var range = random.Next(0, 56);
            for (var pixel = 0; pixel < 16; pixel++)
            {
                block[pixel * 4 + 3] = (byte)(low + random.Next(range + 1));
            }

            var decoded = RoundTripAlpha(block);
            for (var pixel = 0; pixel < 16; pixel++)
            {
                Assert.InRange(Math.Abs(decoded[pixel] - block[pixel * 4 + 3]), 0, 8);
            }
        }

        // Binary cut-out alpha (0/255) must stay on the right side of a 0.5 mask cutoff.
        for (var pixel = 0; pixel < 16; pixel++)
        {
            block[pixel * 4 + 3] = (byte)((pixel % 3 == 0) ? 0 : 255);
        }

        var cutout = RoundTripAlpha(block);
        for (var pixel = 0; pixel < 16; pixel++)
        {
            Assert.Equal(block[pixel * 4 + 3] >= 128, cutout[pixel] >= 128);
        }
    }

    [Fact]
    public void ReferenceDecoderReadsAHandBuiltAlphaBlock()
    {
        // Base 100, multiplier 3, table 0; pixel a (x0,y0) index 7 (+14), pixel b (x0,y1) index 3 (−15), rest 4 (+2).
        ulong word = (100UL << 56) | (3UL << 52) | (0UL << 48);
        for (var pixelNumber = 0; pixelNumber < 16; pixelNumber++)
        {
            var index = pixelNumber switch { 0 => 7UL, 1 => 3UL, _ => 4UL };
            word |= index << (45 - (3 * pixelNumber));
        }

        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, word);
        var decoded = DecodeAlpha(bytes);
        Assert.Equal(100 + 14 * 3, decoded[0]);      // (0,0)
        Assert.Equal(100 - 15 * 3, decoded[4]);      // (0,1) row-major index 4
        Assert.Equal(100 + 2 * 3, decoded[1]);       // (1,0)
    }

    [Fact]
    public void CompressorEmitsEtc2ChainsWithTheBcBlockSizes()
    {
        var pixels = new byte[16 * 8 * 4];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = (byte)index;
            pixels[index + 1] = (byte)(255 - index);
            pixels[index + 2] = 90;
            pixels[index + 3] = (byte)(index % 256);
        }

        var opaque = WorldTextureCompressor.Compress(16, 8, pixels, hasAlpha: false, mipLevels: null, WorldTextureCompressionFamily.Etc2);
        var translucent = WorldTextureCompressor.Compress(16, 8, pixels, hasAlpha: true, mipLevels: null, WorldTextureCompressionFamily.Etc2);
        Assert.NotNull(opaque);
        Assert.NotNull(translucent);
        Assert.Equal(WorldTextureCompression.Etc2Rgb, opaque!.Format);
        Assert.Equal(WorldTextureCompression.Etc2RgbaEac, translucent!.Format);
        Assert.Equal(4 * 2 * 8, opaque.Levels[0].Length);
        Assert.Equal(4 * 2 * 16, translucent.Levels[0].Length);

        // RGBA8_ETC2_EAC blocks are the alpha block followed by the colour block.
        var expectedAlpha = new byte[8];
        var expectedColor = new byte[8];
        var firstBlock = new byte[64];
        for (var y = 0; y < 4; y++)
        {
            Array.Copy(pixels, (y * 16) * 4, firstBlock, y * 16, 16);
        }

        WorldEtc2Encoder.EncodeAlphaBlock(firstBlock, expectedAlpha);
        WorldEtc2Encoder.EncodeColorBlock(firstBlock, expectedColor);
        Assert.Equal(expectedAlpha, translucent.Levels[0].AsSpan(0, 8).ToArray());
        Assert.Equal(expectedColor, translucent.Levels[0].AsSpan(8, 8).ToArray());
    }

    [Fact]
    public void FormatHelpersMapEtc2LikeTheirBcCounterparts()
    {
        Assert.Equal(8, WorldTextureCompressionSupport.BlockBytes(WorldTextureCompression.Etc2Rgb));
        Assert.Equal(16, WorldTextureCompressionSupport.BlockBytes(WorldTextureCompression.Etc2RgbaEac));
        Assert.Equal(8, WorldTextureCompressionSupport.BlockBytes(WorldTextureCompression.Bc1));
        Assert.Equal(16, WorldTextureCompressionSupport.BlockBytes(WorldTextureCompression.Bc3));
        Assert.Equal(WorldTextureCompressionFamily.Etc2, WorldTextureCompressionSupport.FamilyOf(WorldTextureCompression.Etc2Rgb));
        Assert.Equal(WorldTextureCompressionFamily.Etc2, WorldTextureCompressionSupport.FamilyOf(WorldTextureCompression.Etc2RgbaEac));
        Assert.Equal(WorldTextureCompressionFamily.Bc, WorldTextureCompressionSupport.FamilyOf(WorldTextureCompression.Bc3));
        Assert.Equal(0x9274, WorldTextureCompressionSupport.GlInternalFormat(WorldTextureCompression.Etc2Rgb));
        Assert.Equal(0x9278, WorldTextureCompressionSupport.GlInternalFormat(WorldTextureCompression.Etc2RgbaEac));
        Assert.Equal(0x83F0, WorldTextureCompressionSupport.GlInternalFormat(WorldTextureCompression.Bc1));
        Assert.Equal(0x83F3, WorldTextureCompressionSupport.GlInternalFormat(WorldTextureCompression.Bc3));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldTextureCompressionSupport.GlInternalFormat(WorldTextureCompression.None));
    }

    private static int[] RoundTripColor(byte[] block)
    {
        var encoded = new byte[8];
        WorldEtc2Encoder.EncodeColorBlock(block, encoded);
        return DecodeColor(encoded);
    }

    private static int[] RoundTripAlpha(byte[] block)
    {
        var encoded = new byte[8];
        WorldEtc2Encoder.EncodeAlphaBlock(block, encoded);
        return DecodeAlpha(encoded);
    }

    /// <summary>
    /// Reference ETC2 RGB8 decoder for the individual, differential and planar modes, written from the Khronos data
    /// format specification. Returns 16 row-major RGB triples. Throws for T and H blocks.
    /// </summary>
    private static int[] DecodeColor(ReadOnlySpan<byte> data)
    {
        var word = BinaryPrimitives.ReadUInt64BigEndian(data);
        var differential = ((word >> 33) & 1) == 1;
        var flip = (int)((word >> 32) & 1);
        var base1 = new int[3];
        var base2 = new int[3];
        if (differential)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                var shift = 59 - (8 * channel);
                var value = (int)((word >> shift) & 31);
                var delta = (int)((word >> (shift - 3)) & 7);
                if (delta >= 4)
                {
                    delta -= 8;
                }

                var second = value + delta;
                if (second is < 0 or > 31 && channel == 2)
                {
                    return DecodePlanar(word);
                }

                if (second is < 0 or > 31)
                {
                    throw new InvalidOperationException($"Channel {channel} overflows: an ETC2 T or H block.");
                }

                base1[channel] = (value << 3) | (value >> 2);
                base2[channel] = (second << 3) | (second >> 2);
            }
        }
        else
        {
            for (var channel = 0; channel < 3; channel++)
            {
                var shift = 60 - (8 * channel);
                var first = (int)((word >> shift) & 15);
                var second = (int)((word >> (shift - 4)) & 15);
                base1[channel] = first * 17;
                base2[channel] = second * 17;
            }
        }

        int[] small = [2, 5, 9, 13, 18, 24, 33, 47];
        int[] large = [8, 17, 29, 42, 60, 80, 106, 183];
        var table1 = (int)((word >> 37) & 7);
        var table2 = (int)((word >> 34) & 7);
        var output = new int[48];
        for (var x = 0; x < 4; x++)
        {
            for (var y = 0; y < 4; y++)
            {
                var pixelNumber = (x * 4) + y;
                var lsb = (int)((word >> pixelNumber) & 1);
                var msb = (int)((word >> (16 + pixelNumber)) & 1);
                var second = flip == 0 ? x >= 2 : y >= 2;
                var table = second ? table2 : table1;
                var bases = second ? base2 : base1;
                var magnitude = lsb == 0 ? small[table] : large[table];
                var modifier = msb == 0 ? magnitude : -magnitude;
                for (var channel = 0; channel < 3; channel++)
                {
                    output[((y * 4) + x) * 3 + channel] = Math.Clamp(bases[channel] + modifier, 0, 255);
                }
            }
        }

        return output;
    }

    private static int[] DecodePlanar(ulong word)
    {
        int Bits(int high, int low) => (int)((word >> low) & ((1UL << (high - low + 1)) - 1));
        int[] origin = [Bits(62, 57), (Bits(56, 56) << 6) | Bits(54, 49), (Bits(48, 48) << 5) | (Bits(44, 43) << 3) | Bits(41, 39)];
        int[] right = [(Bits(38, 34) << 1) | Bits(32, 32), Bits(31, 25), Bits(24, 19)];
        int[] down = [Bits(18, 13), Bits(12, 6), Bits(5, 0)];
        static int Expand(int value, int channel) => channel == 1 ? (value << 1) | (value >> 6) : (value << 2) | (value >> 4);
        var output = new int[48];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                for (var channel = 0; channel < 3; channel++)
                {
                    var o = Expand(origin[channel], channel);
                    var h = Expand(right[channel], channel);
                    var v = Expand(down[channel], channel);
                    output[(((y * 4) + x) * 3) + channel] = Math.Clamp(((x * (h - o)) + (y * (v - o)) + (4 * o) + 2) >> 2, 0, 255);
                }
            }
        }

        return output;
    }

    /// <summary>Reference EAC alpha decoder (RGBA8_ETC2_EAC alpha half). Returns 16 row-major values.</summary>
    private static int[] DecodeAlpha(ReadOnlySpan<byte> data)
    {
        var word = BinaryPrimitives.ReadUInt64BigEndian(data);
        var baseValue = (int)(word >> 56);
        var multiplier = (int)((word >> 52) & 15);
        var table = (int)((word >> 48) & 15);
        var output = new int[16];
        for (var x = 0; x < 4; x++)
        {
            for (var y = 0; y < 4; y++)
            {
                var pixelNumber = (x * 4) + y;
                var index = (int)((word >> (45 - (3 * pixelNumber))) & 7);
                output[(y * 4) + x] = Math.Clamp(baseValue + WorldEtc2Encoder.AlphaModifiers[table, index] * multiplier, 0, 255);
            }
        }

        return output;
    }
}
