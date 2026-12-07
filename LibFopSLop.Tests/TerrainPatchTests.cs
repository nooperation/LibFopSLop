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
        public void LayerDataReadsTenBitPatchIdsAsLittleEndianByteChunks()
        {
            var body = CreateConstantPatchBody((10 << 5) | 9);

            Assert.True(SimMessages.TryReadTerrainPatches(body, out var patches));
            var patch = Assert.Single(patches);
            Assert.Equal((10, 9), (patch.PatchX, patch.PatchY));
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
