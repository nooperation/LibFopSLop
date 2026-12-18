using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The skinned GPU vertex layout: the <see cref="WorldVertexPacker"/> layout followed by four float skin
    /// influences (<see cref="WorldSkinPalette.Pack"/>). Packing is position-independent (skin slots are
    /// avatar-relative), so a cached avatar fragment can be packed once and block-copied into every overlay.
    /// </summary>
    public static class WorldSkinnedVertexPacking
    {
        public const int Stride = 60;
        public const int SkinWeightByteOffset = WorldVertexPacker.Stride;

        /// <summary>Packs <paramref name="vertices"/> with their skins into <paramref name="destination"/> from byte 0.</summary>
        public static void Pack(ReadOnlySpan<WorldVertex> vertices, ReadOnlySpan<WorldVertexSkin> skins, Span<byte> destination)
        {
            if (skins.Length < vertices.Length)
            {
                throw new ArgumentException("Every vertex needs a skin.", nameof(skins));
            }

            if (destination.Length < (long)vertices.Length * Stride)
            {
                throw new ArgumentException("The destination is too short.", nameof(destination));
            }

            for (var index = 0; index < vertices.Length; index++)
            {
                var offset = index * Stride;
                WorldVertexPacker.Write(destination, offset, in vertices[index]);
                var packedSkin = WorldSkinPalette.Pack(in skins[index]);
                var skinTarget = destination.Slice(offset + SkinWeightByteOffset, 4 * sizeof(float));
                if (BitConverter.IsLittleEndian)
                {
                    Unsafe.WriteUnaligned(ref MemoryMarshal.GetReference(skinTarget), packedSkin);
                }
                else
                {
                    BinaryPrimitives.WriteSingleLittleEndian(skinTarget, packedSkin.X);
                    BinaryPrimitives.WriteSingleLittleEndian(skinTarget.Slice(4), packedSkin.Y);
                    BinaryPrimitives.WriteSingleLittleEndian(skinTarget.Slice(8), packedSkin.Z);
                    BinaryPrimitives.WriteSingleLittleEndian(skinTarget.Slice(12), packedSkin.W);
                }
            }
        }

        /// <summary>Position of packed vertex <paramref name="index"/> (exact: positions are stored as floats).</summary>
        public static System.Numerics.Vector3 ReadPosition(ReadOnlySpan<byte> packed, int index)
        {
            var offset = index * Stride;
            return new System.Numerics.Vector3(
                BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset, sizeof(float))),
                BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset + 4, sizeof(float))),
                BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset + 8, sizeof(float))));
        }

        /// <summary>
        /// Rebuilds packed vertex <paramref name="index"/> with the CPU-only fields from <paramref name="tag"/>.
        /// Normals and colours come back quantized and UV1-3 at half precision, as the GPU sees them.
        /// </summary>
        public static WorldVertex UnpackVertex(ReadOnlySpan<byte> packed, int index, in WorldVertexTag tag)
        {
            return WorldVertexPacker.UnpackAt(packed.Slice(index * Stride, WorldVertexPacker.Stride)) with
            {
                MaterialSlot = tag.MaterialSlot,
                ObjectHandle = tag.ObjectHandle,
                ModelObjectHandle = tag.ModelObjectHandle,
            };
        }

        /// <summary>
        /// The skin influences of packed vertex <paramref name="index"/>: each float is joint + weight
        /// (<see cref="WorldSkinPalette.Pack"/>), so weights come back clamped to [0.001, 0.999] exactly as the
        /// skinning shader reads them; a zero float is an unused influence.
        /// </summary>
        public static WorldVertexSkin UnpackSkin(ReadOnlySpan<byte> packed, int index)
        {
            var offset = (index * Stride) + SkinWeightByteOffset;
            var x = BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset, sizeof(float)));
            var y = BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset + 4, sizeof(float)));
            var z = BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset + 8, sizeof(float)));
            var w = BinaryPrimitives.ReadSingleLittleEndian(packed.Slice(offset + 12, sizeof(float)));
            return new WorldVertexSkin(
                new System.Numerics.Vector4(JointOf(x), JointOf(y), JointOf(z), JointOf(w)),
                new System.Numerics.Vector4(WeightOf(x), WeightOf(y), WeightOf(z), WeightOf(w)));

            static float JointOf(float influence) => influence > 0 ? MathF.Floor(influence) : 0;

            static float WeightOf(float influence) => influence > 0 ? influence - MathF.Floor(influence) : 0;
        }
    }

    /// <summary>
    /// The CPU-only fields of a <see cref="WorldVertex"/> that the packed GPU layout does not carry: picking needs
    /// the object and face (material slot) a triangle belongs to. 12 bytes beside the 60-byte packed vertex replace
    /// the 84-byte vertex and 32-byte skin a compacted avatar fragment used to keep.
    /// </summary>
    public readonly record struct WorldVertexTag(int ObjectHandle, int ModelObjectHandle, int MaterialSlot)
    {
        public static WorldVertexTag From(in WorldVertex vertex) =>
            new(vertex.ObjectHandle, vertex.ModelObjectHandle, vertex.MaterialSlot);
    }
}
