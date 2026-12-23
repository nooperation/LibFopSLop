using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    internal static class WorldFoliageMeshBuilder
    {
        private static readonly int[] s_treeLodSlices = [10, 5, 4, 3];
        private const int MaximumCachedSlices = 32;
        private static readonly (float[] Cos, float[] Sin, float[] U)[] s_sliceTables = BuildSliceTables(MaximumCachedSlices);
        private const int MaximumGrassTemplates = 1024;
        private static readonly Lock s_grassTemplateGate = new();
        private static readonly Dictionary<GrassTemplateKey, GrassBlade[]> s_grassTemplates = [];
        private static long s_grassTemplateHits;
        private static long s_grassTemplateMisses;

        internal static long GrassTemplateHits
        {
            get
            {
                lock (s_grassTemplateGate)
                {
                    return s_grassTemplateHits;
                }
            }
        }

        internal static long GrassTemplateMisses
        {
            get
            {
                lock (s_grassTemplateGate)
                {
                    return s_grassTemplateMisses;
                }
            }
        }

        internal static int GrassTemplateCount
        {
            get
            {
                lock (s_grassTemplateGate)
                {
                    return s_grassTemplates.Count;
                }
            }
        }

        private static (float[] Cos, float[] Sin, float[] U)[] BuildSliceTables(int maximumSlices)
        {
            var tables = new (float[] Cos, float[] Sin, float[] U)[maximumSlices + 1];
            for (var slices = 1; slices <= maximumSlices; slices++)
            {
                var cosines = new float[slices];
                var sines = new float[slices];
                var uCoordinates = new float[slices];
                for (var column = 0; column < slices; column++)
                {
                    var angle = column == slices - 1 ? 0f : column * 360f / (slices - 1);
                    var radians = angle * MathF.PI / 180f;
                    cosines[column] = MathF.Cos(radians);
                    sines[column] = MathF.Sin(radians);
                    uCoordinates[column] = column == slices - 1 ? 0.49f : (angle / 360f) * 0.5f;
                }

                tables[slices] = (cosines, sines, uCoordinates);
            }

            return tables;
        }

        /// <summary>
        /// The official default of <c>RenderTreeLODFactor</c> (settings.xml); the graphics presets set
        /// 0 (low), 0.5 (mid to ultra) or 1.0.
        /// </summary>
        public const float DefaultTreeLodFactor = 0.5f;

        private static float s_renderTreeLodFactor = DefaultTreeLodFactor;

        /// <summary>
        /// RenderTreeLODFactor as the current graphics tier sets it (<see cref="QualityTreeLodFactor"/>), published by
        /// the viewport when its quality level changes.
        /// </summary>
        public static float RenderTreeLodFactor
        {
            get => Volatile.Read(ref s_renderTreeLodFactor);
            set => Volatile.Write(ref s_renderTreeLodFactor, float.IsFinite(value) ? Math.Clamp(value, 0f, 4f) : DefaultTreeLodFactor);
        }

        /// <summary>Bits of a tree LOD value that hold the official trunk level (0-3); the rest is the leaf thinning level.</summary>
        public const int TreeTrunkLodMask = 3;

        /// <summary>Highest leaf thinning level: one leaf card set in four is kept.</summary>
        public const int MaximumLeafThinning = 3;

        /// <summary>Diagnostics only: trunk and branches without any leaves, to bound what leaves cost.</summary>
        public const int NoLeaves = 7;

        /// <summary>
        /// <see cref="LiteLeafThinning"/> value: thin by size on screen like 0, but sparse trees too (the second
        /// stage, when the scene detail level is already down).
        /// </summary>
        public const int ThinEveryTreeBySize = 8;

        private static int s_liteLeafThinning = -1;

        /// <summary>
        /// Lite mode (not an official behaviour): leaf card sets are thinned out, every card that stays keeping its
        /// official size and place. Tree leaves are alpha-masked cards stacked tens of layers deep, none of them in
        /// the depth pre-pass, so their cost is fill, not triangles. -1 (default) is off; <c>liteMode leafThinning=</c>
        /// sets 0 for the choice by size on screen (<see cref="SelectLeafThinning"/>), a pinned level (1 keeps one
        /// set in two, 2 one in three, 3 one in four) or <see cref="NoLeaves"/>.
        /// </summary>
        public static int LiteLeafThinning
        {
            get => Volatile.Read(ref s_liteLeafThinning);
            set => Volatile.Write(ref s_liteLeafThinning, value);
        }

        /// <summary>A tree LOD value carrying the trunk level and a leaf thinning level, as the cell cache keys it.</summary>
        public static int PackTreeLod(int trunkLod, int thinning)
        {
            return Math.Clamp(trunkLod, 0, TreeTrunkLodMask) | (Math.Max(0, thinning) << 2);
        }

        /// <summary>Apparent size (height over distance) above which a lite tree is thinned least.</summary>
        public const float LeafThinningNear = 1.0f;

        /// <summary>Apparent size below which a lite tree is thinned most.</summary>
        public const float LeafThinningFar = 0.3f;

        /// <summary>
        /// A tree with fewer leaf card sets than this keeps all of them when thinning goes by size: its sets do
        /// not overlap enough to hide the gaps (potted plants and saplings looked bare), and there is little fill
        /// to save on it.
        /// </summary>
        public const int LeafThinningMinimumSets = 48;

        /// <summary>
        /// Number of leaf card sets the generator gives a species: one per child branch at every branch tip
        /// (the recursion of <see cref="AddBranch"/> without the geometry).
        /// </summary>
        public static int CountLeafSets(in WorldTreeSpecies species)
        {
            return CountLeafSets(Math.Clamp(species.Depth, 0, 12), Math.Clamp(species.TrunkDepth, 0, 12), Math.Max(1, (int)species.Branches));
        }

        private static int CountLeafSets(int depth, int trunkDepth, int branches)
        {
            if (depth <= 0)
            {
                return 1;
            }

            var count = (long)branches * CountLeafSets(depth - 1, 0, branches);
            if (trunkDepth > 0)
            {
                count += CountLeafSets(depth, trunkDepth - 1, branches);
            }

            return (int)Math.Min(count, int.MaxValue);
        }

        /// <summary>
        /// The lite thinning level for a tree <paramref name="height"/> metres tall at <paramref name="distance"/>:
        /// 1 while it fills the view, 2 at middle sizes, 3 when small; 0 (every leaf) for a tree with fewer than
        /// <see cref="LeafThinningMinimumSets"/> sets. A pinned level applies to every tree.
        /// </summary>
        public static int SelectLeafThinning(float height, float distance, int leafSets = int.MaxValue)
        {
            return SelectLeafThinning(LiteLeafThinning, height, distance, leafSets);
        }

        /// <summary><see cref="SelectLeafThinning(float, float, int)"/> for an explicit setting.</summary>
        public static int SelectLeafThinning(int setting, float height, float distance, int leafSets)
        {
            if (setting < 0)
            {
                return 0;
            }

            if (setting > 0 && setting != ThinEveryTreeBySize)
            {
                return setting == NoLeaves ? NoLeaves : Math.Min(setting, MaximumLeafThinning);
            }

            if (setting == 0 && leafSets < LeafThinningMinimumSets)
            {
                return 0;
            }

            if (float.IsFinite(distance) == false || distance <= 1e-3f || height <= 0f)
            {
                return 1;
            }

            var apparent = height / distance;
            return apparent > LeafThinningNear ? 1 : apparent > LeafThinningFar ? 2 : 3;
        }

        /// <summary>featuretable.txt RenderTreeLODFactor for our quality levels: Low 0, Balanced and High 0.5, Ultra 1.0.</summary>
        public static float QualityTreeLodFactor(int qualityLevel)
        {
            return qualityLevel <= 0 ? 0f : qualityLevel >= 3 ? 1f : 0.5f;
        }

        /// <summary>
        /// Tree trunk LOD exactly as <c>LLVOTree::idleUpdate</c> (llvotree.cpp:345-372) selects it:
        /// the apparent angle and the projected billboard size are both scaled by
        /// <c>RenderTreeLODFactor</c> (sTreeFactor), and the camera distance by
        /// <c>LLVOVolume::sDistanceFactor = 1 - 0.1 * RenderVolumeLODFactor</c>. 0 is the 10-slice
        /// trunk, 3 the 3-slice one; the official "disabled" level 4 (no angle above ~0) is clamped
        /// to 3 because the billboard path is not separate here.
        /// </summary>
        /// <param name="scale">The tree object's scale.</param>
        /// <param name="variant">The tree species (the object's <c>mData[0]</c>).</param>
        /// <param name="distance">Camera-to-tree distance (<c>mDistanceWRTCamera</c>).</param>
        /// <param name="treeLodFactor"><c>RenderTreeLODFactor</c>.</param>
        /// <param name="volumeLodFactor"><c>RenderVolumeLODFactor</c>.</param>
        public static int SelectTreeLod(Vector3 scale, byte variant, float distance, float treeLodFactor, float volumeLodFactor)
        {
            ReadOnlySpan<float> lodAngles = [30f, 20f, 15f, 0.0001f];
            var maximumScale = MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));
            var diameter = scale.Length();
            if (float.IsFinite(distance) == false || distance <= 1e-4f || maximumScale <= 1e-4f)
            {
                return 0;
            }

            var treeFactor = float.IsFinite(treeLodFactor) ? MathF.Max(0f, treeLodFactor) : DefaultTreeLodFactor;
            var lodFactor = float.IsFinite(volumeLodFactor) ? Math.Clamp(volumeLodFactor, 0.01f, 4f) : 1f;

            // LLViewerObject::getAppAngle: atan2(max scale, distance - radius) in degrees.
            var range = distance - (diameter * 0.5f);
            var appAngle = range < 1e-6f
                ? 180f
                : MathF.Atan2(maximumScale, range) * (180f / MathF.PI);
            appAngle *= treeFactor;
            var trunkLod = lodAngles.Length; // disabled
            for (var level = 0; level < lodAngles.Length; level++)
            {
                if (appAngle > lodAngles[level])
                {
                    trunkLod = level;
                    break;
                }
            }

            var species = WorldFoliageSpecies.GetTree(variant);
            var projectedSize = species.BillboardScale * species.BillboardRatio * diameter;
            var scaledDistance = distance * (1f - lodFactor * 0.1f) * (MathF.PI / 3f);
            var tangent = scaledDistance > 1e-6f
                ? (treeFactor * 64f * projectedSize) / scaledDistance
                : float.MaxValue;
            tangent = MathF.Floor(tangent / 0.01f + 0.5f) * 0.01f; // ll_round(tan, 0.01)
            // LLVolumeLODGroup::getDetailFromTan.
            var detail = tangent <= 0.03f ? 0 : tangent <= 0.06f ? 1 : tangent <= 0.24f ? 2 : 3;
            trunkLod = Math.Max(trunkLod, 4 - detail - 1);
            return Math.Clamp(trunkLod, 0, 3);
        }

        public static void Add(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 objectTransform,
            int treeLod = 0,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? terrain = null,
            int grassBlades = 32)
        {
            if (worldObject.Shape == WorldPrimitiveShape.Grass)
            {
                AddGrass(vertices, indices, worldObject, objectTransform, terrain, grassBlades);
                return;
            }

            AddTree(vertices, indices, worldObject, objectTransform, treeLod);
        }

        private static void AddTree(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            int treeLod)
        {
            // LLVOTree::updateMesh/genBranchPipeline (llvotree.cpp:880-1115): the tree mesh is built in
            // region space from the species table. The object's non-uniform scale only sets the global
            // branch radius (getScale().magVec() * 0.05); the object rotation and position come from the
            // drawable transform, with the geometry rotated 90 degrees about local Z.
            var species = WorldFoliageSpecies.GetTree(worldObject.Variant);
            var slices = s_treeLodSlices[Math.Max(0, treeLod) & TreeTrunkLodMask];
            var thinning = Math.Max(0, treeLod) >> 2;
            var leafCounter = 0;
            var scaleLength = worldObject.Scale.Length();
            if (scaleLength <= 1e-4f)
            {
                return;
            }

            if (Matrix4x4.Decompose(transform, out _, out var rotation, out var translation) == false)
            {
                rotation = worldObject.Rotation;
                translation = worldObject.Position;
            }

            var matrix = Matrix4x4.CreateScale(scaleLength * 0.05f)
                * Matrix4x4.CreateRotationZ(MathF.PI / 2f)
                * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation))
                * Matrix4x4.CreateTranslation(translation + new Vector3(0f, 0f, -0.1f));
            AddBranch(
                vertices,
                indices,
                species,
                matrix,
                slices,
                depth: species.Depth,
                trunkDepth: species.TrunkDepth,
                scale: 1f,
                droop: species.Droop + 25f,
                thinning: thinning,
                leafCounter: ref leafCounter);
        }

        /// <summary>
        /// One recursion of the official branch generator: a tapered branch cylinder, then either child
        /// branches plus the next trunk segment or crossed leaf quads at the tip.
        /// </summary>
        private static void AddBranch(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldTreeSpecies species,
            Matrix4x4 matrix,
            int slices,
            int depth,
            int trunkDepth,
            float scale,
            float droop,
            int thinning,
            ref int leafCounter)
        {
            var length = trunkDepth != 0 || scale == 1f ? species.TrunkLength : species.BranchLength;
            var aspect = trunkDepth != 0 || scale == 1f ? species.TrunkAspect : species.BranchAspect;
            if (depth <= 0)
            {
                // Lite leaf thinning: every (thinning + 1)-th leaf card set of the tree is kept, at its official
                // size and place. The counter runs over the whole tree and skips one per branch tip (below), so
                // the sets that stay are not the same child of every tip.
                var keep = thinning <= 0
                    || (thinning != NoLeaves && leafCounter % (thinning + 1) == 0);
                leafCounter++;
                if (keep == true)
                {
                    AddLeaves(vertices, indices, Matrix4x4.CreateScale(scale * species.LeafScale) * matrix);
                }

                return;
            }

            var width = scale * length * aspect;
            AddBranchCylinder(vertices, indices, species, Matrix4x4.CreateScale(width, width, scale * length) * matrix, slices);
            // The official loop count is (S32)branches (truncating), while the twist step still uses the
            // unrounded XML value (Eucalyptus 3.6 branches -> 3 child branches, 100 degree steps).
            var branches = Math.Max(1, (int)species.Branches);
            var constantTwist = 360f / species.Branches;
            const float DegreesToRadians = MathF.PI / 180f;
            var translation = Matrix4x4.CreateTranslation(0f, 0f, scale * length) * matrix;
            var baseRotation = Matrix4x4.CreateRotationZ(20f * DegreesToRadians)
                * Matrix4x4.CreateRotationY(droop * DegreesToRadians);
            for (var branch = 0; branch < branches; branch++)
            {
                var angle = (constantTwist + ((branch % 2 == 0) ? species.Twist : -species.Twist)) * branch;
                var rotation = baseRotation * Matrix4x4.CreateRotationZ(angle * DegreesToRadians);
                AddBranch(
                    vertices,
                    indices,
                    species,
                    rotation * translation,
                    slices,
                    depth - 1,
                    trunkDepth: 0,
                    scale * species.ScaleStep,
                    droop,
                    thinning,
                    ref leafCounter);
            }

            if (depth == 1)
            {
                leafCounter++;
            }

            if (trunkDepth > 0)
            {
                AddBranch(
                    vertices,
                    indices,
                    species,
                    Matrix4x4.CreateRotationZ(70.5f * DegreesToRadians) * translation,
                    slices,
                    depth,
                    trunkDepth - 1,
                    scale * species.ScaleStep,
                    droop,
                    thinning,
                    ref leafCounter);
            }
        }

        /// <summary>
        /// The official branch cylinder (llvotree.cpp:700-860): a tapered tube of the chosen tree LOD
        /// (10, 5, 4 or 3 slices) with peaking caps, a radius perturbed by the species Perlin noise,
        /// trunk texture in the left half of the species map, V repeating by repeat_z, and the
        /// two-triangle quad grid.
        /// </summary>
        private static void AddBranchCylinder(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldTreeSpecies species,
            Matrix4x4 matrix,
            int slices)
        {
            const float baseRadius = 0.65f;
            const float capNudge = 0.1f;
            var topRadius = baseRadius * species.Taper;
            var noiseScale = species.NoiseScale;
            // LLVOTree: z_inc stays 1 for the 3-slice LOD (its two middle rows are z=0 and z=1).
            var zIncrement = slices > 3 ? 1f / (slices - 3) : 1f;
            var sliceTable = slices > 0 && slices < s_sliceTables.Length
                ? s_sliceTables[slices]
                : default;
            var sliceCos = sliceTable.Cos ?? Array.Empty<float>();
            var sliceSin = sliceTable.Sin ?? Array.Empty<float>();
            var sliceU = sliceTable.U ?? Array.Empty<float>();
            var hasSliceTable = sliceCos.Length >= slices && sliceSin.Length >= slices && sliceU.Length >= slices;
            var hasNormalMatrix = Matrix4x4.Invert(matrix, out var inverseMatrix);
            var normalMatrix = hasNormalMatrix ? Matrix4x4.Transpose(inverseMatrix) : Matrix4x4.Identity;
            var first = checked((uint)vertices.Count);
            for (var row = 0; row < slices; row++)
            {
                float z;
                float radius;
                if (row == 0)
                {
                    z = -capNudge;
                    radius = 0f;
                }
                else if (row == slices - 1)
                {
                    z = 1f + capNudge;
                    radius = 0f;
                }
                else
                {
                    z = (row - 1) * zIncrement;
                    radius = baseRadius + (topRadius - baseRadius) * z;
                }

                for (var column = 0; column < slices; column++)
                {
                    float x;
                    float y;
                    float uvX;
                    if (hasSliceTable == true)
                    {
                        x = sliceCos[column];
                        y = sliceSin[column];
                        uvX = sliceU[column];
                    }
                    else
                    {
                        var angle = column == slices - 1 ? 0f : column * 360f / (slices - 1);
                        var radians = angle * MathF.PI / 180f;
                        x = MathF.Cos(radians);
                        y = MathF.Sin(radians);
                        uvX = column == slices - 1 ? 0.49f : (angle / 360f) * 0.5f;
                    }

                    // The official profile widens around z=0.66, then adds turbulence from the species
                    // noise_mag/noise_scale (llvotree.cpp:772-800).
                    var startRadius = radius * (1f + 1.2f * MathF.Abs(z - 0.66f));
                    var turbulentRadius = startRadius + (WorldFoliageNoise.Turbulence3(
                        x * startRadius * noiseScale,
                        y * startRadius * noiseScale,
                        z * 4f * noiseScale,
                        5f) * species.NoiseMag);
                    var position = new Vector3(x * turbulentRadius, y * turbulentRadius, z);
                    var uv = new Vector2(uvX, (1f - z / 2f) * species.RepeatTrunkZ);
                    AddVertex(
                        vertices,
                        Vector3.Transform(position, matrix),
                        TransformNormal(new Vector3(x, y, 0f), in normalMatrix, hasNormalMatrix),
                        uv,
                        Vector4.One);
                }
            }

            for (var row = 0; row < slices - 1; row++)
            {
                for (var column = 0; column < slices - 1; column++)
                {
                    var nextColumn = column + 1 == slices ? 0 : column + 1;
                    var a = first + (uint)(column + row * slices);
                    var b = first + (uint)(nextColumn + (row + 1) * slices);
                    var c = first + (uint)(column + (row + 1) * slices);
                    var d = first + (uint)(nextColumn + row * slices);
                    indices.Add(a);
                    indices.Add(b);
                    indices.Add(c);
                    indices.Add(a);
                    indices.Add(d);
                    indices.Add(b);
                }
            }
        }

        /// <summary>
        /// The official 16-vertex leaf mesh (llvotree.cpp:548-620): two perpendicular unit quads,
        /// each drawn from both sides, sampling the leaf region (0.52..0.98, 0.52..1.0) of the species
        /// texture. The slanted per-vertex normals are the official ones, which soften the leaf lighting
        /// instead of showing every quad edge-on as a flat facet.
        /// </summary>
        private static void AddLeaves(List<WorldVertex> vertices, List<uint> indices, Matrix4x4 matrix)
        {
            const float LeafLeft = 0.52f;
            const float LeafRight = 0.98f;
            const float LeafTop = 1f;
            const float LeafBottom = 0.52f;
            const float HalfWidth = 0.5f;
            const float S2 = 0.707106781f;
            const float S3 = 0.577350269f;

            var hasNormalMatrix = Matrix4x4.Invert(matrix, out var inverseMatrix);
            var normalMatrix = hasNormalMatrix ? Matrix4x4.Transpose(inverseMatrix) : Matrix4x4.Identity;
            // The X-spanning quad: bottom-left, top-right, top-left, bottom-right, then the same four
            // corners with the normals mirrored across X for the back face.
            var first = checked((uint)vertices.Count);
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(-HalfWidth, 0f, 0f), new Vector3(-S2, -S2, 0f), new Vector2(LeafLeft, LeafBottom));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(HalfWidth, 0f, 1f), new Vector3(S3, -S3, S3), new Vector2(LeafRight, LeafTop));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(-HalfWidth, 0f, 1f), new Vector3(-S3, -S3, S3), new Vector2(LeafLeft, LeafTop));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(HalfWidth, 0f, 0f), new Vector3(S2, -S2, 0f), new Vector2(LeafRight, LeafBottom));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(-HalfWidth, 0f, 0f), new Vector3(-S2, S2, 0f), new Vector2(LeafLeft, LeafBottom));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(HalfWidth, 0f, 1f), new Vector3(S3, S3, S3), new Vector2(LeafRight, LeafTop));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(-HalfWidth, 0f, 1f), new Vector3(-S3, S3, S3), new Vector2(LeafLeft, LeafTop));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(HalfWidth, 0f, 0f), new Vector3(S2, S2, 0f), new Vector2(LeafRight, LeafBottom));
            AddLeafIndices(indices, first);

            // The perpendicular Y-spanning quad.
            first = checked((uint)vertices.Count);
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(0f, -HalfWidth, 0f), new Vector3(S2, -S2, 0f), new Vector2(LeafLeft, LeafBottom));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(0f, HalfWidth, 1f), new Vector3(S3, S3, S3), new Vector2(LeafRight, LeafTop));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(0f, -HalfWidth, 1f), new Vector3(S3, -S3, S3), new Vector2(LeafLeft, LeafTop));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(0f, HalfWidth, 0f), new Vector3(S2, S2, 0f), new Vector2(LeafRight, LeafBottom));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(0f, -HalfWidth, 0f), new Vector3(-S2, -S2, 0f), new Vector2(LeafLeft, LeafBottom));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(0f, HalfWidth, 1f), new Vector3(-S3, S3, S3), new Vector2(LeafRight, LeafTop));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(0f, -HalfWidth, 1f), new Vector3(-S3, -S3, S3), new Vector2(LeafLeft, LeafTop));
            AddLeafVertex(vertices, matrix, in normalMatrix, hasNormalMatrix, new Vector3(0f, HalfWidth, 0f), new Vector3(-S2, S2, 0f), new Vector2(LeafRight, LeafBottom));
            AddLeafIndices(indices, first);
        }

        private static void AddLeafVertex(
            List<WorldVertex> vertices,
            in Matrix4x4 matrix,
            in Matrix4x4 normalMatrix,
            bool hasNormalMatrix,
            Vector3 position,
            Vector3 normal,
            Vector2 uv)
        {
            AddVertex(
                vertices,
                Vector3.Transform(position, matrix),
                TransformNormal(normal, in normalMatrix, hasNormalMatrix),
                uv,
                Vector4.One);
        }

        private static void AddLeafIndices(List<uint> indices, uint first)
        {
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 3);
            indices.Add(first + 1);
            indices.Add(first + 4);
            indices.Add(first + 6);
            indices.Add(first + 5);
            indices.Add(first + 4);
            indices.Add(first + 5);
            indices.Add(first + 7);
        }

        private static Vector3 TransformNormal(Vector3 normal, in Matrix4x4 normalMatrix, bool hasNormalMatrix)
        {
            if (hasNormalMatrix == false)
            {
                return Vector3.Normalize(normal);
            }

            var transformed = Vector3.TransformNormal(normal, normalMatrix);
            return transformed.LengthSquared() > 1e-12f ? Vector3.Normalize(transformed) : Vector3.UnitZ;
        }

        /// <summary>
        /// The official grass object plants GRASS_MAX_BLADES (32) alpha-textured blades around its region
        /// position (llvograss.cpp:206-235, 470-586). The spread is Box-Muller gaussian with
        /// GRASS_DISTRIBUTION_SD (0.15) times the object's X/Y scale; each blade's half-width comes from
        /// GRASS_BLADE_BASE (0.25) × the species width × w_mod (0.5..1.5), its height from
        /// GRASS_BLADE_HEIGHT (0.5) × the species height × w_mod, and its lean is a positive
        /// 0..GRASS_BLADE_BASE*0.25 offset. Each base corner samples the terrain height
        /// (resolveHeightRegion) rather than the prim box; the object rotation and Z are ignored, as in
        /// the official generator. Without a terrain snapshot the blades fall back to the object's Z.
        /// </summary>
        private static void AddGrass(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? terrain,
            int grassBlades)
        {
            var species = WorldFoliageSpecies.GetGrass(worldObject.Variant);
            if (Matrix4x4.Decompose(transform, out var scale, out _, out var translation) == false)
            {
                scale = worldObject.Scale;
                translation = worldObject.Position;
            }

            var patchSize = ResolvePatchSize(terrain);
            var template = GetGrassTemplate(worldObject, in species);
            var bladeCount = Math.Clamp(grassBlades, 1, 32);
            TerrainHeightSampler sampler;
            if (terrain is not null && patchSize > 0)
            {
                var neighbors = default(TerrainPatchGrid3x3);
                var centerGlobalX = (int)MathF.Floor(translation.X);
                var centerGlobalY = (int)MathF.Floor(translation.Y);
                var centerPatchX = FloorDivide(centerGlobalX, patchSize);
                var centerPatchY = FloorDivide(centerGlobalY, patchSize);
                for (var offsetY = -1; offsetY <= 1; offsetY++)
                {
                    for (var offsetX = -1; offsetX <= 1; offsetX++)
                    {
                        if (terrain.TryGetValue((centerPatchX + offsetX, centerPatchY + offsetY), out var patch) == true
                            && patch.Size == patchSize)
                        {
                            neighbors[offsetY + 1, offsetX + 1] = patch;
                        }
                    }
                }

                sampler = new TerrainHeightSampler(
                    terrain,
                    patchSize,
                    centerPatchX,
                    centerPatchY,
                    neighbors);
            }
            else
            {
                sampler = default;
            }

            for (var bladeIndex = 0; bladeIndex < bladeCount; bladeIndex++)
            {
                var blade = template[bladeIndex];
                var x = translation.X + (blade.SpreadX * scale.X);
                var y = translation.Y + (blade.SpreadY * scale.Y);
                var halfX = blade.HalfX;
                var halfY = blade.HalfY;
                // llvograss.cpp:522-523 uses xf for the second corner's Y offset too; keep the shipped
                // viewer's silhouette rather than "fixing" it.
                var firstX = x + halfX;
                var firstY = y + halfY;
                var secondX = x - halfX;
                var secondY = y - halfX;
                var firstGround = sampler.SampleGroundHeight(firstX, firstY) ?? translation.Z;
                var secondGround = sampler.SampleGroundHeight(secondX, secondY) ?? translation.Z;
                var height = blade.Height;
                var bottom = new Vector3(firstX, firstY, firstGround);
                var top = new Vector3(firstX + blade.LeanX, firstY + blade.LeanY, firstGround + height);
                var otherBottom = new Vector3(secondX, secondY, secondGround);
                var otherTop = new Vector3(secondX + blade.LeanX, secondY + blade.LeanY, secondGround + height);
                var normal = Vector3.Cross(bottom - top, top - otherBottom);
                if (normal.LengthSquared() < 1e-8f)
                {
                    normal = Vector3.UnitZ;
                }

                // The official normal forces Z to 0.75 on the raw (unnormalised) cross product and only
                // then normalises, so a blade's horizontal tilt grows with its area; the back face flips
                // X/Y and keeps +0.75 (llvograss.cpp:534-537).
                normal = Vector3.Normalize(new Vector3(normal.X, normal.Y, 0.75f));
                var backNormal = new Vector3(-normal.X, -normal.Y, normal.Z);
                var first = checked((uint)vertices.Count);
                AddVertex(vertices, bottom, normal, new Vector2(0f, 0f), Vector4.One);
                AddVertex(vertices, bottom, backNormal, new Vector2(0f, 0f), Vector4.One);
                AddVertex(vertices, top, normal, new Vector2(0f, 0.98f), Vector4.One);
                AddVertex(vertices, top, backNormal, new Vector2(0f, 0.98f), Vector4.One);
                AddVertex(vertices, otherBottom, normal, new Vector2(1f, 0f), Vector4.One);
                AddVertex(vertices, otherBottom, backNormal, new Vector2(1f, 0f), Vector4.One);
                AddVertex(vertices, otherTop, normal, new Vector2(1f, 0.98f), Vector4.One);
                AddVertex(vertices, otherTop, backNormal, new Vector2(1f, 0.98f), Vector4.One);
                indices.Add(first);
                indices.Add(first + 2);
                indices.Add(first + 4);
                indices.Add(first + 2);
                indices.Add(first + 6);
                indices.Add(first + 4);
                indices.Add(first + 1);
                indices.Add(first + 5);
                indices.Add(first + 3);
                indices.Add(first + 3);
                indices.Add(first + 5);
                indices.Add(first + 7);
            }
        }

        private static GrassBlade[] GetGrassTemplate(WorldSceneObject worldObject, in WorldGrassSpecies species)
        {
            var key = new GrassTemplateKey(worldObject.Id, worldObject.LocalId, worldObject.Variant);
            lock (s_grassTemplateGate)
            {
                if (s_grassTemplates.TryGetValue(key, out var cached) == true)
                {
                    s_grassTemplateHits++;
                    return cached;
                }

                if (s_grassTemplates.Count >= MaximumGrassTemplates)
                {
                    s_grassTemplates.Clear();
                }

                var blades = new GrassBlade[32];
                var random = new FoliageRandom(worldObject.Id, worldObject.LocalId);
                for (var blade = 0; blade < blades.Length; blade++)
                {
                    var gaussian = MathF.Sqrt(-2f * MathF.Log(MathF.Max(random.NextFloat(), 1e-6f)));
                    var spreadAngle = 2f * MathF.PI * random.NextFloat();
                    var spreadX = gaussian * MathF.Sin(spreadAngle) * 0.15f;
                    var spreadY = gaussian * MathF.Cos(spreadAngle) * 0.15f;
                    var rotation = random.NextFloat() * MathF.PI;
                    var leanX = random.NextFloat() * 0.25f * 0.25f;
                    var leanY = random.NextFloat() * 0.25f * 0.25f;
                    var widthMod = 0.5f + random.NextFloat();
                    var halfX = MathF.Sin(rotation) * 0.25f * species.BladeSizeX * widthMod;
                    var halfY = MathF.Cos(rotation) * 0.25f * species.BladeSizeX * widthMod;
                    var height = 0.5f * species.BladeSizeY * widthMod;
                    blades[blade] = new GrassBlade(spreadX, spreadY, leanX, leanY, halfX, halfY, height);
                }

                s_grassTemplates[key] = blades;
                s_grassTemplateMisses++;
                return blades;
            }
        }

        private static int FloorDivide(int value, int divisor)
        {
            var quotient = value / divisor;
            return value - (quotient * divisor) < 0 ? quotient - 1 : quotient;
        }

        private static int ResolvePatchSize(IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? terrain)
        {
            if (terrain is null)
            {
                return 0;
            }

            foreach (var patch in terrain.Values)
            {
                return patch.Size;
            }

            return 0;
        }

        private readonly record struct GrassTemplateKey(Guid ObjectId, uint LocalId, byte Variant);

        private readonly struct GrassBlade
        {
            public GrassBlade(
                float spreadX,
                float spreadY,
                float leanX,
                float leanY,
                float halfX,
                float halfY,
                float height)
            {
                SpreadX = spreadX;
                SpreadY = spreadY;
                LeanX = leanX;
                LeanY = leanY;
                HalfX = halfX;
                HalfY = halfY;
                Height = height;
            }

            public readonly float SpreadX;
            public readonly float SpreadY;
            public readonly float LeanX;
            public readonly float LeanY;
            public readonly float HalfX;
            public readonly float HalfY;
            public readonly float Height;
        }

        /// <summary>
        /// Samples bilinear terrain height around a grass object through a pre-resolved 3x3 patch
        /// neighbourhood, falling back to the region index for coordinates outside it.
        /// </summary>
        private ref struct TerrainHeightSampler
        {
            private readonly IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch>? _terrain;
            private readonly TerrainPatchGrid3x3 _neighbors;
            private readonly int _patchSize;
            private readonly int _centerPatchX;
            private readonly int _centerPatchY;

            public TerrainHeightSampler(
                IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
                int patchSize,
                int centerPatchX,
                int centerPatchY,
                TerrainPatchGrid3x3 neighbors)
            {
                _terrain = terrain;
                _neighbors = neighbors;
                _patchSize = patchSize;
                _centerPatchX = centerPatchX;
                _centerPatchY = centerPatchY;
            }

            /// <summary>Bilinear terrain height at a region coordinate, like LLSurface::resolveHeightRegion.</summary>
            public float? SampleGroundHeight(float x, float y)
            {
                if (_terrain is null || _patchSize <= 0)
                {
                    return null;
                }

                var x0 = (int)MathF.Floor(x);
                var y0 = (int)MathF.Floor(y);
                if (TrySampleHeight(x0, y0, out var h00) == false)
                {
                    return null;
                }

                if (TrySampleHeight(x0 + 1, y0, out var h10) == false)
                {
                    h10 = h00;
                }

                if (TrySampleHeight(x0, y0 + 1, out var h01) == false)
                {
                    h01 = h00;
                }

                if (TrySampleHeight(x0 + 1, y0 + 1, out var h11) == false)
                {
                    h11 = h00;
                }

                var fx = x - x0;
                var fy = y - y0;
                var near = h00 + ((h10 - h00) * fx);
                var far = h01 + ((h11 - h01) * fx);
                return near + ((far - near) * fy);
            }

            private readonly bool TrySampleHeight(int globalX, int globalY, out float height)
            {
                var patchX = globalX / _patchSize;
                var localX = globalX - (patchX * _patchSize);
                if (localX < 0)
                {
                    patchX--;
                    localX += _patchSize;
                }

                var patchY = globalY / _patchSize;
                var localY = globalY - (patchY * _patchSize);
                if (localY < 0)
                {
                    patchY--;
                    localY += _patchSize;
                }

                var offsetX = patchX - _centerPatchX + 1;
                var offsetY = patchY - _centerPatchY + 1;
                if ((uint)offsetX < 3u && (uint)offsetY < 3u)
                {
                    var neighbor = _neighbors[offsetY, offsetX];
                    if (neighbor is not null)
                    {
                        height = neighbor.HeightAt(localX, localY);
                        return true;
                    }

                    height = 0f;
                    return false;
                }

                if (_terrain is not null
                    && _terrain.TryGetValue((patchX, patchY), out var patch) == true
                    && patch.Size == _patchSize)
                {
                    height = patch.HeightAt(localX, localY);
                    return true;
                }

                height = 0f;
                return false;
            }
        }

        /// <summary>Small deterministic xorshift so every rebuild and capture plants the same blades.</summary>
        private struct FoliageRandom
        {
            private uint _state;

            public FoliageRandom(Guid id, uint localId)
            {
                _state = unchecked((uint)id.GetHashCode() ^ (localId * 2654435761u));
                if (_state == 0)
                {
                    _state = 0x9E3779B9u;
                }
            }

            public float NextFloat()
            {
                _state ^= _state << 13;
                _state ^= _state >> 17;
                _state ^= _state << 5;
                return (_state & 0xFFFFFF) / (float)0x1000000;
            }
        }

        private static void AddVertex(
            List<WorldVertex> vertices,
            Vector3 position,
            Vector3 normal,
            Vector2 textureCoordinate,
            Vector4 color)
        {
            // Normals arrive normalised; ToRenderDirection is a pure axis rotation and preserves length.
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(position),
                SecondLifeCoordinates.ToRenderDirection(normal),
                textureCoordinate,
                color));
        }
    }
}
