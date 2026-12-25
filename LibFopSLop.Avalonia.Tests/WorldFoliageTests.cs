using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// WorldFoliageNoise is the port of the official Perlin noise the tree generator uses to perturb
    /// branch radii (indra/newview/noise.cpp); these tests keep it deterministic and wired into the
    /// branch rings, which the cluttered fixture view cannot verify precisely.
    /// </summary>
    public sealed class WorldFoliageTests
    {
        [Fact]
        public void BranchNoiseIsDeterministicAndBounded()
        {
            var first = WorldFoliageNoise.Turbulence3(3.1f, -2.2f, 0.75f, 5f);
            var second = WorldFoliageNoise.Turbulence3(3.1f, -2.2f, 0.75f, 5f);

            Assert.Equal(first, second);
            Assert.NotEqual(0f, first);
            Assert.InRange(first, -3f, 3f);
        }

        [Theory]
        [InlineData(WorldPrimitiveShape.Tree)]
        [InlineData(WorldPrimitiveShape.Grass)]
        [InlineData(WorldPrimitiveShape.Box)]
        public void HiddenPlantsAreLeftOutAndNothingElseIs(WorldPrimitiveShape shape)
        {
            var id = Guid.NewGuid();
            var scene = new WorldScene();
            scene.AddOrUpdate(new WorldSceneObject(
                id, 1, 0, new Vector3(5f, 0f, 0f), Quaternion.Identity, new Vector3(4f, 4f, 4f), shape, Vector4.One));

            var shown = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 64);
            var hidden = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 64, hidePlants: true);

            Assert.Contains(shown.Vertices, vertex => vertex.ObjectId == id);
            Assert.Equal(shape == WorldPrimitiveShape.Box, hidden.Vertices.Any(vertex => vertex.ObjectId == id));
        }

        [Fact]
        public void SpeciesNoisePerturbsTheTrunkRing()
        {
            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            var tree = new WorldSceneObject(
                Guid.NewGuid(),
                1,
                0,
                Vector3.Zero,
                Quaternion.Identity,
                new Vector3(16f, 16f, 16f),
                WorldPrimitiveShape.Tree,
                Vector4.One)
            {
                Variant = 3, // Palm 1: noise_mag 0.2, noise_scale 6
            };

            WorldFoliageMeshBuilder.Add(vertices, indices, tree, Matrix4x4.Identity);

            // The root branch cylinder is emitted first: a 10x10 grid, so vertices 10..19 are the
            // second ring. Without the species noise every radius on that ring would be identical.
            Assert.True(vertices.Count >= 100);
            var ring = new Vector3[10];
            for (var i = 0; i < ring.Length; i++)
            {
                ring[i] = vertices[10 + i].Position;
            }

            var center = Vector3.Zero;
            foreach (var vertex in ring)
            {
                center += vertex;
            }

            center /= ring.Length;
            var min = float.MaxValue;
            var max = 0f;
            foreach (var vertex in ring)
            {
                var radius = Vector3.Distance(vertex, center);
                min = MathF.Min(min, radius);
                max = MathF.Max(max, radius);
            }

            Assert.True(max - min > (max + min) * 0.01f, $"ring radii {min}..{max} show no noise");
        }

        [Theory]
        [InlineData(2f, 0)]     // inside the crown: faintest LOD, 10-slice cylinders
        [InlineData(55f, 3)]    // ~21 degrees, halved by RenderTreeLODFactor 0.5: 3-slice cylinders
        [InlineData(200f, 3)]   // ~5 degrees: 3-slice cylinders
        public void TreeLodFollowsTheOfficialApparentAngle(float distance, int expected)
        {
            var tree = CypressTree(126f, 118f, 22f);
            var camera = new Vector3(126f, 118f + distance, 24f);

            Assert.Equal(expected, WorldMeshBuilder.SelectTreeLod(tree, camera));
        }

        [Fact]
        public void DistantTreesUseTheThreeSliceCylinder()
        {
            var tree = CypressTree(0f, 0f, 0f);

            var (nearVertices, nearIndices) = BuildTree(tree, treeLod: 0);
            var (farVertices, farIndices) = BuildTree(tree, treeLod: 3);

            // Cypress 1 (depth 4, three branches, no trunk recursion): cylinders at depths 4..1 are
            // 1+3+9+27 = 40 and leaf clusters at depth 0 are 81. LOD 0 uses a 10x10 cylinder grid
            // (100 vertices / 486 indices); LOD 3 uses 3x3 (9 vertices / 24 indices, llvotree.cpp
            // sLODSlices). Leaves keep their full 16 vertices / 24 indices at every LOD.
            Assert.Equal((40 * 100) + (81 * 16), nearVertices);
            Assert.Equal((40 * 486) + (81 * 24), nearIndices);
            Assert.Equal((40 * 9) + (81 * 16), farVertices);
            Assert.Equal((40 * 24) + (81 * 24), farIndices);
        }

        [Fact]
        public void GrassBladesSampleTerrainHeightAndKeepTheOfficialGaussianSpread()
        {
            var heights = new float[16 * 16];
            Array.Fill(heights, 5f);
            var terrain = new Dictionary<(int X, int Y), WorldTerrainPatch>
            {
                [(8, 8)] = new WorldTerrainPatch(8, 8, 16, heights),
            };
            var grass = new WorldSceneObject(
                // Fixed id: the gaussian blade spread is seeded from the object id, and a random id made
                // the spread bounds occasionally flaky.
                new Guid("9f0b1c2d-3e4f-5a6b-8c9d-0e1f2a3b4c5d"),
                1,
                0,
                new Vector3(136f, 136f, 50f),
                Quaternion.Identity,
                Vector3.One,
                WorldPrimitiveShape.Grass,
                Vector4.One)
            {
                Variant = 0,
            };

            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            WorldFoliageMeshBuilder.Add(
                vertices,
                indices,
                grass,
                Matrix4x4.CreateTranslation(136f, 136f, 50f),
                0,
                terrain);

            Assert.Equal(32 * 8, vertices.Count);
            Assert.Equal(32 * 12, indices.Count);
            // The object is 50 m above a flat 5 m terrain: blade bases snap to the terrain height
            // (render Y = region Z) instead of the prim box, and tops rise by
            // GRASS_BLADE_HEIGHT * species height * w_mod (llvograss.cpp:507-530).
            var minimumY = vertices.Min(vertex => vertex.Position.Y);
            var maximumY = vertices.Max(vertex => vertex.Position.Y);
            Assert.InRange(minimumY, 4.99f, 5.01f);
            Assert.InRange(maximumY, 5f, 6.02f);
            // GRASS_DISTRIBUTION_SD is 0.15 × the object scale, so the 32 blades cluster within a
            // metre of the object origin instead of filling the unit-prim footprint.
            Assert.All(vertices, vertex => Assert.InRange(vertex.Position.X, 135f, 137f));
            Assert.All(vertices, vertex => Assert.InRange(vertex.Position.Z, -137f, -135f));
        }

        [Theory]
        [InlineData(2f, 32)]     // very close: the full 32 blades
        [InlineData(5f, 8)]      // ideal 9 blades -> the shipped power-of-two count
        [InlineData(11f, 4)]     // ideal 4
        [InlineData(45f, 1)]     // ideal 1
        [InlineData(100f, 1)]    // ideal 0 clamps to 1
        public void GrassBladeCountFollowsTheOfficialProjectedSizeLod(float distance, int expected)
        {
            var grass = GrassObject(122f, 120f, 22f);
            var camera = new Vector3(122f, 120f + distance, 22f);

            Assert.Equal(expected, WorldMeshBuilder.SelectGrassBladeCount(grass, camera, grass.Position));
        }

        [Fact]
        public void GrassBladeLodReducesTheEmittedBlades()
        {
            var grass = GrassObject(0f, 0f, 0f);

            var (fullVertices, fullIndices) = BuildGrass(grass, grassBlades: 32);
            var (nearVertices, nearIndices) = BuildGrass(grass, grassBlades: 4);

            // LLVOGrass emits 8 vertices / 12 indices per blade; the LOD prefix keeps the same
            // deterministic blade sequence, just fewer of them.
            Assert.Equal(32 * 8, fullVertices);
            Assert.Equal(32 * 12, fullIndices);
            Assert.Equal(4 * 8, nearVertices);
            Assert.Equal(4 * 12, nearIndices);
        }

        private static WorldSceneObject GrassObject(float x, float y, float z)
        {
            return new WorldSceneObject(
                Guid.NewGuid(),
                1,
                0,
                new Vector3(x, y, z),
                Quaternion.Identity,
                new Vector3(3f, 3f, 2f),
                WorldPrimitiveShape.Grass,
                Vector4.One)
            {
                Variant = 0,
            };
        }

        private static (int Vertices, int Indices) BuildGrass(WorldSceneObject grass, int grassBlades)
        {
            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            WorldFoliageMeshBuilder.Add(
                vertices,
                indices,
                grass,
                Matrix4x4.CreateTranslation(grass.Position),
                0,
                terrain: null,
                grassBlades: grassBlades);
            return (vertices.Count, indices.Count);
        }

        [Fact]
        public void TheLeafSetCountIsWhatTheGeneratorBuilds()
        {
            for (byte variant = 0; variant < 21; variant++)
            {
                var tree = CypressTree(0f, 0f, 0f) with { Variant = variant };
                var (withLeaves, _) = BuildTree(tree, treeLod: WorldFoliageMeshBuilder.PackTreeLod(3, 0));
                var (bare, _) = BuildTree(tree, treeLod: WorldFoliageMeshBuilder.PackTreeLod(3, WorldFoliageMeshBuilder.NoLeaves));

                // A leaf set is two crossed quads with separate front and back copies: 16 vertices.
                Assert.Equal((withLeaves - bare) / 16, WorldFoliageMeshBuilder.CountLeafSets(WorldFoliageSpecies.GetTree(variant)));
            }
        }

        [Fact]
        public void ThinningBySizeLeavesSparseTreesAlone()
        {
            const int Dense = 200;
            Assert.Equal(0, WorldFoliageMeshBuilder.SelectLeafThinning(0, 4f, 20f, WorldFoliageMeshBuilder.LeafThinningMinimumSets - 1));
            Assert.Equal(1, WorldFoliageMeshBuilder.SelectLeafThinning(0, 30f, 20f, Dense));
            Assert.Equal(2, WorldFoliageMeshBuilder.SelectLeafThinning(0, 10f, 20f, Dense));
            Assert.Equal(3, WorldFoliageMeshBuilder.SelectLeafThinning(0, 4f, 20f, Dense));

            // The second stage thins sparse trees as well.
            Assert.Equal(3, WorldFoliageMeshBuilder.SelectLeafThinning(WorldFoliageMeshBuilder.ThinEveryTreeBySize, 4f, 20f, 3));
            Assert.Equal(1, WorldFoliageMeshBuilder.SelectLeafThinning(WorldFoliageMeshBuilder.ThinEveryTreeBySize, 30f, 20f, Dense));

            // A pinned level is a diagnostics setting and applies to every tree; off is off.
            Assert.Equal(2, WorldFoliageMeshBuilder.SelectLeafThinning(2, 4f, 20f, 3));
            Assert.Equal(0, WorldFoliageMeshBuilder.SelectLeafThinning(-1, 30f, 20f, Dense));
        }

        private static WorldSceneObject CypressTree(float x, float y, float z)
        {
            return new WorldSceneObject(
                Guid.NewGuid(),
                1,
                0,
                new Vector3(x, y, z),
                Quaternion.Identity,
                new Vector3(16f, 16f, 16f),
                WorldPrimitiveShape.Tree,
                Vector4.One)
            {
                Variant = 7, // Cypress 1: depth 4, three branches, no trunk recursion
            };
        }

        private static (int Vertices, int Indices) BuildTree(WorldSceneObject tree, int treeLod)
        {
            var vertices = new List<WorldVertex>();
            var indices = new List<uint>();
            WorldFoliageMeshBuilder.Add(vertices, indices, tree, Matrix4x4.Identity, treeLod);
            return (vertices.Count, indices.Count);
        }
    }
}
