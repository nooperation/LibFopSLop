using System.Buffers.Binary;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Decoder for the static TGA textures embedded in avatar_lad layers. Color textures are 24/32-bit true
    /// color (RLE or raw); masks are 8-bit grayscale. RGBA rows are returned top-down.
    /// </summary>
    public sealed record SecondLifeTgaImage(int Width, int Height, byte[] Rgba, bool IsGrayscale)
    {
        public static SecondLifeTgaImage Parse(ReadOnlySpan<byte> data)
        {
            if (data.Length < 18)
            {
                throw new InvalidDataException("The TGA header is truncated.");
            }

            var idLength = data[0];
            var colorMapType = data[1];
            var imageType = data[2];
            var width = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
            var height = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
            var bitsPerPixel = data[16];
            var descriptor = data[17];
            var grayscale = imageType is 3 or 11;
            if (colorMapType != 0
                || imageType is not (2 or 3 or 10 or 11)
                || (grayscale == true && bitsPerPixel != 8)
                || (grayscale == false && bitsPerPixel is not (24 or 32))
                || width == 0
                || height == 0)
            {
                throw new InvalidDataException("The TGA is not a supported true-color or grayscale image.");
            }

            var bytesPerPixel = bitsPerPixel / 8;
            var pixelCount = checked(width * height);
            var source = new byte[checked(pixelCount * bytesPerPixel)];
            var offset = 18 + idLength;
            if (imageType is 2 or 3)
            {
                if (offset + source.Length > data.Length)
                {
                    throw new InvalidDataException("The TGA pixel data is truncated.");
                }

                data.Slice(offset, source.Length).CopyTo(source);
            }
            else
            {
                var written = 0;
                while (written < source.Length)
                {
                    if (offset >= data.Length)
                    {
                        throw new InvalidDataException("The TGA RLE data is truncated.");
                    }

                    var header = data[offset++];
                    var count = (header & 0x7F) + 1;
                    var byteCount = count * bytesPerPixel;
                    if ((header & 0x80) != 0)
                    {
                        if (offset + bytesPerPixel > data.Length || written + byteCount > source.Length)
                        {
                            throw new InvalidDataException("The TGA RLE run is invalid.");
                        }

                        var pixel = data.Slice(offset, bytesPerPixel);
                        for (var index = 0; index < count; index++)
                        {
                            pixel.CopyTo(source.AsSpan(written + index * bytesPerPixel, bytesPerPixel));
                        }

                        offset += bytesPerPixel;
                    }
                    else
                    {
                        if (offset + byteCount > data.Length || written + byteCount > source.Length)
                        {
                            throw new InvalidDataException("The TGA RLE literal is invalid.");
                        }

                        data.Slice(offset, byteCount).CopyTo(source.AsSpan(written, byteCount));
                        offset += byteCount;
                    }

                    written += byteCount;
                }
            }

            var topOrigin = (descriptor & 0x20) != 0;
            var rightOrigin = (descriptor & 0x10) != 0;
            var rgba = new byte[checked(pixelCount * 4)];
            for (var y = 0; y < height; y++)
            {
                var sourceY = topOrigin == true ? y : height - 1 - y;
                for (var x = 0; x < width; x++)
                {
                    var sourceX = rightOrigin == true ? width - 1 - x : x;
                    var sourceOffset = (sourceY * width + sourceX) * bytesPerPixel;
                    var destinationOffset = (y * width + x) * 4;
                    if (grayscale == true)
                    {
                        var value = source[sourceOffset];
                        rgba[destinationOffset] = value;
                        rgba[destinationOffset + 1] = value;
                        rgba[destinationOffset + 2] = value;
                        rgba[destinationOffset + 3] = 255;
                    }
                    else
                    {
                        rgba[destinationOffset] = source[sourceOffset + 2];
                        rgba[destinationOffset + 1] = source[sourceOffset + 1];
                        rgba[destinationOffset + 2] = source[sourceOffset];
                        rgba[destinationOffset + 3] = bytesPerPixel == 4 ? source[sourceOffset + 3] : (byte)255;
                    }
                }
            }

            return new SecondLifeTgaImage(width, height, rgba, grayscale);
        }

        /// <summary>
        /// Converts the image to a tint mask: opaque white RGB with the luminance (grayscale masks) or source
        /// alpha (true-color masks) in the alpha channel. Layer colors multiply the white RGB, so a mask layer
        /// paints its parameter color through the mask.
        /// </summary>
        public SecondLifeTgaImage ToMask()
        {
            if (IsGrayscale == false)
            {
                return this;
            }

            var rgba = new byte[Rgba.Length];
            for (var index = 0; index < Rgba.Length; index += 4)
            {
                rgba[index] = 255;
                rgba[index + 1] = 255;
                rgba[index + 2] = 255;
                rgba[index + 3] = Rgba[index];
            }

            return new SecondLifeTgaImage(Width, Height, rgba, IsGrayscale);
        }
    }
}
