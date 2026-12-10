using System.Buffers.Binary;

namespace LibFopSLop.Protocol
{
    /// <summary>Reads encoded JPEG 2000 image dimensions without decoding pixels.</summary>
    public static class Jpeg2000Image
    {
        private const int MaximumScanLength = 64 * 1024;
        private static readonly byte[] HeaderMarker = [0x69, 0x68, 0x64, 0x72];
        private static readonly byte[] SizeMarker = [0xFF, 0x51];

        public static bool TryReadDimensions(ReadOnlySpan<byte> data, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (data.Length < 12)
            {
                return false;
            }

            var scanLimit = Math.Min(data.Length, MaximumScanLength);
            for (var index = 0; index + 12 <= scanLimit; index++)
            {
                if (data[index] != HeaderMarker[0] || data[(index + 1)..].StartsWith(HeaderMarker.AsSpan(1)) == false)
                {
                    continue;
                }

                var boxHeight = BinaryPrimitives.ReadUInt32BigEndian(data[(index + 4)..]);
                var boxWidth = BinaryPrimitives.ReadUInt32BigEndian(data[(index + 8)..]);
                if (boxWidth is 0 or > int.MaxValue || boxHeight is 0 or > int.MaxValue)
                {
                    return false;
                }

                width = (int)boxWidth;
                height = (int)boxHeight;
                return true;
            }

            for (var index = 0; index + 42 <= scanLimit; index++)
            {
                if (data[index] != SizeMarker[0] || data[index + 1] != SizeMarker[1])
                {
                    continue;
                }

                // The size segment is Lsiz, Rsiz, then image and tile origin/extent fields.
                var size = data[(index + 2)..];
                var xSize = BinaryPrimitives.ReadUInt32BigEndian(size[4..]);
                var ySize = BinaryPrimitives.ReadUInt32BigEndian(size[8..]);
                var xOrigin = BinaryPrimitives.ReadUInt32BigEndian(size[12..]);
                var yOrigin = BinaryPrimitives.ReadUInt32BigEndian(size[16..]);
                if (xSize <= xOrigin || ySize <= yOrigin || xSize - xOrigin > int.MaxValue || ySize - yOrigin > int.MaxValue)
                {
                    return false;
                }

                width = (int)(xSize - xOrigin);
                height = (int)(ySize - yOrigin);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Reads dimensions plus the codestream's decomposition-level count. CoreJ2K's decoder takes that
        /// count as its full-resolution level, so subtracting from it selects a reduced-resolution decode.
        /// </summary>
        public static bool TryReadCodestreamInfo(
            ReadOnlySpan<byte> data,
            out int width,
            out int height,
            out int decompositionLevels)
        {
            decompositionLevels = 0;
            if (TryReadDimensions(data, out width, out height) == false)
            {
                return false;
            }

            var scanLimit = Math.Min(data.Length, MaximumScanLength);
            for (var index = 0; index + 10 <= scanLimit; index++)
            {
                if (data[index] != 0xFF)
                {
                    continue;
                }

                // Tile-part data starts at SOT; no COD in this codestream header after it.
                if (data[index + 1] == 0x90)
                {
                    break;
                }

                if (data[index + 1] != 0x52)
                {
                    continue;
                }

                // COD: marker, Lcod, Scod, progression, layers (2), MCT, decomposition levels.
                decompositionLevels = data[index + 9];
                if (decompositionLevels <= 32)
                {
                    return true;
                }

                decompositionLevels = 0;
            }

            return true;
        }
    }
}
