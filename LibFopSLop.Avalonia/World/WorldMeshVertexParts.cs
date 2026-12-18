namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One contiguous run of a parted mesh's vertices: output positions [<see cref="Start"/>,
    /// <see cref="Start"/> + <see cref="Count"/>) read at <see cref="SourceStart"/> either from
    /// <see cref="Vertices"/> and <see cref="Skins"/>, or, when <see cref="Packed"/> is set, from the skinned GPU
    /// layout (<see cref="WorldSkinnedVertexPacking"/>) with <see cref="Tags"/> for the CPU-only fields. A compacted
    /// avatar fragment keeps only the packed form (72 instead of 176 bytes per vertex).
    /// </summary>
    public readonly record struct WorldMeshVertexPart(int Start, int Count, WorldVertex[] Vertices, WorldVertexSkin[] Skins, int SourceStart)
    {
        /// <summary>Skinned GPU-layout bytes; when set, <see cref="Vertices"/> and <see cref="Skins"/> are unused.</summary>
        public byte[]? Packed { get; init; }

        /// <summary>Per-vertex object handles and material slots matching <see cref="Packed"/>.</summary>
        public WorldVertexTag[]? Tags { get; init; }

        /// <summary>A part read from packed bytes and tags.</summary>
        public static WorldMeshVertexPart FromPacked(int start, int count, byte[] packed, WorldVertexTag[] tags, int sourceStart) =>
            new(start, count, Array.Empty<WorldVertex>(), Array.Empty<WorldVertexSkin>(), sourceStart)
            {
                Packed = packed,
                Tags = tags,
            };

        internal bool InRange()
        {
            var end = SourceStart + Count;
            return Packed is { } packed
                ? Tags is { } tags && end <= tags.Length && (long)end * WorldSkinnedVertexPacking.Stride <= packed.LongLength
                : end <= Vertices.Length && end <= Skins.Length;
        }

        /// <summary>Vertex at <paramref name="sourceIndex"/> of this part's storage.</summary>
        public WorldVertex ReadVertex(int sourceIndex) =>
            Packed is { } packed
                ? WorldSkinnedVertexPacking.UnpackVertex(packed, sourceIndex, in Tags![sourceIndex])
                : Vertices[sourceIndex];

        /// <summary>Skin at <paramref name="sourceIndex"/> of this part's storage.</summary>
        public WorldVertexSkin ReadSkin(int sourceIndex) =>
            Packed is { } packed
                ? WorldSkinnedVertexPacking.UnpackSkin(packed, sourceIndex)
                : Skins[sourceIndex];

        /// <summary>Position at <paramref name="sourceIndex"/> of this part's storage.</summary>
        public System.Numerics.Vector3 ReadPosition(int sourceIndex) =>
            Packed is { } packed
                ? WorldSkinnedVertexPacking.ReadPosition(packed, sourceIndex)
                : Vertices[sourceIndex].Position;
    }

    /// <summary>
    /// The vertices of a mesh kept in the arrays they were built in instead of one merged copy. The remote avatar
    /// overlay references each avatar's cached bind-pose fragment this way: a crowd's merged vertex and skin
    /// arrays were 274 MB per copy in London City (2.36 M vertices), and the active mesh plus the retired reuse
    /// copy held two of them on top of the fragments. Parts tile [0, <see cref="VertexCount"/>) in order.
    /// The referenced arrays must not change while a mesh using them can be read: the fragment cache defers
    /// recycling a stale fragment's arrays until a newer overlay is active
    /// (<see cref="WorldAvatarOverlayBuilder.AvatarFragmentCache.DeferRecycling"/>); packed bytes are never reused.
    /// </summary>
    public sealed class WorldMeshVertexParts
    {
        private readonly WorldMeshVertexPart[] _parts;

        public WorldMeshVertexParts(WorldMeshVertexPart[] parts)
        {
            ArgumentNullException.ThrowIfNull(parts);
            var next = 0;
            foreach (var part in parts)
            {
                if (part.Start != next
                    || part.Count <= 0
                    || part.SourceStart < 0
                    || part.InRange() == false)
                {
                    throw new ArgumentException("Vertex parts must tile the mesh in order with in-range sources.", nameof(parts));
                }

                next += part.Count;
            }

            _parts = parts;
            VertexCount = next;
        }

        public ReadOnlySpan<WorldMeshVertexPart> Parts => _parts;

        public int VertexCount { get; }

        /// <summary>Wraps a flat mesh's arrays as one part (callers that handle both shapes use one path).</summary>
        public static WorldMeshVertexParts? FromArrays(WorldVertex[] vertices, WorldVertexSkin[] skins)
        {
            return vertices.Length == 0 || skins.Length != vertices.Length
                ? null
                : new WorldMeshVertexParts([new WorldMeshVertexPart(0, vertices.Length, vertices, skins, 0)]);
        }

        /// <summary>Index of the part holding output vertex <paramref name="vertex"/>, or -1 when out of range.</summary>
        public int FindPart(int vertex, int hint = -1)
        {
            if ((uint)vertex >= (uint)VertexCount)
            {
                return -1;
            }

            if ((uint)hint < (uint)_parts.Length)
            {
                ref readonly var guess = ref _parts[hint];
                if (vertex >= guess.Start && vertex < guess.Start + guess.Count)
                {
                    return hint;
                }
            }

            var low = 0;
            var high = _parts.Length - 1;
            while (low <= high)
            {
                var middle = (low + high) >>> 1;
                ref readonly var part = ref _parts[middle];
                if (vertex < part.Start)
                {
                    high = middle - 1;
                }
                else if (vertex >= part.Start + part.Count)
                {
                    low = middle + 1;
                }
                else
                {
                    return middle;
                }
            }

            return -1;
        }

        /// <summary>Copies output vertices [start, start + count) into <paramref name="destination"/>.</summary>
        public void CopyVertices(int start, int count, Span<WorldVertex> destination)
        {
            ForEachRange(start, count, destination, static (in WorldMeshVertexPart part, int sourceStart, int length, int offset, Span<WorldVertex> target) =>
            {
                if (part.Packed is null)
                {
                    part.Vertices.AsSpan(sourceStart, length).CopyTo(target.Slice(offset, length));
                    return;
                }

                for (var index = 0; index < length; index++)
                {
                    target[offset + index] = part.ReadVertex(sourceStart + index);
                }
            });
        }

        /// <summary>Copies output skins [start, start + count) into <paramref name="destination"/>.</summary>
        public void CopySkins(int start, int count, Span<WorldVertexSkin> destination)
        {
            ForEachRange(start, count, destination, static (in WorldMeshVertexPart part, int sourceStart, int length, int offset, Span<WorldVertexSkin> target) =>
            {
                if (part.Packed is null)
                {
                    part.Skins.AsSpan(sourceStart, length).CopyTo(target.Slice(offset, length));
                    return;
                }

                for (var index = 0; index < length; index++)
                {
                    target[offset + index] = part.ReadSkin(sourceStart + index);
                }
            });
        }

        /// <summary>
        /// Packs output vertices [start, start + count) in the skinned GPU layout into
        /// <paramref name="destination"/>, starting at its byte 0. Packed parts are block-copied.
        /// </summary>
        public void PackSkinned(int start, int count, Span<byte> destination)
        {
            ForEachRange(start, count, destination, static (in WorldMeshVertexPart part, int sourceStart, int length, int offset, Span<byte> target) =>
            {
                var stride = WorldSkinnedVertexPacking.Stride;
                var output = target.Slice(offset * stride, length * stride);
                if (part.Packed is { } packed)
                {
                    packed.AsSpan(sourceStart * stride, length * stride).CopyTo(output);
                    return;
                }

                WorldSkinnedVertexPacking.Pack(
                    part.Vertices.AsSpan(sourceStart, length),
                    part.Skins.AsSpan(sourceStart, length),
                    output);
            });
        }

        /// <summary>Output vertex <paramref name="vertex"/> (must be in range).</summary>
        public WorldVertex Vertex(int vertex, ref int partHint)
        {
            ref readonly var part = ref Locate(vertex, ref partHint, out var sourceIndex);
            return part.ReadVertex(sourceIndex);
        }

        /// <summary>
        /// The part holding output vertex <paramref name="vertex"/> (must be in range) and the vertex's index in
        /// that part's storage. <paramref name="partHint"/> is checked first and updated.
        /// </summary>
        public ref readonly WorldMeshVertexPart Locate(int vertex, ref int partHint, out int sourceIndex)
        {
            partHint = FindPart(vertex, partHint);
            if (partHint < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(vertex));
            }

            ref readonly var part = ref _parts[partHint];
            sourceIndex = part.SourceStart + vertex - part.Start;
            return ref part;
        }

        private delegate void RangeAction<T>(in WorldMeshVertexPart part, int sourceStart, int length, int offset, Span<T> target);

        private void ForEachRange<T>(int start, int count, Span<T> target, RangeAction<T> action)
        {
            if (count <= 0)
            {
                return;
            }

            if (start < 0 || start + count > VertexCount)
            {
                throw new ArgumentOutOfRangeException(nameof(start));
            }

            var index = FindPart(start);
            var written = 0;
            while (written < count)
            {
                ref readonly var part = ref _parts[index];
                var within = start + written - part.Start;
                var length = Math.Min(part.Count - within, count - written);
                action(part, part.SourceStart + within, length, written, target);
                written += length;
                index++;
            }
        }
    }
}
