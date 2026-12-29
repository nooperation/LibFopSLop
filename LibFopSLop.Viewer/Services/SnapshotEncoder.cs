using System.Buffers.Binary;
using LibFopSLop.Avalonia.Controls;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Snapshot file formats (SnapshotFormat: 0 PNG, 1 JPEG, 2 BMP; llfloatersnapshot.cpp).</summary>
    public enum SnapshotFormat
    {
        Png = 0,
        Jpeg = 1,
        Bmp = 2,
    }

    /// <summary>
    /// Encodes a viewport snapshot (RGBA, bottom-up, as glReadPixels returns it) to an image file. Snapshots are
    /// opaque like the official ones: the scene's alpha channel holds render masks, so it is forced to 255.
    /// </summary>
    public static class SnapshotEncoder
    {
        public static string Extension(SnapshotFormat format) => format switch
        {
            SnapshotFormat.Jpeg => ".jpg",
            SnapshotFormat.Bmp => ".bmp",
            _ => ".png",
        };

        public static byte[] Encode(WorldViewportCapture capture, SnapshotFormat format, int jpegQuality = 90)
        {
            ArgumentNullException.ThrowIfNull(capture);
            return format == SnapshotFormat.Bmp
                ? EncodeBmp(capture)
                : EncodeWithSkia(capture, format == SnapshotFormat.Jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, Math.Clamp(jpegQuality, 1, 100));
        }

        private static byte[] EncodeWithSkia(WorldViewportCapture capture, SKEncodedImageFormat format, int quality)
        {
            var topDown = ToTopDown(capture);
            var info = new SKImageInfo(capture.Width, capture.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using var image = SKImage.FromPixelCopy(info, topDown, capture.Width * 4);
            using var data = image.Encode(format, quality);
            return data.ToArray();
        }

        /// <summary>The pixels from the top row down, opaque.</summary>
        internal static byte[] ToTopDown(WorldViewportCapture capture)
        {
            var height = capture.Height;
            var source = capture.RgbaPixelsBottomUp;
            var stride = capture.Width * 4;
            var topDown = GC.AllocateUninitializedArray<byte>(stride * height);
            for (var row = 0; row < height; row++)
            {
                // glReadPixels rows run bottom-up; image files run top-down.
                var targetRow = topDown.AsSpan(row * stride, stride);
                source.AsSpan((height - 1 - row) * stride, stride).CopyTo(targetRow);
                for (var alpha = 3; alpha < stride; alpha += 4)
                {
                    targetRow[alpha] = 255;
                }
            }

            return topDown;
        }

        /// <summary>24-bit BI_RGB bitmap: rows are stored bottom-up, the same order glReadPixels returns.</summary>
        private static byte[] EncodeBmp(WorldViewportCapture capture)
        {
            var width = capture.Width;
            var height = capture.Height;
            var rowBytes = ((width * 3) + 3) & ~3;
            const int headerBytes = 14 + 40;
            var output = new byte[headerBytes + (rowBytes * height)];
            var span = output.AsSpan();
            span[0] = (byte)'B';
            span[1] = (byte)'M';
            BinaryPrimitives.WriteInt32LittleEndian(span[2..], output.Length);
            BinaryPrimitives.WriteInt32LittleEndian(span[10..], headerBytes);
            BinaryPrimitives.WriteInt32LittleEndian(span[14..], 40);
            BinaryPrimitives.WriteInt32LittleEndian(span[18..], width);
            BinaryPrimitives.WriteInt32LittleEndian(span[22..], height);
            BinaryPrimitives.WriteInt16LittleEndian(span[26..], 1);
            BinaryPrimitives.WriteInt16LittleEndian(span[28..], 24);
            BinaryPrimitives.WriteInt32LittleEndian(span[34..], rowBytes * height);
            var source = capture.RgbaPixelsBottomUp;
            for (var row = 0; row < height; row++)
            {
                var sourceOffset = row * width * 4;
                var targetOffset = headerBytes + (row * rowBytes);
                for (var x = 0; x < width; x++)
                {
                    output[targetOffset + (x * 3)] = source[sourceOffset + (x * 4) + 2];
                    output[targetOffset + (x * 3) + 1] = source[sourceOffset + (x * 4) + 1];
                    output[targetOffset + (x * 3) + 2] = source[sourceOffset + (x * 4)];
                }
            }

            return output;
        }
    }
}
