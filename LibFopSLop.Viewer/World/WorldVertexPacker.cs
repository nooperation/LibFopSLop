using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The compact GPU vertex layout used by every world draw: position (3 floats), normal (3
    /// normalized signed bytes + pad), UV0 (2 floats; terrain uses large UVs where half precision is
    /// visible), UV1..UV3 (half floats), color (4 normalized unsigned bytes). Skinned meshes append four
    /// float skin influences after <see cref="Stride"/>. Static cells retain their vertices in this
    /// layout, so the GPU upload copies the packed bytes directly and picking reads positions/UVs from
    /// them instead of keeping a 112-byte <see cref="WorldVertex"/> per vertex.
    /// </summary>
    public static class WorldVertexPacker
    {
        public const int Stride = 44;
        public const int NormalByteOffset = 12;
        public const int TextureCoordinateByteOffset = 16;
        public const int TextureCoordinate1ByteOffset = 24;
        public const int TextureCoordinate2ByteOffset = 28;
        public const int TextureCoordinate3ByteOffset = 32;
        public const int ColorByteOffset = 36;

        /// <summary>Static cells: the vertex's <see cref="WorldMaterialTable.Code"/>, little-endian; zero in all other meshes.</summary>
        public const int MaterialCodeByteOffset = 40;

        /// <summary>
        /// Writes all <see cref="Stride"/> bytes of one vertex, including the zero pad after the colour, so
        /// callers may pack into uninitialized buffers.
        /// </summary>
        public static void Write(Span<byte> destination, int offset, in WorldVertex vertex)
        {
            // One bounds check and one unaligned 44-byte store instead of twenty sliced component writes. The
            // layout is little-endian like the GL attribute formats; big-endian hosts keep the byte-wise path.
            if (BitConverter.IsLittleEndian == false)
            {
                WriteBytewise(destination, offset, in vertex);
                return;
            }

            var target = destination.Slice(offset, Stride);
            var packed = new PackedVertex
            {
                Position = vertex.Position,
                Normal = PackNormal(vertex.Normal),
                TextureCoordinate = vertex.TextureCoordinate,
                TextureCoordinate1 = PackHalfPair(vertex.TextureCoordinate1),
                TextureCoordinate2 = PackHalfPair(vertex.TextureCoordinate2),
                TextureCoordinate3 = PackHalfPair(vertex.TextureCoordinate3),
                Color = PackColor(vertex.Color),
                Pad = 0,
            };
            Unsafe.WriteUnaligned(ref MemoryMarshal.GetReference(target), packed);
        }

        /// <summary>Allocates a packed buffer for <paramref name="vertexCount"/> vertices without zeroing it.</summary>
        public static byte[] AllocatePacked(int vertexCount)
        {
            return GC.AllocateUninitializedArray<byte>(checked(vertexCount * Stride));
        }

        [StructLayout(LayoutKind.Explicit, Size = Stride)]
        private struct PackedVertex
        {
            [FieldOffset(0)] public Vector3 Position;
            [FieldOffset(NormalByteOffset)] public uint Normal;
            [FieldOffset(TextureCoordinateByteOffset)] public Vector2 TextureCoordinate;
            [FieldOffset(TextureCoordinate1ByteOffset)] public uint TextureCoordinate1;
            [FieldOffset(TextureCoordinate2ByteOffset)] public uint TextureCoordinate2;
            [FieldOffset(TextureCoordinate3ByteOffset)] public uint TextureCoordinate3;
            [FieldOffset(ColorByteOffset)] public uint Color;
            [FieldOffset(MaterialCodeByteOffset)] public uint Pad;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint PackNormal(Vector3 normal)
        {
            return PackNormalComponent(normal.X)
                | ((uint)PackNormalComponent(normal.Y) << 8)
                | ((uint)PackNormalComponent(normal.Z) << 16);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint PackColor(Vector4 color)
        {
            // Opaque white is the colour of almost every prim and avatar vertex.
            if (color == Vector4.One)
            {
                return uint.MaxValue;
            }

            return PackColorComponent(color.X)
                | ((uint)PackColorComponent(color.Y) << 8)
                | ((uint)PackColorComponent(color.Z) << 16)
                | ((uint)PackColorComponent(color.W) << 24);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint PackHalfPair(Vector2 value)
        {
            // UV2/UV3 are zero for nearly every vertex; +0 converts to the all-zero half, so skip the software
            // float→half conversion for it (-0 still takes the conversion and keeps its sign bit).
            var x = BitConverter.SingleToUInt32Bits(value.X) == 0 ? (ushort)0 : BitConverter.HalfToUInt16Bits((Half)value.X);
            var y = BitConverter.SingleToUInt32Bits(value.Y) == 0 ? (ushort)0 : BitConverter.HalfToUInt16Bits((Half)value.Y);
            return x | ((uint)y << 16);
        }

        internal static void WriteBytewise(Span<byte> destination, int offset, in WorldVertex vertex)
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset, sizeof(float)), vertex.Position.X);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset + 4, sizeof(float)), vertex.Position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset + 8, sizeof(float)), vertex.Position.Z);
            destination[offset + NormalByteOffset] = PackNormalComponent(vertex.Normal.X);
            destination[offset + NormalByteOffset + 1] = PackNormalComponent(vertex.Normal.Y);
            destination[offset + NormalByteOffset + 2] = PackNormalComponent(vertex.Normal.Z);
            destination[offset + NormalByteOffset + 3] = 0;
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset + TextureCoordinateByteOffset, sizeof(float)), vertex.TextureCoordinate.X);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset + TextureCoordinateByteOffset + 4, sizeof(float)), vertex.TextureCoordinate.Y);
            WriteHalf(destination, offset + TextureCoordinate1ByteOffset, vertex.TextureCoordinate1.X);
            WriteHalf(destination, offset + TextureCoordinate1ByteOffset + 2, vertex.TextureCoordinate1.Y);
            WriteHalf(destination, offset + TextureCoordinate2ByteOffset, vertex.TextureCoordinate2.X);
            WriteHalf(destination, offset + TextureCoordinate2ByteOffset + 2, vertex.TextureCoordinate2.Y);
            WriteHalf(destination, offset + TextureCoordinate3ByteOffset, vertex.TextureCoordinate3.X);
            WriteHalf(destination, offset + TextureCoordinate3ByteOffset + 2, vertex.TextureCoordinate3.Y);
            destination[offset + ColorByteOffset] = PackColorComponent(vertex.Color.X);
            destination[offset + ColorByteOffset + 1] = PackColorComponent(vertex.Color.Y);
            destination[offset + ColorByteOffset + 2] = PackColorComponent(vertex.Color.Z);
            destination[offset + ColorByteOffset + 3] = PackColorComponent(vertex.Color.W);
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(offset + ColorByteOffset + 4, sizeof(uint)), 0);
        }

        /// <summary>Reads a vertex position back out of a packed cell (picking without the full vertex).</summary>
        public static Vector3 ReadPosition(ReadOnlySpan<byte> packed, int vertexIndex)
        {
            var offset = vertexIndex * Stride;
            return new Vector3(
                BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset, sizeof(float))),
                BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset + 4, sizeof(float))),
                BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset + 8, sizeof(float))));
        }

        /// <summary>Reads the primary texture coordinate (UV0) back out of a packed cell.</summary>
        public static Vector2 ReadTextureCoordinate(ReadOnlySpan<byte> packed, int vertexIndex)
        {
            var offset = (vertexIndex * Stride) + TextureCoordinateByteOffset;
            return new Vector2(
                BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset, sizeof(float))),
                BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset + 4, sizeof(float))));
        }

        /// <summary>
        /// Reads the secondary texture coordinate (UV1) back out of a packed cell. Static faces whose
        /// legacy base-texture transform was baked into UV0 keep the authored surface coordinate here,
        /// which picking reports as llDetectedTouchST.
        /// </summary>
        public static Vector2 ReadTextureCoordinate1(ReadOnlySpan<byte> packed, int vertexIndex)
        {
            var offset = (vertexIndex * Stride) + TextureCoordinate1ByteOffset;
            var x = BinaryPrimitives.ReadUInt16LittleEndian(packed.Slice(offset, sizeof(ushort)));
            var y = BinaryPrimitives.ReadUInt16LittleEndian(packed.Slice(offset + 2, sizeof(ushort)));
            return new Vector2((float)BitConverter.UInt16BitsToHalf(x), (float)BitConverter.UInt16BitsToHalf(y));
        }

        /// <summary>Reads the quantized normal back out of a packed cell (selection silhouettes need it).</summary>
        public static Vector3 ReadNormal(ReadOnlySpan<byte> packed, int vertexIndex)
        {
            var offset = (vertexIndex * Stride) + NormalByteOffset;
            return new Vector3(
                unchecked((sbyte)packed[offset]) / 127f,
                unchecked((sbyte)packed[offset + 1]) / 127f,
                unchecked((sbyte)packed[offset + 2]) / 127f);
        }

        /// <summary>
        /// Rebuilds a full vertex from the packed layout for the per-object static-cell cache. Object
        /// id and material slot are CPU-only fields passed by the caller; the quantized fields
        /// round-trip to the same packed bytes when the rebuilt cell is uploaded again.
        /// </summary>
        public static WorldVertex Unpack(ReadOnlySpan<byte> packed, int vertexIndex, int materialSlot, Guid objectId)
        {
            return UnpackAt(packed.Slice(vertexIndex * Stride, Stride)) with
            {
                MaterialSlot = materialSlot,
                ObjectId = objectId,
            };
        }

        /// <summary>Rebuilds the GPU fields of the vertex whose <see cref="Stride"/> bytes start <paramref name="data"/>.</summary>
        internal static WorldVertex UnpackAt(ReadOnlySpan<byte> data)
        {
            var position = new Vector3(
                BinaryPrimitives.ReadSingleLittleEndian(data.Slice(0, sizeof(float))),
                BinaryPrimitives.ReadSingleLittleEndian(data.Slice(4, sizeof(float))),
                BinaryPrimitives.ReadSingleLittleEndian(data.Slice(8, sizeof(float))));
            var normal = new Vector3(
                unchecked((sbyte)data[NormalByteOffset]) / 127f,
                unchecked((sbyte)data[NormalByteOffset + 1]) / 127f,
                unchecked((sbyte)data[NormalByteOffset + 2]) / 127f);
            var textureCoordinate = new Vector2(
                BinaryPrimitives.ReadSingleLittleEndian(data.Slice(TextureCoordinateByteOffset, sizeof(float))),
                BinaryPrimitives.ReadSingleLittleEndian(data.Slice(TextureCoordinateByteOffset + 4, sizeof(float))));
            var color = new Vector4(
                data[ColorByteOffset] / 255f,
                data[ColorByteOffset + 1] / 255f,
                data[ColorByteOffset + 2] / 255f,
                data[ColorByteOffset + 3] / 255f);
            return new WorldVertex(position, normal, textureCoordinate, color)
            {
                TextureCoordinate1 = ReadHalfPair(data, TextureCoordinate1ByteOffset),
                TextureCoordinate2 = ReadHalfPair(data, TextureCoordinate2ByteOffset),
                TextureCoordinate3 = ReadHalfPair(data, TextureCoordinate3ByteOffset),
            };
        }

        private static Vector2 ReadHalfPair(ReadOnlySpan<byte> packed, int offset)
        {
            var x = BinaryPrimitives.ReadUInt16LittleEndian(packed.Slice(offset, sizeof(ushort)));
            var y = BinaryPrimitives.ReadUInt16LittleEndian(packed.Slice(offset + 2, sizeof(ushort)));
            return new Vector2((float)BitConverter.UInt16BitsToHalf(x), (float)BitConverter.UInt16BitsToHalf(y));
        }

        private static void WriteHalf(Span<byte> destination, int offset, float value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, sizeof(ushort)), BitConverter.HalfToUInt16Bits((Half)value));
        }

        private static byte PackNormalComponent(float value)
        {
            var packed = Math.Clamp((int)MathF.Round(value * 127f), -127, 127);
            return unchecked((byte)(sbyte)packed);
        }

        private static byte PackColorComponent(float value)
        {
            return (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
        }
    }
}
