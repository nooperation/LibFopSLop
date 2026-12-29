using System.Buffers.Binary;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Minimal reader for the one-component TGA masks used by avatar_lad layer parameters. The viewer only
    /// accepts monochrome RLE images for alpha processing (llimagetga.cpp:1053-1130); uncompressed grayscale
    /// is also accepted here because a few static files use it.
    /// </summary>
    public sealed record SecondLifeTgaAlpha(int Width, int Height, byte[] Alpha)
    {
        public static SecondLifeTgaAlpha Parse(ReadOnlySpan<byte> data)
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
            if (colorMapType != 0 || imageType is not (3 or 11) || bitsPerPixel != 8 || width == 0 || height == 0)
            {
                throw new InvalidDataException("The TGA is not an 8-bit monochrome image.");
            }

            var offset = 18 + idLength;
            var pixels = new byte[checked(width * height)];
            if (imageType == 3)
            {
                if (offset + pixels.Length > data.Length)
                {
                    throw new InvalidDataException("The TGA pixel data is truncated.");
                }

                data.Slice(offset, pixels.Length).CopyTo(pixels);
            }
            else
            {
                var written = 0;
                while (written < pixels.Length)
                {
                    if (offset >= data.Length)
                    {
                        throw new InvalidDataException("The TGA RLE data is truncated.");
                    }

                    var header = data[offset++];
                    var count = (header & 0x7F) + 1;
                    if ((header & 0x80) != 0)
                    {
                        if (offset >= data.Length || written + count > pixels.Length)
                        {
                            throw new InvalidDataException("The TGA RLE run is invalid.");
                        }

                        var value = data[offset++];
                        pixels.AsSpan(written, count).Fill(value);
                    }
                    else
                    {
                        if (offset + count > data.Length || written + count > pixels.Length)
                        {
                            throw new InvalidDataException("The TGA RLE literal is invalid.");
                        }

                        data.Slice(offset, count).CopyTo(pixels.AsSpan(written, count));
                        offset += count;
                    }

                    written += count;
                }
            }

            var topOrigin = (descriptor & 0x20) != 0;
            if (topOrigin == false)
            {
                for (var row = 0; row < height / 2; row++)
                {
                    var first = row * width;
                    var last = (height - 1 - row) * width;
                    for (var column = 0; column < width; column++)
                    {
                        (pixels[first + column], pixels[last + column]) = (pixels[last + column], pixels[first + column]);
                    }
                }
            }

            return new SecondLifeTgaAlpha(width, height, pixels);
        }
    }
}
