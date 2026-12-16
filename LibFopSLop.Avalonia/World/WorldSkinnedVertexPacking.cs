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
    }
}
