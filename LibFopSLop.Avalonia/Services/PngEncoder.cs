using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Minimal RGBA PNG writer used by the optional diagnostics screenshot endpoint.</summary>
    internal static class PngEncoder
    {
        private static readonly byte[] s_signature = [137, 80, 78, 71, 13, 10, 26, 10];
        private static readonly uint[] s_crcTable = CreateCrcTable();

        public static byte[] EncodeRgbaBottomUp(int width, int height, ReadOnlySpan<byte> pixels)
        {
            return EncodeRgba(width, height, pixels, bottomUp: true);
        }

        public static byte[] EncodeRgbaTopDown(int width, int height, ReadOnlySpan<byte> pixels)
        {
            return EncodeRgba(width, height, pixels, bottomUp: false);
        }

        private static byte[] EncodeRgba(int width, int height, ReadOnlySpan<byte> pixels, bool bottomUp)
        {
            if (width <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width));
            }
            if (height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(height));
            }

            var rowBytes = checked(width * 4);
            if (pixels.Length < checked(rowBytes * height))
            {
                throw new ArgumentException("The pixel buffer is smaller than the image dimensions.", nameof(pixels));
            }

            using var output = new MemoryStream();
            output.Write(s_signature);

            Span<byte> header = stackalloc byte[13];
            BinaryPrimitives.WriteInt32BigEndian(header, width);
            BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
            header[8] = 8;
            header[9] = 6;
            header[10] = 0;
            header[11] = 0;
            header[12] = 0;
            WriteChunk(output, "IHDR", header);

            var scanlines = new byte[checked((rowBytes + 1) * height)];
            for (var row = 0; row < height; row++)
            {
                var destinationOffset = row * (rowBytes + 1);
                scanlines[destinationOffset] = 0;
                var sourceRow = bottomUp == true ? height - 1 - row : row;
                pixels.Slice(sourceRow * rowBytes, rowBytes).CopyTo(scanlines.AsSpan(destinationOffset + 1, rowBytes));
            }

            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(scanlines);
            }

            WriteChunk(output, "IDAT", compressed.ToArray());
            WriteChunk(output, "IEND", ReadOnlySpan<byte>.Empty);
            return output.ToArray();
        }

        private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> data)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
            output.Write(buffer);
            var typeBytes = Encoding.ASCII.GetBytes(type);
            output.Write(typeBytes);
            output.Write(data);
            var crc = Crc32(typeBytes, data);
            BinaryPrimitives.WriteUInt32BigEndian(buffer, crc);
            output.Write(buffer);
        }

        private static uint Crc32(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
        {
            var crc = uint.MaxValue;
            foreach (var value in first)
            {
                crc = s_crcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
            }
            foreach (var value in second)
            {
                crc = s_crcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
            }

            return ~crc;
        }

        private static uint[] CreateCrcTable()
        {
            var table = new uint[256];
            for (uint index = 0; index < table.Length; index++)
            {
                var value = index;
                for (var bit = 0; bit < 8; bit++)
                {
                    value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
                }

                table[index] = value;
            }

            return table;
        }
    }
}
