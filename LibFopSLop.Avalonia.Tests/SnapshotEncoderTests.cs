using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SnapshotEncoderTests
    {
        // 2x2 bottom-up RGBA: bottom row red, green; top row blue, white. Alpha 0 everywhere (render masks).
        private static WorldViewportCapture Capture() => new(2, 2,
        [
            255, 0, 0, 0, 0, 255, 0, 0,
            0, 0, 255, 0, 255, 255, 255, 0,
        ]);

        [Fact]
        public void PngIsTopDownAndOpaque()
        {
            using var bitmap = SKBitmap.Decode(SnapshotEncoder.Encode(Capture(), SnapshotFormat.Png));
            Assert.Equal(2, bitmap.Width);
            Assert.Equal(new SKColor(0, 0, 255, 255), bitmap.GetPixel(0, 0));
            Assert.Equal(new SKColor(255, 255, 255, 255), bitmap.GetPixel(1, 0));
            Assert.Equal(new SKColor(255, 0, 0, 255), bitmap.GetPixel(0, 1));
            Assert.Equal(new SKColor(0, 255, 0, 255), bitmap.GetPixel(1, 1));
        }

        [Fact]
        public void JpegDecodes()
        {
            var bytes = SnapshotEncoder.Encode(Capture(), SnapshotFormat.Jpeg, 100);
            Assert.Equal(0xFF, bytes[0]);
            Assert.Equal(0xD8, bytes[1]);
            using var bitmap = SKBitmap.Decode(bytes);
            Assert.Equal(2, bitmap.Height);
        }

        [Fact]
        public void BmpIsBottomUpBgrWithPaddedRows()
        {
            var bytes = SnapshotEncoder.Encode(Capture(), SnapshotFormat.Bmp);
            Assert.Equal((byte)'B', bytes[0]);
            Assert.Equal(54 + (8 * 2), bytes.Length);
            Assert.Equal(2, BitConverter.ToInt32(bytes, 22));
            // First stored row is the bottom row: red then green, as BGR.
            Assert.Equal(new byte[] { 0, 0, 255, 0, 255, 0 }, bytes[54..60]);
            Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 255 }, bytes[62..68]);
            using var bitmap = SKBitmap.Decode(bytes);
            Assert.Equal(new SKColor(255, 0, 0, 255), bitmap.GetPixel(0, 1));
        }
    }
}
