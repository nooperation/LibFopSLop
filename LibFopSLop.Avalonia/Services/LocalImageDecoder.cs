using System.Buffers.Binary;
using System.Runtime.InteropServices;
using LibFopSLop.Jpeg2000;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Decodes image files from disk for local textures (LLLocalBitmap::decodeBitmap, lllocalbitmaps.cpp:311): PNG, JPEG
    /// and BMP through Skia, TGA (24/32-bit truecolor or 8-bit grey, raw or RLE) through a small reader, and J2C/JP2
    /// through the OpenJPEG port. Every result is scaled to power-of-two sides with the official rounding-down bias
    /// (LLImageRaw::biasedScaleToPowerOfTwo with MAX_IMAGE_SIZE_DEFAULT 2048), as the GL texture path expects.
    /// </summary>
    public static class LocalImageDecoder
    {
        /// <summary>LLViewerFetchedTexture::MAX_IMAGE_SIZE_DEFAULT.</summary>
        public const int MaximumImageSize = 2048;

        /// <summary>LLLocalBitmapMgr::checkTextureDimensions: four times max_texture_dimension_X/Y (2048).</summary>
        public const int MaximumSourceDimension = 8192;

        private const int MinimumImageSize = 4;

        /// <summary>The extensions the official local-bitmap filter accepts (LLFilePicker FFLOAD_IMAGE).</summary>
        public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".tga", ".j2c", ".j2k", ".jp2"];

        public static bool IsSupportedExtension(string path) =>
            Array.IndexOf(Extensions, Path.GetExtension(path).ToLowerInvariant()) >= 0;

        /// <summary>LLImageRaw::biasedDimToPowerOfTwo (llimage.cpp:1131): rounds down unless the size is over 1.75x the lower power.</summary>
        public static int BiasedDimToPowerOfTwo(int current, int maximum)
        {
            var larger = maximum;
            var smaller = maximum;
            while (smaller > current && smaller > MinimumImageSize)
            {
                larger = smaller;
                smaller >>= 1;
            }

            return current / (float)smaller > 1.75f ? larger : smaller;
        }

        /// <summary>Reads an image's dimensions without decoding pixels (LLImageDimensionsInfo).</summary>
        public static bool TryReadDimensions(byte[] bytes, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (IsJpeg2000(bytes))
            {
                if (Jpeg2000Decoder.TryReadInfo(bytes, out var info))
                {
                    (width, height) = (info.Width, info.Height);
                    return true;
                }

                return false;
            }

            using (var data = SKData.CreateCopy(bytes))
            using (var codec = SKCodec.Create(data))
            {
                if (codec is not null)
                {
                    (width, height) = (codec.Info.Width, codec.Info.Height);
                    return width > 0 && height > 0;
                }
            }

            if (TryReadTgaHeader(bytes, out var header))
            {
                (width, height) = (header.Width, header.Height);
                return true;
            }

            return false;
        }

        /// <summary>Decodes and scales to power-of-two sides; null when the bytes are not an image this reader handles.</summary>
        public static TextureImageService.DecodedTexture? Decode(byte[] bytes)
        {
            if (DecodeOriginal(bytes) is not var (width, height, rgba))
            {
                return null;
            }

            var targetWidth = BiasedDimToPowerOfTwo(width, MaximumImageSize);
            var targetHeight = BiasedDimToPowerOfTwo(height, MaximumImageSize);
            if (targetWidth != width || targetHeight != height)
            {
                rgba = Scale(rgba, width, height, targetWidth, targetHeight);
                (width, height) = (targetWidth, targetHeight);
            }

            return new TextureImageService.DecodedTexture(width, height, rgba, HasAlpha(rgba));
        }

        /// <summary>Decodes to RGBA at the file's own size; null when the bytes are not an image this reader handles.</summary>
        public static (int Width, int Height, byte[] Rgba)? DecodeOriginal(byte[] bytes)
        {
            if (bytes.Length == 0)
            {
                return null;
            }

            if (IsJpeg2000(bytes))
            {
                var image = Jpeg2000Decoder.DecodeRgba(bytes);
                return (image.Width, image.Height, image.Rgba);
            }

            return DecodeWithSkia(bytes) ?? DecodeTga(bytes);
        }

        internal static bool IsJpeg2000(ReadOnlySpan<byte> bytes) =>
            (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0x4F && bytes[2] == 0xFF && bytes[3] == 0x51)
            || (bytes.Length >= 12 && BinaryPrimitives.ReadUInt32BigEndian(bytes) == 12 && BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]) == 0x6A502020);

        private static (int Width, int Height, byte[] Rgba)? DecodeWithSkia(byte[] bytes)
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec is null)
            {
                return null;
            }

            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            if (info.Width <= 0 || info.Height <= 0 || info.Width > MaximumSourceDimension || info.Height > MaximumSourceDimension)
            {
                return null;
            }

            var rgba = new byte[checked(info.Width * info.Height * 4)];
            var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try
            {
                var result = codec.GetPixels(info, handle.AddrOfPinnedObject());
                return result is SKCodecResult.Success or SKCodecResult.IncompleteInput ? (info.Width, info.Height, rgba) : null;
            }
            finally
            {
                handle.Free();
            }
        }

        /// <summary>Resamples unpremultiplied RGBA with Skia's Mitchell filter.</summary>
        internal static byte[] Scale(byte[] rgba, int width, int height, int targetWidth, int targetHeight)
        {
            var sourceInfo = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var targetInfo = new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var output = new byte[checked(targetWidth * targetHeight * 4)];
            var sourceHandle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            var targetHandle = GCHandle.Alloc(output, GCHandleType.Pinned);
            try
            {
                using var source = new SKPixmap(sourceInfo, sourceHandle.AddrOfPinnedObject());
                using var target = new SKPixmap(targetInfo, targetHandle.AddrOfPinnedObject());
                source.ScalePixels(target, new SKSamplingOptions(SKCubicResampler.Mitchell));
            }
            finally
            {
                sourceHandle.Free();
                targetHandle.Free();
            }

            return output;
        }

        internal static bool HasAlpha(byte[] rgba)
        {
            for (var index = 3; index < rgba.Length; index += 4)
            {
                if (rgba[index] != 255)
                {
                    return true;
                }
            }

            return false;
        }

        private readonly record struct TgaHeader(int ImageType, int Width, int Height, int Bits, bool TopDown, int DataOffset);

        private static bool TryReadTgaHeader(ReadOnlySpan<byte> bytes, out TgaHeader header)
        {
            header = default;
            if (bytes.Length < 18)
            {
                return false;
            }

            var imageType = bytes[2];
            var bits = bytes[16];
            var colorMapType = bytes[1];
            var width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[12..]);
            var height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[14..]);
            var truecolor = imageType is 2 or 10 && bits is 24 or 32;
            var grey = imageType is 3 or 11 && bits == 8;
            if ((truecolor || grey) == false || width == 0 || height == 0 || width > MaximumSourceDimension || height > MaximumSourceDimension)
            {
                return false;
            }

            var colorMapBytes = colorMapType == 1 ? BinaryPrimitives.ReadUInt16LittleEndian(bytes[5..]) * ((bytes[7] + 7) / 8) : 0;
            header = new TgaHeader(imageType, width, height, bits, (bytes[17] & 0x20) != 0, 18 + bytes[0] + colorMapBytes);
            return header.DataOffset < bytes.Length;
        }

        /// <summary>TGA types 2/10 (BGR/BGRA) and 3/11 (grey), raw or RLE, either row order.</summary>
        internal static (int Width, int Height, byte[] Rgba)? DecodeTga(ReadOnlySpan<byte> bytes)
        {
            if (TryReadTgaHeader(bytes, out var header) == false)
            {
                return null;
            }

            var bytesPerPixel = header.Bits / 8;
            var pixelCount = header.Width * header.Height;
            var rgba = new byte[checked(pixelCount * 4)];
            var rle = header.ImageType >= 9;
            var offset = header.DataOffset;
            var pixel = 0;
            while (pixel < pixelCount)
            {
                var run = 1;
                var repeat = false;
                if (rle)
                {
                    if (offset >= bytes.Length)
                    {
                        return null;
                    }

                    var packet = bytes[offset++];
                    run = (packet & 0x7F) + 1;
                    repeat = (packet & 0x80) != 0;
                }

                for (var i = 0; i < run && pixel < pixelCount; i++, pixel++)
                {
                    if (offset + bytesPerPixel > bytes.Length)
                    {
                        return null;
                    }

                    var row = pixel / header.Width;
                    var column = pixel - (row * header.Width);
                    var targetRow = header.TopDown ? row : header.Height - 1 - row;
                    var target = ((targetRow * header.Width) + column) * 4;
                    if (bytesPerPixel == 1)
                    {
                        rgba[target] = rgba[target + 1] = rgba[target + 2] = bytes[offset];
                        rgba[target + 3] = 255;
                    }
                    else
                    {
                        rgba[target] = bytes[offset + 2];
                        rgba[target + 1] = bytes[offset + 1];
                        rgba[target + 2] = bytes[offset];
                        rgba[target + 3] = bytesPerPixel == 4 ? bytes[offset + 3] : (byte)255;
                    }

                    if (repeat == false || i == run - 1)
                    {
                        offset += bytesPerPixel;
                    }
                }
            }

            return (header.Width, header.Height, rgba);
        }
    }
}
