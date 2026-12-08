using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimTerrainPatch(byte LayerType, int PatchX, int PatchY, int Size, float[] Heights);

    public static partial class SimMessages
    {
        private const uint EndOfPatches = 97;
        private const byte WindLayer = 0x37;

        private static readonly (int X, int Y)[] s_terrainZigzag16 = BuildZigzag(16);
        private static readonly (int X, int Y)[] s_terrainZigzag32 = BuildZigzag(32);
        private static readonly float[,] s_terrainCosine16 = BuildCosineTable(16);
        private static readonly float[,] s_terrainCosine32 = BuildCosineTable(32);

        public static bool TryReadTerrainPatches(ReadOnlySpan<byte> body, out SimTerrainPatch[] patches)
        {
            patches = [];
            if (body.Length < 3)
            {
                return false;
            }

            var layerType = body[0];
            var dataLength = BinaryPrimitives.ReadUInt16LittleEndian(body[1..]);
            if (dataLength != body.Length - 3)
            {
                return false;
            }

            var reader = new TerrainBitReader(body[3..]);
            if (reader.TryReadUInt16LittleEndian(out var stride) == false
                || reader.TryReadBits(8, out var patchSizeValue) == false
                || reader.TryReadBits(8, out var groupLayerType) == false)
            {
                return false;
            }

            var patchSize = checked((int)patchSizeValue);
            if (patchSize is not (16 or 32) || stride < patchSize || groupLayerType != layerType)
            {
                return false;
            }

            var decoded = new List<SimTerrainPatch>();
            while (reader.TryReadBits(8, out var quantValue) == true)
            {
                if (quantValue == EndOfPatches)
                {
                    patches = decoded.ToArray();
                    return true;
                }

                if (TryReadPatchBody(ref reader, layerType, patchSize, (byte)quantValue, out var patch) == false)
                {
                    return false;
                }

                decoded.Add(patch);
            }

            return false;
        }

        /// <summary>
        /// Decodes a LayerData wind layer ('7') the way LLWind::decompress does: the group header is followed by
        /// exactly two 16x16 patches, the X velocity component and then the Y component, each in m/s before the
        /// viewer's WIND_SCALE_HACK factor.
        /// </summary>
        public static bool TryReadWindLayer(ReadOnlySpan<byte> body, out float[] velocityX, out float[] velocityY)
        {
            velocityX = [];
            velocityY = [];
            if (body.Length < 3 || body[0] != WindLayer)
            {
                return false;
            }

            var dataLength = BinaryPrimitives.ReadUInt16LittleEndian(body[1..]);
            if (dataLength != body.Length - 3)
            {
                return false;
            }

            var reader = new TerrainBitReader(body[3..]);
            if (reader.TryReadUInt16LittleEndian(out _) == false
                || reader.TryReadBits(8, out var patchSizeValue) == false
                || reader.TryReadBits(8, out _) == false
                || patchSizeValue != 16)
            {
                return false;
            }

            if (reader.TryReadBits(8, out var quantX) == false
                || quantX == EndOfPatches
                || TryReadPatchBody(ref reader, WindLayer, 16, (byte)quantX, out var patchX) == false
                || reader.TryReadBits(8, out var quantY) == false
                || quantY == EndOfPatches
                || TryReadPatchBody(ref reader, WindLayer, 16, (byte)quantY, out var patchY) == false)
            {
                return false;
            }

            velocityX = patchX.Heights;
            velocityY = patchY.Heights;
            return true;
        }

        private static bool TryReadPatchBody(ref TerrainBitReader reader, byte layerType, int patchSize, byte quantValue, out SimTerrainPatch patch)
        {
            patch = null!;
            if (reader.TryReadSingleLittleEndian(out var dcOffset) == false
                || reader.TryReadUInt16LittleEndian(out var rangeValue) == false
                // LLBitPack writes a 10-bit field as two little-endian byte chunks: 8 bits into
                // the low byte and the remaining 2 bits into the high bits. A contiguous 10-bit
                // big-endian read reorders 10-bit patch IDs and corrupts every patch coordinate.
                || reader.TryReadBits(8, out var patchIdLow) == false
                || reader.TryReadBits(2, out var patchIdHigh) == false)
            {
                return false;
            }

            var patchIdValue = patchIdLow | (patchIdHigh << 8);

            var coefficients = new int[patchSize * patchSize];
            var magnitudeBits = checked((int)(quantValue & 0x0F) + 2);
            for (var index = 0; index < coefficients.Length; index++)
            {
                if (reader.TryReadBits(1, out var present) == false)
                {
                    return false;
                }
                if (present == 0)
                {
                    continue;
                }

                if (reader.TryReadBits(1, out var hasValue) == false)
                {
                    return false;
                }
                if (hasValue == 0)
                {
                    break;
                }

                if (reader.TryReadBits(1, out var negative) == false
                    || reader.TryReadPackedLittleEndian(magnitudeBits, out var magnitude) == false)
                {
                    return false;
                }

                coefficients[index] = negative == 0 ? checked((int)magnitude) : -checked((int)magnitude);
            }

            var patchId = checked((int)patchIdValue);
            var heights = DecompressTerrainPatch(coefficients, patchSize, (byte)quantValue, dcOffset, rangeValue);
            patch = new SimTerrainPatch(
                layerType,
                patchId >> 5,
                patchId & 0x1F,
                patchSize,
                heights);
            return true;
        }

        private static float[] DecompressTerrainPatch(int[] coefficients, int size, byte quantWordBits, float dcOffset, ushort range)
        {
            var block = new float[size * size];
            var zigzag = size == 16 ? s_terrainZigzag16 : s_terrainZigzag32;
            var cosine = size == 16 ? s_terrainCosine16 : s_terrainCosine32;
            for (var index = 0; index < coefficients.Length; index++)
            {
                var (x, y) = zigzag[index];
                block[y * size + x] = coefficients[index] * (1 + 2 * (x + y));
            }

            var temporary = new float[size * size];
            var factor = 2f / size;
            var inverseSqrtTwo = 1f / MathF.Sqrt(2f);
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var sum = 0f;
                    for (var frequency = 0; frequency < size; frequency++)
                    {
                        var alpha = frequency == 0 ? inverseSqrtTwo : 1f;
                        sum += alpha * block[y * size + frequency] * cosine[x, frequency];
                    }

                    // The viewer's decompressor applies the 2/size normalization on the second
                    // IDCT pass only; applying it to both passes scales every coefficient down by
                    // another 2/size and flattens the terrain.
                    temporary[y * size + x] = sum;
                }
            }

            var transformed = new float[size * size];
            for (var x = 0; x < size; x++)
            {
                for (var y = 0; y < size; y++)
                {
                    var sum = 0f;
                    for (var frequency = 0; frequency < size; frequency++)
                    {
                        var alpha = frequency == 0 ? inverseSqrtTwo : 1f;
                        sum += alpha * temporary[frequency * size + x] * cosine[y, frequency];
                    }

                    transformed[y * size + x] = factor * sum;
                }
            }

            var prequant = (quantWordBits >> 4) + 2;
            var quantize = 1 << prequant;
            var multiplier = range / (float)quantize;
            var addValue = multiplier * (1 << (prequant - 1)) + dcOffset;
            for (var index = 0; index < transformed.Length; index++)
            {
                transformed[index] = transformed[index] * multiplier + addValue;
            }

            return transformed;
        }

        private static float[,] BuildCosineTable(int size)
        {
            var cosine = new float[size, size];
            for (var sample = 0; sample < size; sample++)
            {
                for (var frequency = 0; frequency < size; frequency++)
                {
                    cosine[sample, frequency] = MathF.Cos((2 * sample + 1) * frequency * MathF.PI / (2 * size));
                }
            }

            return cosine;
        }

        private static (int X, int Y)[] BuildZigzag(int size)
        {
            var result = new (int X, int Y)[size * size];
            var index = 0;
            for (var diagonal = 0; diagonal <= 2 * (size - 1); diagonal++)
            {
                var minimum = Math.Max(0, diagonal - size + 1);
                var maximum = Math.Min(size - 1, diagonal);
                if ((diagonal & 1) == 0)
                {
                    for (var y = maximum; y >= minimum; y--)
                    {
                        result[index++] = (diagonal - y, y);
                    }
                }
                else
                {
                    for (var x = maximum; x >= minimum; x--)
                    {
                        result[index++] = (x, diagonal - x);
                    }
                }
            }

            return result;
        }

        private ref struct TerrainBitReader
        {
            private readonly ReadOnlySpan<byte> _data;
            private int _bitOffset;

            public TerrainBitReader(ReadOnlySpan<byte> data)
            {
                _data = data;
                _bitOffset = 0;
            }

            public bool TryReadBits(int count, out uint value)
            {
                value = 0;
                if (count < 0 || count > 32 || _bitOffset + count > _data.Length * 8)
                {
                    return false;
                }

                for (var index = 0; index < count; index++)
                {
                    var byteIndex = _bitOffset >> 3;
                    var bitIndex = 7 - (_bitOffset & 7);
                    value = (value << 1) | (uint)((_data[byteIndex] >> bitIndex) & 1);
                    _bitOffset++;
                }

                return true;
            }

            /// <summary>
            /// Reads a field the way LLBitPack::bitUnpack lays it out into memory: the first eight bits
            /// fill the low byte, the next eight the next byte, and any remaining bits the low bits of
            /// the following byte. A contiguous big-endian read is only correct up to eight bits; word
            /// sized DCT magnitudes above eight bits must use this byte-chunk order.
            /// </summary>
            public bool TryReadPackedLittleEndian(int count, out uint value)
            {
                value = 0;
                var shift = 0;
                var remaining = count;
                while (remaining > 0)
                {
                    var chunk = Math.Min(8, remaining);
                    if (TryReadBits(chunk, out var part) == false)
                    {
                        return false;
                    }

                    value |= part << shift;
                    shift += 8;
                    remaining -= chunk;
                }

                return true;
            }

            public bool TryReadUInt16LittleEndian(out ushort value)
            {
                value = 0;
                if (TryReadBits(8, out var low) == false || TryReadBits(8, out var high) == false)
                {
                    return false;
                }

                value = checked((ushort)(low | high << 8));
                return true;
            }

            public bool TryReadSingleLittleEndian(out float value)
            {
                value = 0;
                Span<byte> bytes = stackalloc byte[sizeof(float)];
                for (var index = 0; index < bytes.Length; index++)
                {
                    if (TryReadBits(8, out var next) == false)
                    {
                        return false;
                    }

                    bytes[index] = checked((byte)next);
                }

                value = BinaryPrimitives.ReadSingleLittleEndian(bytes);
                return float.IsFinite(value);
            }
        }
    }
}
