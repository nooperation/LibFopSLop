using System.Buffers;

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
                    vertexScores[vertex] = Score(-1, counts[vertex]);
                }

                for (var face = 0; face < faceCount; face++)
                {
                    triangleScores[face] = vertexScores[indices[face * 3]]
                        + vertexScores[indices[(face * 3) + 1]]
                        + vertexScores[indices[(face * 3) + 2]];
                }

                Array.Clear(emitted, 0, faceCount);
                Span<int> cache = stackalloc int[CacheSize + 4];
                Span<int> cacheNew = stackalloc int[CacheSize + 4];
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

                    var a = indices[current * 3];
                    var b = indices[(current * 3) + 1];
                    var c = indices[(current * 3) + 2];
                    destination[output++] = a;
                    destination[output++] = b;
                    destination[output++] = c;
                    emitted[current] = true;
                    triangleScores[current] = 0;

                    // The new triangle goes to the front of the cache; older entries follow in order.
                    var cacheWrite = 0;
                    cacheNew[cacheWrite++] = a;
                    cacheNew[cacheWrite++] = b;
                    cacheNew[cacheWrite++] = c;
                    for (var index = 0; index < cacheCount; index++)
                    {
                        var vertex = cache[index];
                        if (vertex != a && vertex != b && vertex != c)
                        {
                            cacheNew[cacheWrite++] = vertex;
                        }
                    }

                    var swap = cache;
                    cache = cacheNew;
                    cacheNew = swap;
                    cacheCount = Math.Min(cacheWrite, CacheSize);

                    // Remove the emitted triangle from its vertices' lists.
                    for (var corner = 0; corner < 3; corner++)
                    {
                        var vertex = indices[(current * 3) + corner];
                        var start = offsets[vertex];
                        var size = counts[vertex];
                        for (var index = 0; index < size; index++)
                        {
                            if (adjacency[start + index] == current)
                            {
                                adjacency[start + index] = adjacency[start + size - 1];
                                counts[vertex]--;
                                break;
                            }
                        }
                    }

                    // Re-score the vertices that moved in the cache and pick the best triangle among theirs.
                    var best = -1;
                    var bestScore = 0f;
                    for (var index = 0; index < cacheWrite; index++)
                    {
                        var vertex = cache[index];
                        var live = counts[vertex];
                        if (live == 0)
                        {
                            continue;
                        }

                        var score = Score(index >= CacheSize ? -1 : index, live);
                        var difference = score - vertexScores[vertex];
                        vertexScores[vertex] = score;
                        var start = offsets[vertex];
                        for (var neighbor = 0; neighbor < live; neighbor++)
                        {
                            var face = adjacency[start + neighbor];
                            var faceScore = triangleScores[face] + difference;
                            if (bestScore < faceScore)
                            {
                                best = face;
                                bestScore = faceScore;
                            }

                            triangleScores[face] = faceScore;
                        }
                    }

                    current = best;
                    if (current < 0)
                    {
                        // Dead end: continue with the next unemitted triangle in input order.
                        while (inputCursor < faceCount && emitted[inputCursor] == true)
                        {
                            inputCursor++;
                        }

                        current = inputCursor < faceCount ? inputCursor : -1;
                    }
                }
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

        private static float Score(int cachePosition, int liveTriangles)
        {
            return s_cacheScores[1 + cachePosition] + s_liveScores[Math.Min(liveTriangles, ValenceMaximum)];
        }
    }
}
