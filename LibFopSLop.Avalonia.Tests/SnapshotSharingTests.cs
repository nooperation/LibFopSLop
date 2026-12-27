using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SnapshotSharingTests
    {
        [Theory]
        [InlineData("someone@example.com", true)]
        [InlineData(" a.b+c@mail.example.org , d_e@example.net", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("someone", false)]
        [InlineData("someone@example", false)]
        [InlineData("a@example.com; b@example.com", false)]
        [InlineData("a@example.com,", false)]
        public void OnlyAddressesAreRecipients(string? text, bool expected)
        {
            Assert.Equal(expected, SnapshotSharing.AreRecipients(text));
        }

        [Theory]
        [InlineData(1920, 1080, 512, 512, 420, 0, 1080, 1080)]
        [InlineData(1000, 1000, 1024, 512, 0, 250, 1000, 500)]
        [InlineData(2048, 1024, 1024, 512, 0, 0, 2048, 1024)]
        public void TheMiddleIsKept(int width, int height, int targetWidth, int targetHeight, int x, int y, int partWidth, int partHeight)
        {
            Assert.Equal((x, y, partWidth, partHeight), SnapshotSharing.MiddlePart(width, height, targetWidth, targetHeight));
        }

        [Fact]
        public void TheFirstSizeFollowsThePicture()
        {
            Assert.Equal((1024, 512), SnapshotSharing.TextureSize(0, 1920, 1080));
            Assert.Equal((2048, 1024), SnapshotSharing.TextureSize(6, 1920, 1080));
        }

        [Fact]
        public void NamesFitAndHideAHiddenPlace()
        {
            Assert.Equal(63, SnapshotSharing.TextureName(new SnapshotPlace(new string('x', 200), "x", 1, 2, 3)).Length);
            var hidden = new SnapshotPlace(string.Empty, string.Empty, 0, 0, 0);
            Assert.Equal("Snapshot", SnapshotSharing.TextureName(hidden));
            Assert.Equal("Taken by Me", SnapshotSharing.TextureDescription(hidden, "Me"));
        }

        [Fact]
        public void ATextureIsUprightAndCut()
        {
            // 128 × 64 from the bottom row up: left half red below and blue above, right half green
            var pixels = new byte[128 * 64 * 4];
            for (var index = 0; index < 128 * 64; index++)
            {
                pixels[(index * 4) + (index % 128 >= 64 ? 1 : index < 128 * 32 ? 0 : 2)] = 255;
            }

            var capture = new WorldViewportCapture(128, 64, pixels);
            var whole = Jpeg2000Decoder.DecodeRgba(SnapshotSharing.ToTexture(capture, 128, 64, cut: false));
            Assert.Equal((0, 0, 255), (whole.Rgba[0], whole.Rgba[1], whole.Rgba[2]));
            var cut = Jpeg2000Decoder.DecodeRgba(SnapshotSharing.ToTexture(capture, 64, 64, cut: true));
            Assert.Equal((64, 64), (cut.Width, cut.Height));
            Assert.Equal(255, cut.Rgba[(40 * 4) + 1]);
            Assert.Equal(255, cut.Rgba[(20 * 4) + 2]);
        }

        [Fact]
        public void LargeDetailedTexturesAreMadeSmallerAndNormalMapsAreNot()
        {
            var random = new Random(4);
            var pixels = new byte[256 * 256 * 4];
            random.NextBytes(pixels);
            var small = BulkUploadPlanner.EncodeTexture(pixels, 256, 256, withAlpha: true);
            Assert.InRange(small.Length, 20000, (256 * 256 * 4 / 8) + 300);
            var exact = BulkUploadPlanner.EncodeTexture(pixels, 256, 256, withAlpha: true, exact: true);
            Assert.Equal(pixels, Jpeg2000Decoder.DecodeRgba(exact).Rgba.AsSpan(0, pixels.Length).ToArray());
            var sculpt = BulkUploadPlanner.EncodeTexture(pixels, 128, 128, withAlpha: true);
            Assert.Equal(pixels.AsSpan(0, 128 * 128 * 4).ToArray(), Jpeg2000Decoder.DecodeRgba(sculpt).Rgba.AsSpan(0, 128 * 128 * 4).ToArray());
        }
    }
}
