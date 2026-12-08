using System.Buffers.Binary;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class TerrainPatchTests
    {
        [Fact]
        public void LayerDataDecodesConstantLandPatch()
        {
            var body = CreateConstantPatchBody((3 << 5) | 5);

            Assert.True(SimMessages.TryReadTerrainPatches(body, out var patches));
            var patch = Assert.Single(patches);
            Assert.Equal((0x4C, 3, 5, 16), (patch.LayerType, patch.PatchX, patch.PatchY, patch.Size));
            Assert.All(patch.Heights, height => Assert.InRange(height, 2349.999f, 2350.001f));
        }

        [Fact]
        public void LayerDataAppliesTheViewerIdctNormalizationOnce()
        {
            var body = CreateSingleCoefficientPatchBody((3 << 5) | 5);

            Assert.True(SimMessages.TryReadTerrainPatches(body, out var patches));
            var patch = Assert.Single(patches);
            // DC coefficient 1 / patch size 16, then range 4660 / 4 and the +2350 add value.
            Assert.All(patch.Heights, height => Assert.InRange(height, 2422.812f, 2422.813f));
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(1, 2)]
        [InlineData(16, 3)]
        [InlineData(17, 1)]
        [InlineData(255, 2)]
        public void LayerDataIdctMatchesTheViewerCoefficientAndZigzagOrder(int coefficientIndex, int magnitude)
        {
            var body = CreateCoefficientPatchBody((3 << 5) | 5, coefficientIndex, magnitude);

            Assert.True(SimMessages.TryReadTerrainPatches(body, out var patches));
            var patch = Assert.Single(patches);
            var expected = DecodeReference(patch.Heights.Length == 256 ? 16 : 32, coefficientIndex, magnitude);
            for (var index = 0; index < expected.Length; index++)
            {
                Assert.InRange(patch.Heights[index], expected[index] - 0.001f, expected[index] + 0.001f);
            }
        }

        [Fact]
        public void LayerDataReadsWordSizedCoefficientsAsLittleEndianByteChunks()
        {
            // LLBitPack::bitUnpack fills the low byte first, so a ten-bit DCT magnitude is
            // low8 | (high2 << 8). A contiguous big-endian read returns low8 << 2 | high2 instead.
            const int magnitude = 0x2A5;
            var body = CreateCoefficientPatchBody(
                (3 << 5) | 5,
                coefficientIndex: 17,
                magnitude: magnitude,
                quant: 0x18,
                magnitudeBits: 10);

            Assert.True(SimMessages.TryReadTerrainPatches(body, out var patches));
            var patch = Assert.Single(patches);
            var expected = DecodeReference(16, 17, magnitude);
            for (var index = 0; index < expected.Length; index++)
            {
                Assert.InRange(patch.Heights[index], expected[index] - 0.001f, expected[index] + 0.001f);
            }
        }

        [Fact]
        public void LayerDataReadsTenBitPatchIdsAsLittleEndianByteChunks()
        {
            var body = CreateConstantPatchBody((10 << 5) | 9);

            Assert.True(SimMessages.TryReadTerrainPatches(body, out var patches));
            var patch = Assert.Single(patches);
            Assert.Equal((10, 9), (patch.PatchX, patch.PatchY));
        }

        private static byte[] CreateCoefficientPatchBody(
            int patchId,
            int coefficientIndex,
            int magnitude,
            byte quant = 0x10,
            int magnitudeBits = 2)
        {
            var bits = new BitWriter();
            bits.WriteUInt16LittleEndian(0x0110);
            bits.Write(16, 8);
            bits.Write(0x4C, 8);
            bits.Write(quant, 8);
            foreach (var value in BitConverter.GetBytes(20f))
            {
                bits.Write(value, 8);
            }

            bits.WriteUInt16LittleEndian(0x1234);
            WritePatchId(bits, patchId);
            for (var index = 0; index < 256; index++)
            {
                if (index != coefficientIndex)
                {
                    bits.Write(0, 1);
                    continue;
                }

                bits.Write(1, 1);
                bits.Write(1, 1);
                bits.Write(0, 1);
                if (magnitudeBits <= 8)
                {
                    bits.Write((uint)magnitude, magnitudeBits);
                }
                else
                {
                    // LLBitPack writes a word one byte at a time, low byte first.
                    bits.Write((uint)(magnitude & 0xFF), 8);
                    bits.Write((uint)(magnitude >> 8), magnitudeBits - 8);
                }
            }

            bits.Write(97, 8);

            var payload = bits.ToArray();
            var body = new byte[payload.Length + 3];
            body[0] = 0x4C;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), checked((ushort)payload.Length));
            payload.CopyTo(body, 3);
            return body;
        }

        private static float[] DecodeReference(int size, int coefficientIndex, int magnitude)
        {
            var coefficients = new int[size * size];
            coefficients[coefficientIndex] = magnitude;

            // LLGroupHeader/patch_idct.cpp build_decopy_matrix.
            var decopy = new int[size * size];
            var i = 0;
            var j = 0;
            var count = 0;
            var diagonal = false;
            var right = true;
            while (i < size && j < size)
            {
                decopy[j * size + i] = count++;
                if (diagonal == false)
                {
                    if (right == true)
                    {
                        if (i < size - 1)
                        {
                            i++;
                        }
                        else
                        {
                            j++;
                        }

                        right = false;
                        diagonal = true;
                    }
                    else
                    {
                        if (j < size - 1)
                        {
                            j++;
                        }
                        else
                        {
                            i++;
                        }

                        right = true;
                        diagonal = true;
                    }
                }
                else if (right == true)
                {
                    i++;
                    j--;
                    if (i == size - 1 || j == 0)
                    {
                        diagonal = false;
                    }
                }
                else
                {
                    i--;
                    j++;
                    if (i == 0 || j == size - 1)
                    {
                        diagonal = false;
                    }
                }
            }

            var block = new float[size * size];
            for (var row = 0; row < size; row++)
            {
                for (var column = 0; column < size; column++)
                {
                    block[row * size + column] = coefficients[decopy[row * size + column]]
                        * (1 + 2 * (column + row));
                }
            }

            float Cosine(int sample, int frequency) =>
                MathF.Cos((2 * sample + 1) * frequency * MathF.PI / (2 * size));
            var inverseSqrtTwo = 1f / MathF.Sqrt(2f);
            var factor = 2f / size;
            var temporary = new float[size * size];
            for (var row = 0; row < size; row++)
            {
                for (var column = 0; column < size; column++)
                {
                    var sum = 0f;
                    for (var frequency = 0; frequency < size; frequency++)
                    {
                        var alpha = frequency == 0 ? inverseSqrtTwo : 1f;
                        sum += alpha * block[row * size + frequency] * Cosine(column, frequency);
                    }

                    temporary[row * size + column] = sum;
                }
            }

            var output = new float[size * size];
            for (var row = 0; row < size; row++)
            {
                for (var column = 0; column < size; column++)
                {
                    var sum = 0f;
                    for (var frequency = 0; frequency < size; frequency++)
                    {
                        var alpha = frequency == 0 ? inverseSqrtTwo : 1f;
                        sum += alpha * temporary[frequency * size + column] * Cosine(row, frequency);
                    }

                    output[row * size + column] = sum * factor;
                }
            }

            const int prequant = 3;
            const int quantize = 1 << prequant;
            const float multiplier = 0x1234 / (float)quantize;
            var addValue = multiplier * (1 << (prequant - 1)) + 20f;
            for (var index = 0; index < output.Length; index++)
            {
                output[index] = output[index] * multiplier + addValue;
            }

            return output;
        }

        private static byte[] CreateSingleCoefficientPatchBody(int patchId)
        {
            var bits = new BitWriter();
            bits.WriteUInt16LittleEndian(0x0110);
            bits.Write(16, 8);
            bits.Write(0x4C, 8);
            bits.Write(0, 8);
            foreach (var value in BitConverter.GetBytes(20f))
            {
                bits.Write(value, 8);
            }

            bits.WriteUInt16LittleEndian(0x1234);
            WritePatchId(bits, patchId);
            bits.Write(1, 1);
            bits.Write(1, 1);
            bits.Write(0, 1);
            bits.Write(1, 2);
            bits.Write(1, 1);
            bits.Write(0, 1);
            bits.Write(97, 8);

            var payload = bits.ToArray();
            var body = new byte[payload.Length + 3];
            body[0] = 0x4C;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), checked((ushort)payload.Length));
            payload.CopyTo(body, 3);
            return body;
        }

        private static byte[] CreateConstantPatchBody(int patchId)
        {
            var bits = new BitWriter();
            bits.WriteUInt16LittleEndian(0x0110);
            bits.Write(16, 8);
            bits.Write(0x4C, 8);
            bits.Write(0, 8);
            foreach (var value in BitConverter.GetBytes(20f))
            {
                bits.Write(value, 8);
            }

            bits.WriteUInt16LittleEndian(0x1234);
            WritePatchId(bits, patchId);
            bits.Write(1, 1);
            bits.Write(0, 1);
            bits.Write(97, 8);

            var payload = bits.ToArray();
            var body = new byte[payload.Length + 3];
            body[0] = 0x4C;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), checked((ushort)payload.Length));
            payload.CopyTo(body, 3);
            return body;
        }

        private static void WritePatchId(BitWriter bits, int patchId)
        {
            bits.Write((byte)(patchId & 0xFF), 8);
            bits.Write((byte)(patchId >> 8), 2);
        }

        [Fact]
        public void LayerDataRejectsMismatchedGroupLayerType()
        {
            var bits = new BitWriter();
            bits.WriteUInt16LittleEndian(264);
            bits.Write(16, 8);
            bits.Write(0x57, 8);
            bits.Write(97, 8);
            var payload = bits.ToArray();
            var body = new byte[payload.Length + 3];
            body[0] = 0x4C;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), checked((ushort)payload.Length));
            payload.CopyTo(body, 3);

            Assert.False(SimMessages.TryReadTerrainPatches(body, out _));
        }

        [Fact]
        public void LayerDataRejectsTruncatedPayload()
        {
            byte[] body = [0x4C, 0x02, 0x00, 0x00];

            Assert.False(SimMessages.TryReadTerrainPatches(body, out _));
        }

        private sealed class BitWriter
        {
            private readonly List<byte> _bytes = [];
            private int _bitOffset;

            public void Write(uint value, int bitCount)
            {
                for (var index = bitCount - 1; index >= 0; index--)
                {
                    if ((_bitOffset & 7) == 0)
                    {
                        _bytes.Add(0);
                    }

                    var bit = (value >> index) & 1;
                    var byteIndex = _bitOffset >> 3;
                    var bitIndex = 7 - (_bitOffset & 7);
                    _bytes[byteIndex] |= checked((byte)(bit << bitIndex));
                    _bitOffset++;
                }
            }

            public void WriteUInt16LittleEndian(ushort value)
            {
                Write((byte)value, 8);
                Write((byte)(value >> 8), 8);
            }

            public byte[] ToArray()
            {
                return _bytes.ToArray();
            }
        }
    }
}
