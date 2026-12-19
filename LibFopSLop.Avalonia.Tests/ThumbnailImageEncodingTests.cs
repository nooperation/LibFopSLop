using LibFopSLop.Avalonia.Services;
using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ThumbnailImageEncodingTests
    {
        [Theory]
        [InlineData(64, 64, ThumbnailTextureFit.Direct)]
        [InlineData(256, 256, ThumbnailTextureFit.Direct)]
        [InlineData(512, 512, ThumbnailTextureFit.Rescale)]
        [InlineData(512, 256, ThumbnailTextureFit.Rejected)]
        [InlineData(32, 32, ThumbnailTextureFit.Rejected)]
        public void TexturesFollowAssignAndValidateAsset(int width, int height, ThumbnailTextureFit expected)
        {
            Assert.Equal(expected, ThumbnailImageEncoding.ClassifyTexture(width, height));
        }

        [Theory]
        [InlineData(300, 200, 256)]
        [InlineData(100, 64, 64)]
        [InlineData(120, 80, 128)]
        [InlineData(2000, 90, 256)]
        public void SquareSideIsTheBiasedPowerOfTwoOfTheLongestSide(int width, int height, int side)
        {
            Assert.Equal(side, ThumbnailImageEncoding.SquareSide(width, height));
        }

        [Fact]
        public void EncodeStretchesToASquareAndKeepsAlphaOnlyWhenPresent()
        {
            var opaque = Solid(300, 200, alpha: 255);
            var codestream = ThumbnailImageEncoding.Encode(opaque, 300, 200);
            Assert.True(Jpeg2000Decoder.TryReadInfo(codestream, out var info));
            Assert.Equal((256, 256, 3), (info.Width, info.Height, info.Components));
            var decoded = Jpeg2000Decoder.DecodeRgba(codestream);
            Assert.Equal(new byte[] { 200, 100, 50 }, decoded.Rgba[..3]);

            var translucent = ThumbnailImageEncoding.Encode(Solid(64, 64, alpha: 128), 64, 64);
            Assert.True(Jpeg2000Decoder.TryReadInfo(translucent, out var alphaInfo));
            Assert.Equal((64, 4), (alphaInfo.Width, alphaInfo.Components));

            Assert.Throws<InvalidOperationException>(() => ThumbnailImageEncoding.Encode(Solid(63, 200, 255), 63, 200));
        }

        [Fact]
        public void SnapshotPixelsAreFlippedToTopDownAndMadeOpaque()
        {
            // 64 x 64 bottom-up read-back: the first stored row is the bottom of the image.
            var bottomUp = Solid(64, 64, 0);
            bottomUp[0] = 1;
            bottomUp[(63 * 64) * 4] = 2;

            var topDown = ThumbnailImageEncoding.OpaqueTopDown(bottomUp, 64, 64);

            Assert.Equal((byte)2, topDown[0]);
            Assert.Equal((byte)1, topDown[(63 * 64) * 4]);
            Assert.All(Enumerable.Range(0, 64 * 64), pixel => Assert.Equal((byte)255, topDown[pixel * 4 + 3]));
            Assert.True(Jpeg2000Decoder.TryReadInfo(ThumbnailImageEncoding.Encode(topDown, 64, 64), out var info));
            Assert.Equal((64, 3), (info.Width, info.Components));
        }

        private static byte[] Solid(int width, int height, byte alpha)
        {
            var rgba = new byte[width * height * 4];
            for (var i = 0; i < rgba.Length; i += 4)
            {
                rgba[i] = 200;
                rgba[i + 1] = 100;
                rgba[i + 2] = 50;
                rgba[i + 3] = alpha;
            }

            return rgba;
        }
    }
}
