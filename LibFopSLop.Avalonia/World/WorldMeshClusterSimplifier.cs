using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Lite mode's avatar geometry reduction: vertex clustering driven by the size of a pixel. This is not an
    /// official-viewer behaviour; the official viewer only has the creator's four mesh LODs.
    /// <para>
    /// Worn mesh is routinely modelled far below pixel size (a body at 6 m measured about 100 triangles per covered
    /// pixel), and on a low-end GPU avatar cost is the number of triangles submitted. Vertices of one attachment
    /// that fall in the same grid cell, where a cell is about one and a half pixels at the avatar's distance, become
    /// one vertex at their mean position; triangles that lose a corner that way disappear. Meshes that are already
    /// coarser than a cell pass through unchanged, so the reduction lands only where the detail could not be seen.
    /// </para>
    /// <para>
    /// Rules that keep the result looking like the original:
    /// </para>
    /// <list type="bullet">
    /// <item>Only connected geometry merges. Vertices are welded by exact position and grouped into connected
    /// components first, so a jacket over a shirt in the same mesh, or lashes over a face, stay separate layers
    /// instead of collapsing onto each other.</item>
    /// <item>A component that would lose more than <see cref="MinimumAreaRetained"/> of its surface is thinner than
    /// a cell somewhere (hair strands, lashes, straps). It is retried with cells of half and a quarter the size and
    /// kept whole if it still collapses.</item>
    /// <item>A collapsing component that is only a few cells across (a bead, a gem, a chain link: a few pixels on
    /// screen) is replaced by a box, or a tetrahedron below one cell, in its bounds, with its own colour and skin.</item>
    /// <item>Positions are shared by everything in a cell of one component, while texture coordinates, normals and
    /// faces only merge when they are close (same face, same normal octant, same eighth of the texture), so texture
    /// seams and hard edges do not smear and no cracks open along them.</item>
    /// </list>
    /// </summary>
    public static class WorldMeshClusterSimplifier
    {
        /// <summary>Smallest cell that is worth clustering with; finer than this leaves the mesh untouched.</summary>
        public const float MinimumCell = 0.004f;

        /// <summary>Largest cell: beyond it avatars are impostor cards anyway.</summary>
        public const float MaximumCell = 0.12f;

        /// <summary>Ratio between consecutive tiers' cell sizes.</summary>
        public const float TierStep = 1.5f;

        /// <summary>Highest tier (<see cref="MinimumCell"/> * <see cref="TierStep"/>^(tier-1) reaches <see cref="MaximumCell"/>).</summary>
        public const int MaximumTier = 9;

        /// <summary>A connected component is refined or kept whole when clustering leaves less than this share of its area.</summary>
        public const float MinimumAreaRetained = 0.7f;

        /// <summary>Ranges below this many triangles are not worth the pass.</summary>
        public const int MinimumTriangles = 64;

        private const float UvCellsPerUnit = 8f;

        /// <summary>How far past a tier's range the selection holds on to the current tier, in tiers.</summary>
        private const float Band = 0.2f;

        private const byte ActionCluster = 0;
        private const byte ActionKeep = 1;
        private const byte ActionBox = 2;
        private const byte ActionTetrahedron = 3;

        /// <summary>A collapsing component is retried with cells halved this many times before it is kept whole.</summary>
        private const int MaximumRefinement = 2;

        /// <summary>A collapsing component at most this many cells across becomes a box (a tetrahedron below one cell).</summary>
        private const float ProxyCells = 2.5f;

        private static long s_trianglesIn;
        private static long s_trianglesOut;
        private static long s_verticesIn;
        private static long s_verticesOut;
        private static long s_rangesSimplified;
        private static long s_rangesUnchanged;
        private static long s_trianglesUnchanged;
        private static long s_componentsKept;
        private static long s_trianglesKept;
        private static long s_componentsProxied;
        private static long s_trianglesRefined;
        private static long s_trianglesProxy;
        private static long s_ticks;

        /// <summary>Zeroes <see cref="Totals"/> (diagnostics: measure one rebuild).</summary>
        public static void ResetTotals()
        {
            s_trianglesIn = s_trianglesOut = s_verticesIn = s_verticesOut = 0;
            s_rangesSimplified = s_rangesUnchanged = s_trianglesUnchanged = 0;
            s_componentsKept = s_trianglesKept = s_componentsProxied = 0;
            s_trianglesRefined = s_trianglesProxy = s_ticks = 0;
        }

        /// <summary>Totals since start.</summary>
        public static WorldMeshSimplifierTotals Totals => new(
            Interlocked.Read(ref s_trianglesIn),
            Interlocked.Read(ref s_trianglesOut),
            Interlocked.Read(ref s_verticesIn),
            Interlocked.Read(ref s_verticesOut),
            Interlocked.Read(ref s_rangesSimplified),
            Interlocked.Read(ref s_rangesUnchanged),
            Interlocked.Read(ref s_trianglesUnchanged),
            Interlocked.Read(ref s_componentsKept),
            Interlocked.Read(ref s_trianglesKept),
            Interlocked.Read(ref s_componentsProxied),
            Interlocked.Read(ref s_trianglesProxy),
            Interlocked.Read(ref s_trianglesRefined),
            Interlocked.Read(ref s_ticks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);

        /// <summary>Cell size in metres of a tier; tier 0 is "do not simplify".</summary>
        public static float CellSize(int tier)
        {
            return tier <= 0 ? 0f : MathF.Min(MaximumCell, MinimumCell * MathF.Pow(TierStep, Math.Min(tier, MaximumTier) - 1));
        }

        /// <summary>
        /// The tier whose cell is nearest <paramref name="cell"/> metres (within about a fifth either way).
        /// <paramref name="currentTier"/> (or -1) adds a band so an avatar standing on a boundary does not rebuild.
        /// </summary>
        public static int SelectTier(float cell, int currentTier = -1)
        {
            if (float.IsFinite(cell) == false || cell < MinimumCell)
            {
                // Hold tier 1 until clearly below it.
                return currentTier == 1 && cell >= MinimumCell * 0.85f ? 1 : 0;
            }

            var exact = 1f + (MathF.Log(cell / MinimumCell) / MathF.Log(TierStep));
            var tier = Math.Clamp((int)MathF.Floor(exact + 0.5f), 1, MaximumTier);
            if (currentTier >= 1 && currentTier != tier && MathF.Abs(exact - currentTier) < 0.5f + Band)
            {
                // Still within the band around the current tier's range.
                return Math.Min(currentTier, MaximumTier);
            }

            return tier;
        }

        /// <summary>
        /// Clusters the triangle list <paramref name="indices"/> (values are <paramref name="vertexBase"/> + an index
        /// into <paramref name="vertices"/>) in place. <paramref name="cell"/> is in the units of the vertex
        /// positions. Returns false, leaving everything untouched, when the range is too small, malformed or would
        /// not shrink by at least a tenth. On true the first <paramref name="vertexCount"/> vertices and skins and
        /// the first <paramref name="indexCount"/> indices hold the result.
        /// </summary>
        public static bool Simplify(
            Span<WorldVertex> vertices,
            Span<WorldVertexSkin> skins,
            Span<uint> indices,
            uint vertexBase,
            float cell,
            out int vertexCount,
            out int indexCount)
        {
            vertexCount = vertices.Length;
            indexCount = indices.Length;
            var sourceVertices = vertices.Length;
            var triangleCount = indices.Length / 3;
            if (cell <= 0f
                || float.IsFinite(cell) == false
                || triangleCount < MinimumTriangles
                || sourceVertices < 3
                || skins.Length != sourceVertices
                || indices.Length % 3 != 0)
            {
                return false;
            }

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var ints = ArrayPool<int>.Shared;
            var floats = ArrayPool<float>.Shared;
            var component = ints.Rent(sourceVertices);
            var parent = ints.Rent(sourceVertices);
            var positionCluster = ints.Rent(sourceVertices);
            var outputVertex = ints.Rent(sourceVertices);
            var clusterCount = ints.Rent(sourceVertices);
            var componentOutput = ints.Rent(sourceVertices);
            var componentTriangles = ints.Rent(sourceVertices);
            var clusterSum = floats.Rent(sourceVertices * 3);
            var areaBefore = floats.Rent(sourceVertices);
            var areaAfter = floats.Rent(sourceVertices);
            var boundsMin = floats.Rent(sourceVertices * 3);
            var boundsMax = floats.Rent(sourceVertices * 3);
            var action = ArrayPool<byte>.Shared.Rent(sourceVertices);
            var level = ArrayPool<byte>.Shared.Rent(sourceVertices);
            int[]? subRepresentative = null;
            int[]? subCluster = null;
            int[]? subCount = null;
            int[]? subOutput = null;
            float[]? subSum = null;
            float[]? subBest = null;
            uint[]? outIndices = null;
            WorldVertex[]? outVertices = null;
            WorldVertexSkin[]? outSkins = null;
            var welds = new PairMap(sourceVertices);
            var clusters = new PairMap(sourceVertices);
            var subs = new PairMap(sourceVertices);
            var emitted = new PairMap(triangleCount);
            try
            {
                // Bounds, and a guard against non-finite or out-of-range input.
                var minimum = new Vector3(float.MaxValue);
                var maximum = new Vector3(float.MinValue);
                for (var index = 0; index < sourceVertices; index++)
                {
                    var position = vertices[index].Position;
                    minimum = Vector3.Min(minimum, position);
                    maximum = Vector3.Max(maximum, position);
                }

                var extent = maximum - minimum;
                if (float.IsFinite(extent.X + extent.Y + extent.Z) == false
                    || MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) / cell > 200_000f)
                {
                    return false;
                }

                for (var index = 0; index < indices.Length; index++)
                {
                    if (indices[index] - vertexBase >= (uint)sourceVertices)
                    {
                        return false;
                    }
                }

                // 1. Weld by exact position and union welded vertices that share a triangle: connected components.
                for (var index = 0; index < sourceVertices; index++)
                {
                    var position = vertices[index].Position;
                    var key1 = ((long)BitConverter.SingleToInt32Bits(position.X) << 32) | (uint)BitConverter.SingleToInt32Bits(position.Y);
                    component[index] = welds.GetOrAdd(key1, BitConverter.SingleToInt32Bits(position.Z), index);
                    parent[index] = index;
                }

                for (var index = 0; index < indices.Length; index += 3)
                {
                    var a = Find(parent, component[indices[index] - vertexBase]);
                    var b = Find(parent, component[indices[index + 1] - vertexBase]);
                    if (b != a)
                    {
                        parent[b] = a;
                    }

                    var c = Find(parent, component[indices[index + 2] - vertexBase]);
                    if (c != a)
                    {
                        parent[c] = a;
                    }
                }

                // Per component (indexed by its root vertex): bounds, triangle count and original area.
                for (var index = 0; index < sourceVertices; index++)
                {
                    action[index] = ActionCluster;
                    level[index] = 0;
                    areaBefore[index] = 0f;
                    componentOutput[index] = -1;
                    componentTriangles[index] = 0;
                }

                boundsMin.AsSpan(0, sourceVertices * 3).Fill(float.MaxValue);
                boundsMax.AsSpan(0, sourceVertices * 3).Fill(float.MinValue);
                for (var index = 0; index < sourceVertices; index++)
                {
                    var root = Find(parent, component[index]);
                    component[index] = root;
                    var position = vertices[index].Position;
                    boundsMin[root * 3] = MathF.Min(boundsMin[root * 3], position.X);
                    boundsMin[(root * 3) + 1] = MathF.Min(boundsMin[(root * 3) + 1], position.Y);
                    boundsMin[(root * 3) + 2] = MathF.Min(boundsMin[(root * 3) + 2], position.Z);
                    boundsMax[root * 3] = MathF.Max(boundsMax[root * 3], position.X);
                    boundsMax[(root * 3) + 1] = MathF.Max(boundsMax[(root * 3) + 1], position.Y);
                    boundsMax[(root * 3) + 2] = MathF.Max(boundsMax[(root * 3) + 2], position.Z);
                }

                for (var index = 0; index < indices.Length; index += 3)
                {
                    var a = (int)(indices[index] - vertexBase);
                    var root = component[a];
                    componentTriangles[root]++;
                    areaBefore[root] += TriangleArea(
                        vertices[a].Position,
                        vertices[(int)(indices[index + 1] - vertexBase)].Position,
                        vertices[(int)(indices[index + 2] - vertexBase)].Position);
                }

                // 2. Position clusters: (component, grid cell), each holding the mean of its members. A component
                // that loses too much area is retried with cells of half and a quarter the size, turned into a
                // proxy when it is only a few cells big, or else kept whole.
                var inverseCell = 1f / cell;
                var clusterTotal = 0;
                var keptComponents = 0;
                var proxyComponents = 0;
                var proxyTriangles = 0;
                for (var pass = 0; pass <= MaximumRefinement; pass++)
                {
                    clusters.Clear();
                    clusterTotal = 0;
                    for (var index = 0; index < sourceVertices; index++)
                    {
                        var root = component[index];
                        if (action[root] != ActionCluster)
                        {
                            positionCluster[index] = -1;
                            continue;
                        }

                        var position = vertices[index].Position;
                        var scale = inverseCell * (1 << level[root]);
                        var cx = (long)((position.X - minimum.X) * scale);
                        var cy = (long)((position.Y - minimum.Y) * scale);
                        var cz = (long)((position.Z - minimum.Z) * scale);
                        var cluster = clusters.GetOrAdd((cx << 42) | (cy << 21) | cz, root, clusterTotal);
                        if (cluster == clusterTotal)
                        {
                            clusterSum[cluster * 3] = 0f;
                            clusterSum[(cluster * 3) + 1] = 0f;
                            clusterSum[(cluster * 3) + 2] = 0f;
                            clusterCount[cluster] = 0;
                            clusterTotal++;
                        }

                        clusterSum[cluster * 3] += position.X;
                        clusterSum[(cluster * 3) + 1] += position.Y;
                        clusterSum[(cluster * 3) + 2] += position.Z;
                        clusterCount[cluster]++;
                        positionCluster[index] = cluster;
                    }

                    for (var cluster = 0; cluster < clusterTotal; cluster++)
                    {
                        var scale = 1f / clusterCount[cluster];
                        clusterSum[cluster * 3] *= scale;
                        clusterSum[(cluster * 3) + 1] *= scale;
                        clusterSum[(cluster * 3) + 2] *= scale;
                    }

                    Array.Clear(areaAfter, 0, sourceVertices);
                    for (var index = 0; index < indices.Length; index += 3)
                    {
                        var a = (int)(indices[index] - vertexBase);
                        var ca = positionCluster[a];
                        if (ca < 0)
                        {
                            continue;
                        }

                        var cb = positionCluster[indices[index + 1] - vertexBase];
                        var cc = positionCluster[indices[index + 2] - vertexBase];
                        if (ca != cb && cb != cc && ca != cc)
                        {
                            areaAfter[component[a]] += TriangleArea(Mean(clusterSum, ca), Mean(clusterSum, cb), Mean(clusterSum, cc));
                        }
                    }

                    var refined = false;
                    for (var root = 0; root < sourceVertices; root++)
                    {
                        if (component[root] != root
                            || action[root] != ActionCluster
                            || level[root] != pass
                            || areaBefore[root] <= 0f
                            || areaAfter[root] >= areaBefore[root] * MinimumAreaRetained)
                        {
                            continue;
                        }

                        var size = MathF.Max(
                            boundsMax[root * 3] - boundsMin[root * 3],
                            MathF.Max(boundsMax[(root * 3) + 1] - boundsMin[(root * 3) + 1], boundsMax[(root * 3) + 2] - boundsMin[(root * 3) + 2]));
                        if (pass == 0 && size <= cell && componentTriangles[root] > 4)
                        {
                            // Smaller than a cell: four triangles stand in for it.
                            action[root] = ActionTetrahedron;
                            proxyComponents++;
                            proxyTriangles += 4;
                        }
                        else if (pass == 0 && size <= cell * ProxyCells && componentTriangles[root] > 12)
                        {
                            // A few pixels big at most: a box in its bounds.
                            action[root] = ActionBox;
                            proxyComponents++;
                            proxyTriangles += 12;
                        }
                        else if (pass < MaximumRefinement && size > cell * ProxyCells)
                        {
                            level[root] = (byte)(pass + 1);
                            refined = true;
                        }
                        else
                        {
                            action[root] = ActionKeep;
                            keptComponents++;
                        }
                    }

                    if (refined == false)
                    {
                        break;
                    }
                }

                var survivors = proxyTriangles;
                var keptTriangles = 0;
                for (var index = 0; index < indices.Length; index += 3)
                {
                    var a = (int)(indices[index] - vertexBase);
                    var kind = action[component[a]];
                    if (kind == ActionKeep)
                    {
                        keptTriangles++;
                        survivors++;
                    }
                    else if (kind == ActionCluster)
                    {
                        var ca = positionCluster[a];
                        var cb = positionCluster[indices[index + 1] - vertexBase];
                        var cc = positionCluster[indices[index + 2] - vertexBase];
                        if (ca != cb && cb != cc && ca != cc)
                        {
                            survivors++;
                        }
                    }
                }

                if (survivors > triangleCount - (triangleCount / 10))
                {
                    Interlocked.Increment(ref s_rangesUnchanged);
                    Interlocked.Add(ref s_trianglesUnchanged, triangleCount);
                    return false;
                }

                // 3. Output vertices of clustered components: one per (position cluster, face, normal octant,
                // texture cell) with summed normals and coordinates and the skin of the member nearest the mean.
                subCluster = ints.Rent(sourceVertices);
                subRepresentative = ints.Rent(sourceVertices);
                subCount = ints.Rent(sourceVertices);
                subOutput = ints.Rent(sourceVertices);
                subSum = floats.Rent(sourceVertices * 5);
                subBest = floats.Rent(sourceVertices);
                var subTotal = 0;
                for (var index = 0; index < sourceVertices; index++)
                {
                    var cluster = positionCluster[index];
                    if (cluster < 0 || action[component[index]] != ActionCluster)
                    {
                        // Not clustered, or its component is kept whole or drawn as a proxy. A kept component
                        // still has the clusters of the last pass that tried it; left with a sub index here,
                        // the emit loop took that for an already written vertex and never copied the vertex.
                        outputVertex[index] = -1;
                        continue;
                    }

                    ref readonly var vertex = ref vertices[index];
                    var normal = vertex.Normal;
                    var octant = (normal.X < 0f ? 1 : 0) | (normal.Y < 0f ? 2 : 0) | (normal.Z < 0f ? 4 : 0);
                    var u = (long)Math.Clamp(MathF.Floor(vertex.TextureCoordinate.X * UvCellsPerUnit), -30000f, 30000f) & 0xFFFF;
                    var v = (long)Math.Clamp(MathF.Floor(vertex.TextureCoordinate.Y * UvCellsPerUnit), -30000f, 30000f) & 0xFFFF;
                    var sub = subs.GetOrAdd(
                        ((long)cluster << 32) | (uint)vertex.MaterialSlot,
                        (uint)octant | (u << 8) | (v << 24),
                        subTotal);
                    if (sub == subTotal)
                    {
                        subCluster[sub] = cluster;
                        subRepresentative[sub] = index;
                        subCount[sub] = 0;
                        subBest[sub] = float.MaxValue;
                        subSum.AsSpan(sub * 5, 5).Clear();
                        subTotal++;
                    }

                    subSum[sub * 5] += normal.X;
                    subSum[(sub * 5) + 1] += normal.Y;
                    subSum[(sub * 5) + 2] += normal.Z;
                    subSum[(sub * 5) + 3] += vertex.TextureCoordinate.X;
                    subSum[(sub * 5) + 4] += vertex.TextureCoordinate.Y;
                    subCount[sub]++;
                    var distance = Vector3.DistanceSquared(vertex.Position, Mean(clusterSum, cluster));
                    if (distance < subBest[sub])
                    {
                        subBest[sub] = distance;
                        subRepresentative[sub] = index;
                    }

                    outputVertex[index] = sub;
                }

                // 4. Emit, in source order so the vertex-cache order of the survivors carries over. A proxy takes
                // the place of its component's first triangle.
                outVertices = ArrayPool<WorldVertex>.Shared.Rent(sourceVertices);
                outSkins = ArrayPool<WorldVertexSkin>.Shared.Rent(sourceVertices);
                outIndices = ArrayPool<uint>.Shared.Rent(indices.Length);
                subOutput.AsSpan(0, subTotal).Fill(-1);
                var written = 0;
                var writeIndex = 0;
                var refinedTriangles = 0;
                Span<int> corner = stackalloc int[3];
                for (var index = 0; index < indices.Length; index += 3)
                {
                    var a = (int)(indices[index] - vertexBase);
                    var b = (int)(indices[index + 1] - vertexBase);
                    var c = (int)(indices[index + 2] - vertexBase);
                    var root = component[a];
                    var kind = action[root];
                    if (kind == ActionBox || kind == ActionTetrahedron)
                    {
                        if (componentOutput[root] >= 0)
                        {
                            continue;
                        }

                        var proxyVertices = kind == ActionBox ? 8 : 4;
                        var proxyIndices = kind == ActionBox ? 36 : 12;
                        componentOutput[root] = written;
                        if (written + proxyVertices > sourceVertices || writeIndex + proxyIndices > indices.Length)
                        {
                            // Only reachable with degenerate input (more proxies than source vertices).
                            continue;
                        }

                        WriteProxy(
                            kind == ActionBox,
                            vertices[a],
                            skins[a],
                            new Vector3(boundsMin[root * 3], boundsMin[(root * 3) + 1], boundsMin[(root * 3) + 2]),
                            new Vector3(boundsMax[root * 3], boundsMax[(root * 3) + 1], boundsMax[(root * 3) + 2]),
                            outVertices.AsSpan(written, proxyVertices),
                            outSkins.AsSpan(written, proxyVertices),
                            outIndices.AsSpan(writeIndex, proxyIndices),
                            vertexBase + (uint)written);
                        written += proxyVertices;
                        writeIndex += proxyIndices;
                        continue;
                    }

                    var whole = kind == ActionKeep;
                    if (whole == false)
                    {
                        var ca = positionCluster[a];
                        var cb = positionCluster[b];
                        var cc = positionCluster[c];
                        if (ca == cb || cb == cc || ca == cc)
                        {
                            continue;
                        }
                    }

                    corner[0] = a;
                    corner[1] = b;
                    corner[2] = c;
                    for (var k = 0; k < 3; k++)
                    {
                        var source = corner[k];
                        if (whole == true)
                        {
                            // -1: not emitted yet; -2 - n: emitted as output vertex n.
                            if (outputVertex[source] == -1)
                            {
                                outVertices[written] = vertices[source];
                                outSkins[written] = skins[source];
                                outputVertex[source] = -2 - written;
                                written++;
                            }

                            corner[k] = -2 - outputVertex[source];
                            continue;
                        }

                        var sub = outputVertex[source];
                        if (subOutput[sub] < 0)
                        {
                            var representative = subRepresentative[sub];
                            var scale = 1f / subCount[sub];
                            var normal = new Vector3(subSum[sub * 5], subSum[(sub * 5) + 1], subSum[(sub * 5) + 2]);
                            var length = normal.Length();
                            outVertices[written] = vertices[representative] with
                            {
                                Position = Mean(clusterSum, subCluster[sub]),
                                Normal = length > 1e-6f ? normal / length : vertices[representative].Normal,
                                TextureCoordinate = new Vector2(subSum[(sub * 5) + 3] * scale, subSum[(sub * 5) + 4] * scale),
                            };
                            outSkins[written] = skins[representative];
                            subOutput[sub] = written;
                            written++;
                        }

                        corner[k] = subOutput[sub];
                    }

                    if (whole == false)
                    {
                        // Layers that folded onto the same clusters would draw the same triangle twice.
                        int first = corner[0], second = corner[1], third = corner[2];
                        if (second < first && second < third)
                        {
                            (first, second, third) = (second, third, first);
                        }
                        else if (third < first && third < second)
                        {
                            (first, second, third) = (third, first, second);
                        }

                        var ordinal = index / 3;
                        if (emitted.GetOrAdd(((long)first << 32) | (uint)second, third, ordinal) != ordinal)
                        {
                            continue;
                        }
                    }

                    if (whole == false && level[root] != 0)
                    {
                        refinedTriangles++;
                    }

                    outIndices[writeIndex] = vertexBase + (uint)corner[0];
                    outIndices[writeIndex + 1] = vertexBase + (uint)corner[1];
                    outIndices[writeIndex + 2] = vertexBase + (uint)corner[2];
                    writeIndex += 3;
                }

                outVertices.AsSpan(0, written).CopyTo(vertices);
                outSkins.AsSpan(0, written).CopyTo(skins);
                outIndices.AsSpan(0, writeIndex).CopyTo(indices);
                vertexCount = written;
                indexCount = writeIndex;
                Interlocked.Add(ref s_trianglesIn, triangleCount);
                Interlocked.Add(ref s_trianglesOut, writeIndex / 3);
                Interlocked.Add(ref s_verticesIn, sourceVertices);
                Interlocked.Add(ref s_verticesOut, written);
                Interlocked.Add(ref s_componentsKept, keptComponents);
                Interlocked.Add(ref s_trianglesKept, keptTriangles);
                Interlocked.Add(ref s_componentsProxied, proxyComponents);
                Interlocked.Add(ref s_trianglesProxy, proxyTriangles);
                Interlocked.Add(ref s_trianglesRefined, refinedTriangles);
                Interlocked.Increment(ref s_rangesSimplified);
                return true;
            }
            finally
            {
                welds.Dispose();
                clusters.Dispose();
                subs.Dispose();
                emitted.Dispose();
                ints.Return(component);
                ints.Return(parent);
                ints.Return(positionCluster);
                ints.Return(outputVertex);
                ints.Return(clusterCount);
                ints.Return(componentOutput);
                ints.Return(componentTriangles);
                floats.Return(clusterSum);
                floats.Return(areaBefore);
                floats.Return(areaAfter);
                floats.Return(boundsMin);
                floats.Return(boundsMax);
                ArrayPool<byte>.Shared.Return(action);
                ArrayPool<byte>.Shared.Return(level);
                Return(ints, subRepresentative);
                Return(ints, subCluster);
                Return(ints, subCount);
                Return(ints, subOutput);
                Return(floats, subSum);
                Return(floats, subBest);
                Return(ArrayPool<uint>.Shared, outIndices);
                if (outVertices is not null)
                {
                    ArrayPool<WorldVertex>.Shared.Return(outVertices);
                }

                if (outSkins is not null)
                {
                    ArrayPool<WorldVertexSkin>.Shared.Return(outSkins);
                }

                Interlocked.Add(ref s_ticks, System.Diagnostics.Stopwatch.GetTimestamp() - started);
            }
        }

        // Box corners by bit (x, y, z) and its 12 triangles; the tetrahedron uses four alternate corners of the
        // same box. WriteProxy fixes the winding.
        private static ReadOnlySpan<byte> BoxTriangles =>
        [
            0, 2, 3, 0, 3, 1,
            4, 5, 7, 4, 7, 6,
            0, 1, 5, 0, 5, 4,
            2, 6, 7, 2, 7, 3,
            0, 4, 6, 0, 6, 2,
            1, 3, 7, 1, 7, 5,
        ];

        private static ReadOnlySpan<byte> TetrahedronCorners => [0, 3, 5, 6];

        private static ReadOnlySpan<byte> TetrahedronTriangles => [0, 1, 2, 0, 3, 1, 0, 2, 3, 1, 3, 2];

        private static void WriteProxy(
            bool box,
            in WorldVertex template,
            in WorldVertexSkin skin,
            Vector3 minimum,
            Vector3 maximum,
            Span<WorldVertex> vertices,
            Span<WorldVertexSkin> skins,
            Span<uint> indices,
            uint firstVertex)
        {
            var center = (minimum + maximum) * 0.5f;
            for (var index = 0; index < vertices.Length; index++)
            {
                var bits = box ? index : TetrahedronCorners[index];
                var position = new Vector3(
                    (bits & 1) != 0 ? maximum.X : minimum.X,
                    (bits & 2) != 0 ? maximum.Y : minimum.Y,
                    (bits & 4) != 0 ? maximum.Z : minimum.Z);
                var outward = position - center;
                var length = outward.Length();
                vertices[index] = template with
                {
                    Position = position,
                    Normal = length > 1e-9f ? outward / length : template.Normal,
                };
                skins[index] = skin;
            }

            var triangles = box ? BoxTriangles : TetrahedronTriangles;
            for (var index = 0; index < triangles.Length; index += 3)
            {
                // Wind every triangle so its normal points away from the centre.
                uint a = triangles[index];
                uint b = triangles[index + 1];
                uint c = triangles[index + 2];
                var pa = vertices[(int)a].Position;
                var pb = vertices[(int)b].Position;
                var pc = vertices[(int)c].Position;
                var faceNormal = Vector3.Cross(pb - pa, pc - pa);
                var faceCenter = (pa + pb + pc) / 3f;
                if (Vector3.Dot(faceNormal, faceCenter - center) < 0f)
                {
                    (b, c) = (c, b);
                }

                indices[index] = firstVertex + a;
                indices[index + 1] = firstVertex + b;
                indices[index + 2] = firstVertex + c;
            }
        }

        private static void Return<T>(ArrayPool<T> pool, T[]? array)
        {
            if (array is not null)
            {
                pool.Return(array);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector3 Mean(float[] sums, int cluster)
        {
            return new Vector3(sums[cluster * 3], sums[(cluster * 3) + 1], sums[(cluster * 3) + 2]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float TriangleArea(Vector3 a, Vector3 b, Vector3 c)
        {
            return Vector3.Cross(b - a, c - a).Length() * 0.5f;
        }

        private static int Find(int[] parent, int index)
        {
            var root = index;
            while (parent[root] != root)
            {
                root = parent[root];
            }

            while (parent[index] != root)
            {
                var next = parent[index];
                parent[index] = root;
                index = next;
            }

            return root;
        }

        /// <summary>Open-addressing map from a pair of 64-bit keys to a non-negative int, on pooled arrays.</summary>
        private readonly struct PairMap : IDisposable
        {
            private readonly long[] _keys1;
            private readonly long[] _keys2;
            private readonly int[] _values;
            private readonly int _mask;

            public PairMap(int capacity)
            {
                var size = 16;
                while (size < capacity * 2)
                {
                    size <<= 1;
                }

                _mask = size - 1;
                _keys1 = ArrayPool<long>.Shared.Rent(size);
                _keys2 = ArrayPool<long>.Shared.Rent(size);
                _values = ArrayPool<int>.Shared.Rent(size);
                Clear();
            }

            public void Clear()
            {
                _values.AsSpan(0, _mask + 1).Fill(-1);
            }

            /// <summary>Returns the stored value for the key, storing and returning <paramref name="value"/> when it is new.</summary>
            public int GetOrAdd(long key1, long key2, int value)
            {
                var hash = (ulong)key1 * 0x9E3779B97F4A7C15UL;
                hash ^= ((ulong)key2 + 0xC2B2AE3D27D4EB4FUL) * 0xFF51AFD7ED558CCDUL;
                hash ^= hash >> 29;
                var slot = (int)(hash & (uint)_mask);
                while (true)
                {
                    var stored = _values[slot];
                    if (stored < 0)
                    {
                        _keys1[slot] = key1;
                        _keys2[slot] = key2;
                        _values[slot] = value;
                        return value;
                    }

                    if (_keys1[slot] == key1 && _keys2[slot] == key2)
                    {
                        return stored;
                    }

                    slot = (slot + 1) & _mask;
                }
            }

            public void Dispose()
            {
                ArrayPool<long>.Shared.Return(_keys1);
                ArrayPool<long>.Shared.Return(_keys2);
                ArrayPool<int>.Shared.Return(_values);
            }
        }
    }

    /// <summary>
    /// <see cref="WorldMeshClusterSimplifier"/> counters: triangles and vertices of the ranges it reduced before and
    /// after, ranges and triangles it left alone because they would not shrink, components kept whole (thin
    /// geometry) with their triangles, components replaced by proxies with the proxies' triangles, output triangles
    /// of components clustered with a finer cell than asked for, and the time spent.
    /// </summary>
    public readonly record struct WorldMeshSimplifierTotals(
        long TrianglesIn,
        long TrianglesOut,
        long VerticesIn,
        long VerticesOut,
        long RangesSimplified,
        long RangesUnchanged,
        long TrianglesUnchanged,
        long ComponentsKept,
        long TrianglesKept,
        long ComponentsProxied,
        long TrianglesProxy,
        long TrianglesRefined,
        double Milliseconds);
}
