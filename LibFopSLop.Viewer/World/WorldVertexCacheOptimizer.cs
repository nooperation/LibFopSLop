using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Reorders a triangle list so consecutive triangles reuse recently shaded vertices, as the official viewer does
    /// to every mesh face when it unpacks a mesh asset (<c>LLVolumeFace::cacheOptimize</c>, llvolume.cpp:2846,
    /// 5841-6047, which calls meshoptimizer's <c>meshopt_optimizeVertexCache</c>). Uploaded mesh faces arrive in
    /// exporter order: a crowd of rigged mesh avatars measured 1.7 vertex shader runs per triangle against 0.7 for
    /// the same faces reordered, and on an integrated GPU avatar geometry is bound by exactly that vertex work.
    /// <para>
    /// The method is the greedy score-table variant of Tom Forsyth's "Linear-Speed Vertex Cache Optimisation"
    /// (2006) used by meshoptimizer (see THIRD_PARTY_NOTICES.md): each step emits the triangle whose vertices
    /// score highest, where a vertex scores by its position in a simulated 16-entry cache and by how few
    /// unemitted triangles still use it. Only the order of triangles changes; each triangle keeps its vertices
    /// and winding. The triangle order of a face is therefore not guaranteed to equal the official viewer's.
    /// </para>
    /// </summary>
    public static class WorldVertexCacheOptimizer
    {
        private const int CacheSize = 16;
        private const int ValenceMaximum = 8;

        // Score by cache position (index 0 is "not in the cache") and by remaining triangle count, as tuned by
        // meshoptimizer for GPUs with a FIFO-like post-transform cache.
        private static readonly float[] s_cacheScores =
        [
            0f, 0.779f, 0.791f, 0.789f, 0.981f, 0.843f, 0.726f, 0.847f, 0.882f, 0.867f, 0.799f, 0.642f, 0.613f, 0.600f, 0.568f, 0.372f, 0.234f,
        ];

        private static readonly float[] s_liveScores = [0f, 0.995f, 0.713f, 0.450f, 0.404f, 0.059f, 0.005f, 0.147f, 0.006f];

        /// <summary>A/B switch: <c>LIBFOPSLOP_MESH_VERTEX_CACHE=0</c> keeps mesh faces in asset order.</summary>
        public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_MESH_VERTEX_CACHE") != "0";

        /// <summary>
        /// Writes the triangles of <paramref name="indices"/> (three indices each, all below
        /// <paramref name="vertexCount"/>) to <paramref name="destination"/> in cache-friendly order. The spans
        /// must not overlap. A trailing partial triangle is copied unchanged.
        /// </summary>
        public static void Optimize(ReadOnlySpan<int> indices, Span<int> destination, int vertexCount)
        {
            if (destination.Length < indices.Length)
            {
                throw new ArgumentException("The destination is too short.", nameof(destination));
            }

            var faceCount = indices.Length / 3;
            var indexCount = faceCount * 3;
            indices.Slice(indexCount).CopyTo(destination.Slice(indexCount));
            if (faceCount == 0 || vertexCount <= 0)
            {
                return;
            }

            var pool = ArrayPool<int>.Shared;
            var counts = pool.Rent(vertexCount);
            var offsets = pool.Rent(vertexCount);
            var adjacency = pool.Rent(indexCount);
            var vertexScores = ArrayPool<float>.Shared.Rent(vertexCount);
            var triangleScores = ArrayPool<float>.Shared.Rent(faceCount);
            var emitted = ArrayPool<bool>.Shared.Rent(faceCount);
            try
            {
                // Triangles using each vertex: counts, then prefix offsets, then the triangle lists.
                Array.Clear(counts, 0, vertexCount);
                for (var index = 0; index < indexCount; index++)
                {
                    var vertex = indices[index];
                    if ((uint)vertex >= (uint)vertexCount)
                    {
                        throw new ArgumentOutOfRangeException(nameof(indices), "An index is outside the vertex range.");
                    }

                    counts[vertex]++;
                }

                var offset = 0;
                for (var vertex = 0; vertex < vertexCount; vertex++)
                {
                    offsets[vertex] = offset;
                    offset += counts[vertex];
                }

                for (var face = 0; face < faceCount; face++)
                {
                    adjacency[offsets[indices[face * 3]]++] = face;
                    adjacency[offsets[indices[(face * 3) + 1]]++] = face;
                    adjacency[offsets[indices[(face * 3) + 2]]++] = face;
                }

                for (var vertex = 0; vertex < vertexCount; vertex++)
                {
                    offsets[vertex] -= counts[vertex];
                }

                // counts doubles as the number of unemitted triangles per vertex: emitted triangles leave the lists.
                for (var vertex = 0; vertex < vertexCount; vertex++)
                {
                    vertexScores[vertex] = s_cacheScores[0] + s_liveScores[Math.Min(counts[vertex], ValenceMaximum)];
                }

                for (var face = 0; face < faceCount; face++)
                {
                    triangleScores[face] = vertexScores[indices[face * 3]]
                        + vertexScores[indices[(face * 3) + 1]]
                        + vertexScores[indices[(face * 3) + 2]];
                }

                Array.Clear(emitted, 0, faceCount);
                Emit(
                    ref MemoryMarshal.GetReference(indices),
                    ref MemoryMarshal.GetReference(destination),
                    faceCount,
                    ref MemoryMarshal.GetArrayDataReference(counts),
                    ref MemoryMarshal.GetArrayDataReference(offsets),
                    ref MemoryMarshal.GetArrayDataReference(adjacency),
                    ref MemoryMarshal.GetArrayDataReference(vertexScores),
                    ref MemoryMarshal.GetArrayDataReference(triangleScores),
                    ref MemoryMarshal.GetArrayDataReference(emitted));
            }
            finally
            {
                pool.Return(counts);
                pool.Return(offsets);
                pool.Return(adjacency);
                ArrayPool<float>.Shared.Return(vertexScores);
                ArrayPool<float>.Shared.Return(triangleScores);
                ArrayPool<bool>.Shared.Return(emitted);
            }
        }

        /// <summary>
        /// The greedy loop, without bounds checks: every triangle visits some hundred scores, and the checks were 40% of its
        /// time. The caller has verified all indices, from which every other position here follows.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private static void Emit(
            ref int indices,
            ref int destination,
            int faceCount,
            ref int counts,
            ref int offsets,
            ref int adjacency,
            ref float vertexScores,
            ref float triangleScores,
            ref bool emitted)
        {
            // Score of each cache position; those just pushed out count as not in the cache
            Span<float> positionScores = stackalloc float[CacheSize + 4];
            positionScores.Fill(s_cacheScores[0]);
            s_cacheScores.AsSpan(1).CopyTo(positionScores);
            ref var positionScore = ref MemoryMarshal.GetReference(positionScores);
            ref var liveScore = ref MemoryMarshal.GetArrayDataReference(s_liveScores);
            Span<int> caches = stackalloc int[(CacheSize + 4) * 2];
            ref var cache = ref MemoryMarshal.GetReference(caches);
            ref var cacheNew = ref Unsafe.Add(ref cache, CacheSize + 4);
            var cacheCount = 0;
            var current = 0;
            var inputCursor = 1;
            var output = 0;
            while (current >= 0)
            {
                if ((output & 0x3FF) == 0)
                {
                    // Every 1,024 triangles' worth of output (output advances by three, so every third hit).
                    WorldWorkBudget.Checkpoint();
                }

                ref var triangle = ref Unsafe.Add(ref indices, current * 3);
                var a = triangle;
                var b = Unsafe.Add(ref triangle, 1);
                var c = Unsafe.Add(ref triangle, 2);
                Unsafe.Add(ref destination, output) = a;
                Unsafe.Add(ref destination, output + 1) = b;
                Unsafe.Add(ref destination, output + 2) = c;
                output += 3;
                Unsafe.Add(ref emitted, current) = true;
                Unsafe.Add(ref triangleScores, current) = 0;

                // The new triangle goes to the front of the cache; older entries follow in order.
                cacheNew = a;
                Unsafe.Add(ref cacheNew, 1) = b;
                Unsafe.Add(ref cacheNew, 2) = c;
                var cacheWrite = 3;
                for (var index = 0; index < cacheCount; index++)
                {
                    var vertex = Unsafe.Add(ref cache, index);
                    Unsafe.Add(ref cacheNew, cacheWrite) = vertex;
                    cacheWrite += vertex != a && vertex != b && vertex != c ? 1 : 0;
                }

                ref var swap = ref cache;
                cache = ref cacheNew;
                cacheNew = ref swap;
                cacheCount = Math.Min(cacheWrite, CacheSize);

                // Remove the emitted triangle from its vertices' lists.
                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = Unsafe.Add(ref triangle, corner);
                    ref var faces = ref Unsafe.Add(ref adjacency, Unsafe.Add(ref offsets, vertex));
                    ref var live = ref Unsafe.Add(ref counts, vertex);
                    for (var index = 0; index < live; index++)
                    {
                        if (Unsafe.Add(ref faces, index) == current)
                        {
                            live--;
                            Unsafe.Add(ref faces, index) = Unsafe.Add(ref faces, live);
                            break;
                        }
                    }
                }

                // Re-score the vertices that moved in the cache and pick the best triangle among theirs.
                var best = -1;
                var bestScore = 0f;
                for (var index = 0; index < cacheWrite; index++)
                {
                    var vertex = Unsafe.Add(ref cache, index);
                    var live = Unsafe.Add(ref counts, vertex);
                    if (live == 0)
                    {
                        continue;
                    }

                    var score = Unsafe.Add(ref positionScore, index) + Unsafe.Add(ref liveScore, Math.Min(live, ValenceMaximum));
                    ref var vertexScore = ref Unsafe.Add(ref vertexScores, vertex);
                    var difference = score - vertexScore;
                    vertexScore = score;
                    ref var faces = ref Unsafe.Add(ref adjacency, Unsafe.Add(ref offsets, vertex));
                    for (var neighbor = 0; neighbor < live; neighbor++)
                    {
                        var face = Unsafe.Add(ref faces, neighbor);
                        ref var faceScore = ref Unsafe.Add(ref triangleScores, face);
                        var updated = faceScore + difference;
                        faceScore = updated;
                        if (bestScore < updated)
                        {
                            best = face;
                            bestScore = updated;
                        }
                    }
                }

                current = best;
                if (current < 0)
                {
                    // Dead end: continue with the next unemitted triangle in input order.
                    while (inputCursor < faceCount && Unsafe.Add(ref emitted, inputCursor))
                    {
                        inputCursor++;
                    }

                    current = inputCursor < faceCount ? inputCursor : -1;
                }
            }
        }

        /// <summary>
        /// Vertex shader runs per triangle for a first-in first-out cache of <paramref name="cacheSize"/> entries
        /// (the average cache miss ratio): 3 with no reuse, about 0.5 to 0.7 for a well ordered closed mesh.
        /// </summary>
        public static double AverageCacheMissRatio(ReadOnlySpan<int> indices, int cacheSize = CacheSize)
        {
            var faceCount = indices.Length / 3;
            if (faceCount == 0 || cacheSize <= 0)
            {
                return 0;
            }

            Span<int> cache = cacheSize <= 64 ? stackalloc int[cacheSize] : new int[cacheSize];
            cache.Fill(-1);
            var head = 0;
            long misses = 0;
            for (var index = 0; index < faceCount * 3; index++)
            {
                var vertex = indices[index];
                if (cache.Contains(vertex) == false)
                {
                    misses++;
                    cache[head] = vertex;
                    head = (head + 1) % cacheSize;
                }
            }

            return misses / (double)faceCount;
        }
    }
}
