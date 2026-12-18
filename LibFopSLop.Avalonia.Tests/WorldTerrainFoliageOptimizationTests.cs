using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTerrainFoliageOptimizationTests
{
    private static readonly WorldTerrainComposition s_composition =
        WorldTerrainComposition.ForRegion(new Vector4(5f, 10f, 15f, 20f), new Vector4(20f, 25f, 30f, 35f)) with { DetailOffset = new Vector2(0.25f, 0.5f) };

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void TerrainPatchMatchesDictionarySamplingReference(int detailStep)
    {
        var terrain = CreateTerrain(-1, -1, 3, 3, 16);
        foreach (var patch in terrain.Values)
        {
            var expected = BuildTerrainPatchReference(patch, terrain, detailStep, 3);
            var actual = WorldMeshBuilder.BuildTerrainPatch(patch, terrain, detailStep, 3, s_composition);

            Assert.Equal(expected.Vertices, actual.Vertices);
            Assert.Equal(expected.Indices, actual.Indices);
        }
    }

    [Fact]
    public void TerrainPatchFallsBackForDetailStepsOutsideOnePatchNeighbourhood()
    {
        var terrain = CreateTerrain(-1, -1, 3, 3, 4);
        var patch = terrain[(0, 0)];
        foreach (var step in new[] { 1, 5, 9 })
        {
            var expected = BuildTerrainPatchReference(patch, terrain, step, 1);
            var actual = WorldMeshBuilder.BuildTerrainPatch(patch, terrain, step, 1, s_composition);
            Assert.Equal(expected.Vertices, actual.Vertices);
            Assert.Equal(expected.Indices, actual.Indices);
        }
    }

    [Fact]
    public void TerrainPatchHandlesMismatchedNeighbourSizesLikeDictionarySampling()
    {
        var terrain = new Dictionary<(int X, int Y), WorldTerrainPatch>
        {
            [(0, 0)] = CreatePatch(0, 0, 16),
            [(1, 0)] = CreatePatch(1, 0, 8),
            [(0, 1)] = CreatePatch(0, 1, 16),
        };
        var patch = terrain[(0, 0)];
        var expected = BuildTerrainPatchReference(patch, terrain, 2, 0);
        var actual = WorldMeshBuilder.BuildTerrainPatch(patch, terrain, 2, 0, s_composition);
        Assert.Equal(expected.Vertices, actual.Vertices);
        Assert.Equal(expected.Indices, actual.Indices);
    }

    [Fact]
    public void TerrainCacheResolveBatchMatchesSequentialAppend()
    {
        var terrain = CreateTerrain(0, 0, 3, 3, 16);
        var requests = new List<WorldTerrainPatchRequest>();
        foreach (var patch in terrain.Values)
        {
            requests.Add(new WorldTerrainPatchRequest(
                patch,
                terrain,
                DetailStep: patch.PatchX == 1 ? 2 : 1,
                MaterialSlot: patch.PatchY,
                Composition: s_composition));
        }

        var batchCache = new WorldTerrainGeometryCache();
        var geometries = batchCache.ResolveBatch(requests);
        var batchVertices = new List<WorldVertex>();
        var batchIndices = new List<uint>();
        foreach (var geometry in geometries)
        {
            WorldMeshBuilder.AppendTerrainGeometry(batchVertices, batchIndices, geometry);
        }

        var sequentialCache = new WorldTerrainGeometryCache();
        var sequentialVertices = new List<WorldVertex>();
        var sequentialIndices = new List<uint>();
        foreach (var request in requests)
        {
            sequentialCache.Append(
                sequentialVertices,
                sequentialIndices,
                request.Patch,
                request.Terrain,
                request.DetailStep,
                request.MaterialSlot,
                request.Composition);
        }

        Assert.Equal(sequentialVertices, batchVertices);
        Assert.Equal(sequentialIndices, batchIndices);
        Assert.Equal(requests.Count, batchCache.Misses);
        Assert.Equal(0, batchCache.Hits);
        Assert.Equal(requests.Count, sequentialCache.Misses);
        Assert.Equal(sequentialCache.PatchCount, batchCache.PatchCount);
        Assert.Equal(sequentialCache.CachedBytes, batchCache.CachedBytes);

        var cached = batchCache.ResolveBatch(requests);
        Assert.Equal(requests.Count, batchCache.Hits);
        for (var index = 0; index < requests.Count; index++)
        {
            Assert.Same(geometries[index], cached[index]);
        }
    }

    [Fact]
    public void GrassBladeTemplateKeepsLodPrefixIdentical()
    {
        var grass = new WorldSceneObject(
            new Guid("4e6a4d2b-2c3d-4e5f-9a0b-223344556677"),
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Grass,
            Vector4.One)
        {
            Variant = 0,
        };
        var fullVertices = new List<WorldVertex>();
        var fullIndices = new List<uint>();
        WorldFoliageMeshBuilder.Add(fullVertices, fullIndices, grass, Matrix4x4.Identity, 0, terrain: null, grassBlades: 32);
        var lowVertices = new List<WorldVertex>();
        var lowIndices = new List<uint>();
        WorldFoliageMeshBuilder.Add(lowVertices, lowIndices, grass, Matrix4x4.Identity, 0, terrain: null, grassBlades: 4);

        Assert.Equal(fullVertices.Take(4 * 8), lowVertices);
        Assert.Equal(fullIndices.Take(4 * 12), lowIndices);
    }

    [Fact]
    public void RenderSpaceTransformConjugationMatchesMatrixReference()
    {
        var random = new Random(77);
        for (var sample = 0; sample < 200; sample++)
        {
            var transform = new Matrix4x4(
                Next(), Next(), Next(), Next(),
                Next(), Next(), Next(), Next(),
                Next(), Next(), Next(), Next(),
                Next(), Next(), Next(), Next());
            var expected = SecondLifeCoordinates.ToSecondLifeMatrix * transform * SecondLifeCoordinates.ToRenderMatrix;
            // The permutation moves elements without arithmetic, so it must be exact.
            Assert.Equal(expected, SecondLifeCoordinates.ToRenderSpaceTransform(transform));
        }

        for (var sample = 0; sample < 200; sample++)
        {
            var from = new WorldRigidPose(new Vector3(Next(), Next(), Next()) * 50f, RandomRotation());
            var to = new WorldRigidPose(new Vector3(Next(), Next(), Next()) * 50f, RandomRotation());
            var fromRoot = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(from.Rotation)) * Matrix4x4.CreateTranslation(from.Position);
            var toRoot = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(to.Rotation)) * Matrix4x4.CreateTranslation(to.Position);
            Assert.True(Matrix4x4.Invert(fromRoot, out var inverseFrom));
            var expected = SecondLifeCoordinates.ToSecondLifeMatrix * inverseFrom * toRoot * SecondLifeCoordinates.ToRenderMatrix;
            var actual = SecondLifeCoordinates.CreateRenderSpaceRigidDelta(from, to);

            // Same rigid map: compare where it sends a few points rather than raw elements.
            foreach (var point in new[] { Vector3.Zero, Vector3.UnitX * 3, new Vector3(-2, 5, 1), new Vector3(10, -4, 7) })
            {
                var difference = Vector3.Distance(Vector3.Transform(point, expected), Vector3.Transform(point, actual));
                Assert.True(difference < 0.001f, $"rigid delta differs by {difference} at {point}");
            }

            // The baked geometry at `from` must land exactly on `to` (render space).
            var bakedOrigin = SecondLifeCoordinates.ToRenderPosition(from.Position);
            var moved = Vector3.Transform(bakedOrigin, actual);
            Assert.True(Vector3.Distance(SecondLifeCoordinates.ToRenderPosition(to.Position), moved) < 0.001f);
        }

        float Next() => (float)(random.NextDouble() * 2 - 1);

        Quaternion RandomRotation() => Quaternion.Normalize(new Quaternion(Next(), Next(), Next(), Next() + 0.1f)) * (1f + (float)random.NextDouble());
    }

    [Fact]
    public void CoordinateConversionsMatchTheAxisSwapAndRoundTrip()
    {
        var secondLife = new Vector3(1.5f, -2.25f, 3.75f);
        var render = SecondLifeCoordinates.ToRenderPosition(secondLife);
        Assert.Equal(new Vector3(1.5f, 3.75f, 2.25f), render);
        Assert.Equal(secondLife, SecondLifeCoordinates.ToSecondLifePosition(render));
        Assert.Equal(render, SecondLifeCoordinates.ToRenderDirection(secondLife));
        Assert.Equal(secondLife, SecondLifeCoordinates.ToSecondLifeDirection(render));
    }

    [Fact]
    public void SnapshotTransformCacheMatchesDirectParentChainResolution()
    {
        var scene = new WorldScene();
        var root = new WorldSceneObject(
            new Guid("5f7b5e3c-3d4e-4f60-ab1c-334455667788"),
            10,
            0,
            new Vector3(10f, 20f, 30f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f),
            new Vector3(2f, 3f, 4f),
            WorldPrimitiveShape.Box,
            Vector4.One);
        var child = new WorldSceneObject(
            new Guid("5f7b5e3c-3d4e-4f60-ab1c-334455667789"),
            11,
            10,
            new Vector3(1f, -2f, 0.5f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.4f),
            new Vector3(0.5f, 1f, 2f),
            WorldPrimitiveShape.Box,
            Vector4.One);
        var grandchild = new WorldSceneObject(
            new Guid("5f7b5e3c-3d4e-4f60-ab1c-33445566778a"),
            12,
            11,
            new Vector3(-0.25f, 0.75f, 1.25f),
            Quaternion.Identity,
            new Vector3(1f, 1f, 1f),
            WorldPrimitiveShape.Box,
            Vector4.One);
        scene.AddOrUpdate(root);
        scene.AddOrUpdate(child);
        scene.AddOrUpdate(grandchild);
        var snapshot = scene.Capture();
        var sharedByLocalId = WorldSnapshotIndex.ObjectsByLocalId(snapshot);
        var directByLocalId = new Dictionary<uint, WorldSceneObject>(sharedByLocalId);

        var first = SecondLifeCoordinates.ResolveObjectTransform(grandchild, sharedByLocalId);
        var cached = SecondLifeCoordinates.ResolveObjectTransform(grandchild, sharedByLocalId);
        var direct = SecondLifeCoordinates.ResolveObjectTransform(grandchild, directByLocalId);
        Assert.Equal(direct, first);
        Assert.Equal(direct, cached);
        var childDirect = SecondLifeCoordinates.ResolveObjectTransform(child, directByLocalId);
        var childCached = SecondLifeCoordinates.ResolveObjectTransform(child, sharedByLocalId);
        Assert.Equal(childDirect, childCached);

        Assert.True(scene.TryGetRenderTransform(grandchild.Id, out var renderTransform));
        Assert.Equal(direct, renderTransform);
        Assert.True(scene.TryGetRigidRenderTransform(child.Id, out var rigidTransform));
        Assert.Equal(
            Matrix4x4.CreateScale(child.Scale) * rigidTransform,
            childDirect);
    }

    [Fact]
    public void GrassFragmentsReuseFromCellObjectCacheAndTerrainUpdatesInvalidateThem()
    {
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldTerrainPatch(8, 8, 16, Enumerable.Repeat(5f, 16 * 16).ToArray()));
        var grassId = new Guid("2c7a7a36-2f5c-4e4c-9cf7-1d1a42dde001");
        var grass = new WorldSceneObject(
            grassId,
            1,
            0,
            new Vector3(136f, 136f, 50f),
            Quaternion.Identity,
            new Vector3(3f, 3f, 3f),
            WorldPrimitiveShape.Grass,
            Vector4.One)
        {
            Variant = 0,
        };
        scene.AddOrUpdate(grass);
        var staticCache = new WorldStaticCellCache();
        var terrainCache = new WorldTerrainGeometryCache();
        var camera = new Vector3(136f, 136f, 30f);

        var first = WorldMeshBuilder.Build(
            scene.Capture(),
            camera,
            64f,
            terrainCache: terrainCache,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: staticCache);
        var firstPositions = CollectObjectPositions(first, grassId);
        Assert.NotEmpty(firstPositions);
        var firstMinY = firstPositions.Min(position => position.Y);
        Assert.InRange(firstMinY, 4.99f, 5.01f);
        Assert.Equal(1, staticCache.ObjectMisses);
        Assert.Equal(0, staticCache.ObjectHits);

        // Adding another prim in the same cell forces a cell rebuild; the unchanged grass fragment
        // replays from the per-object cache.
        var boxId = new Guid("2c7a7a36-2f5c-4e4c-9cf7-1d1a42dde002");
        scene.AddOrUpdate(new WorldSceneObject(
            boxId,
            2,
            0,
            new Vector3(138f, 136f, 0f),
            Quaternion.Identity,
            new Vector3(0.5f, 0.5f, 0.5f),
            WorldPrimitiveShape.Box,
            Vector4.One));
        var second = WorldMeshBuilder.Build(
            scene.Capture(),
            camera,
            64f,
            terrainCache: terrainCache,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: staticCache);
        Assert.Equal(1, staticCache.ObjectHits);
        Assert.Equal(2, staticCache.ObjectMisses);
        Assert.Equal(firstPositions, CollectObjectPositions(second, grassId));

        // A terrain revision invalidates both the grass cell serial and the grass cache key.
        scene.AddOrUpdate(new WorldTerrainPatch(8, 8, 16, Enumerable.Repeat(9f, 16 * 16).ToArray()));
        var third = WorldMeshBuilder.Build(
            scene.Capture(),
            camera,
            64f,
            terrainCache: terrainCache,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: staticCache);
        Assert.Equal(2, staticCache.ObjectHits);
        Assert.Equal(3, staticCache.ObjectMisses);
        var thirdMinY = CollectObjectPositions(third, grassId).Min(position => position.Y);
        Assert.InRange(thirdMinY, 8.99f, 9.01f);
    }

    [Fact]
    public void GrassBladesSampleBilinearTerrainAcrossNeighbouringPatches()
    {
        var terrain = CreateTerrain(7, 7, 3, 3, 16);
        var grass = new WorldSceneObject(
            new Guid("3d5f3c1a-1b2c-4d5e-8f90-112233445566"),
            1,
            0,
            new Vector3(135.5f, 136.25f, 50f),
            Quaternion.Identity,
            new Vector3(3f, 3f, 3f),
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
            Matrix4x4.CreateTranslation(grass.Position),
            0,
            terrain,
            32);
        Assert.Equal(32 * 8, vertices.Count);

        for (var blade = 0; blade < 32; blade++)
        {
            var baseIndex = blade * 8;
            var firstBottom = vertices[baseIndex].Position;
            var secondBottom = vertices[baseIndex + 4].Position;
            var firstX = firstBottom.X;
            var firstY = -firstBottom.Z;
            var secondX = secondBottom.X;
            var secondY = -secondBottom.Z;
            Assert.Equal(ReferenceBilinearHeight(terrain, 16, firstX, firstY), firstBottom.Y, 3);
            Assert.Equal(ReferenceBilinearHeight(terrain, 16, secondX, secondY), secondBottom.Y, 3);
        }

        // Repeating the build uses the cached blade template and yields identical geometry.
        var repeatedVertices = new List<WorldVertex>();
        var repeatedIndices = new List<uint>();
        WorldFoliageMeshBuilder.Add(
            repeatedVertices,
            repeatedIndices,
            grass,
            Matrix4x4.CreateTranslation(grass.Position),
            0,
            terrain,
            32);
        Assert.Equal(vertices, repeatedVertices);
        Assert.Equal(indices, repeatedIndices);
    }

    private static List<Vector3> CollectObjectPositions(WorldMesh mesh, Guid objectId)
    {
        var positions = new List<Vector3>();
        foreach (var cell in mesh.StaticCells)
        {
            if (cell.PackedVertices is { Length: > 0 } packed
                && cell.PickTags is { } tags
                && cell.PickVertexObjects is { } objects)
            {
                for (var vertex = 0; vertex < tags.Length; vertex++)
                {
                    var objectIndex = (int)(tags[vertex] >> 8) - 1;
                    if (objectIndex >= 0
                        && objectIndex < objects.Count
                        && objects[objectIndex].Id == objectId)
                    {
                        positions.Add(WorldVertexPacker.ReadPosition(packed, vertex));
                    }
                }
            }
            else
            {
                foreach (var vertex in cell.Vertices)
                {
                    if (vertex.ObjectId == objectId)
                    {
                        positions.Add(vertex.Position);
                    }
                }
            }
        }

        return positions;
    }

    private static Dictionary<(int X, int Y), WorldTerrainPatch> CreateTerrain(
        int startX,
        int startY,
        int width,
        int height,
        int size)
    {
        var terrain = new Dictionary<(int X, int Y), WorldTerrainPatch>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var patch = CreatePatch(startX + x, startY + y, size);
                terrain[(patch.PatchX, patch.PatchY)] = patch;
            }
        }

        return terrain;
    }

    private static WorldTerrainPatch CreatePatch(int patchX, int patchY, int size)
    {
        var heights = new float[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                heights[y * size + x] = 12f
                    + (patchX * 1.25f)
                    + (patchY * 0.75f)
                    + (((x * 7) + (y * 13)) % 11) * 0.3f;
            }
        }

        return new WorldTerrainPatch(patchX, patchY, size, heights);
    }

    private static TerrainPatchGeometry BuildTerrainPatchReference(
        WorldTerrainPatch patch,
        IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
        int detailStep,
        int materialSlot)
    {
        var hasEast = terrain.TryGetValue((patch.PatchX + 1, patch.PatchY), out var east) == true && east.Size == patch.Size;
        var hasNorth = terrain.TryGetValue((patch.PatchX, patch.PatchY + 1), out var north) == true && north.Size == patch.Size;
        var maximumLocalX = hasEast ? patch.Size : patch.Size - 1;
        var maximumLocalY = hasNorth ? patch.Size : patch.Size - 1;
        var localXCoordinates = new List<int>();
        for (var coordinate = 0; coordinate <= maximumLocalX; coordinate += detailStep)
        {
            localXCoordinates.Add(coordinate);
        }

        if (localXCoordinates[^1] != maximumLocalX)
        {
            localXCoordinates.Add(maximumLocalX);
        }

        var localYCoordinates = new List<int>();
        for (var coordinate = 0; coordinate <= maximumLocalY; coordinate += detailStep)
        {
            localYCoordinates.Add(coordinate);
        }

        if (localYCoordinates[^1] != maximumLocalY)
        {
            localYCoordinates.Add(maximumLocalY);
        }

        var rowWidth = localXCoordinates.Count;
        var vertices = new List<WorldVertex>(rowWidth * localYCoordinates.Count);
        var indices = new List<uint>();
        var patchOriginX = patch.PatchX * patch.Size;
        var patchOriginY = patch.PatchY * patch.Size;
        var detailScale = 1f / 12f;
        foreach (var localY in localYCoordinates)
        {
            foreach (var localX in localXCoordinates)
            {
                var globalX = patchOriginX + localX;
                var globalY = patchOriginY + localY;
                var left = SampleReference(terrain, patch, globalX - detailStep, globalY);
                var right = SampleReference(terrain, patch, globalX + detailStep, globalY);
                var down = SampleReference(terrain, patch, globalX, globalY - detailStep);
                var up = SampleReference(terrain, patch, globalX, globalY + detailStep);
                var normal = Vector3.Normalize(new Vector3(left - right, down - up, 2f * detailStep));
                var position = new Vector3(globalX, globalY, SampleReference(terrain, patch, globalX, globalY));
                var sampler = new ReferenceSampler(terrain, patch);
                vertices.Add(new WorldVertex(
                    SecondLifeCoordinates.ToRenderPosition(position),
                    SecondLifeCoordinates.ToRenderDirection(normal),
                    new Vector2(globalX * detailScale, globalY * detailScale) + s_composition.DetailOffset,
                    Vector4.One)
                {
                    MaterialSlot = materialSlot,
                    TextureCoordinate1 = new Vector2(
                        s_composition.CompositionAt(globalX, globalY, position.Z, ref sampler),
                        s_composition.RampNoiseAt(globalX, globalY)),
                });
            }
        }

        for (var y = 0; y < localYCoordinates.Count - 1; y++)
        {
            for (var x = 0; x < localXCoordinates.Count - 1; x++)
            {
                var lowerLeft = (uint)(y * rowWidth + x);
                var lowerRight = lowerLeft + 1;
                var upperLeft = lowerLeft + (uint)rowWidth;
                var upperRight = upperLeft + 1;
                indices.Add(lowerLeft);
                indices.Add(lowerRight);
                indices.Add(upperRight);
                indices.Add(lowerLeft);
                indices.Add(upperRight);
                indices.Add(upperLeft);
            }
        }

        return new TerrainPatchGeometry(vertices.ToArray(), indices.ToArray());
    }

    private readonly struct ReferenceSampler(IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain, WorldTerrainPatch fallback)
        : ITerrainHeightSampler
    {
        public float Sample(int sceneX, int sceneY) => SampleReference(terrain, fallback, sceneX, sceneY);
    }

    private static float SampleReference(
        IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
        WorldTerrainPatch fallback,
        int globalX,
        int globalY)
    {
        var patchX = Math.DivRem(globalX, fallback.Size, out var localX);
        var patchY = Math.DivRem(globalY, fallback.Size, out var localY);
        if (localX < 0)
        {
            patchX--;
            localX += fallback.Size;
        }

        if (localY < 0)
        {
            patchY--;
            localY += fallback.Size;
        }

        if (terrain.TryGetValue((patchX, patchY), out var patch) == true && patch.Size == fallback.Size)
        {
            return patch.HeightAt(localX, localY);
        }

        var fallbackX = Math.Clamp(globalX - fallback.PatchX * fallback.Size, 0, fallback.Size - 1);
        var fallbackY = Math.Clamp(globalY - fallback.PatchY * fallback.Size, 0, fallback.Size - 1);
        return fallback.HeightAt(fallbackX, fallbackY);
    }

    private static float ReferenceBilinearHeight(
        IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
        int patchSize,
        float x,
        float y)
    {
        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var h00 = SampleBilinearCorner(terrain, patchSize, x0, y0);
        var h10 = SampleBilinearCorner(terrain, patchSize, x0 + 1, y0);
        var h01 = SampleBilinearCorner(terrain, patchSize, x0, y0 + 1);
        var h11 = SampleBilinearCorner(terrain, patchSize, x0 + 1, y0 + 1);
        var fx = x - x0;
        var fy = y - y0;
        var near = h00 + ((h10 - h00) * fx);
        var far = h01 + ((h11 - h01) * fx);
        return near + ((far - near) * fy);
    }

    private static float SampleBilinearCorner(
        IReadOnlyDictionary<(int X, int Y), WorldTerrainPatch> terrain,
        int patchSize,
        int globalX,
        int globalY)
    {
        var patchX = globalX / patchSize;
        var localX = globalX - (patchX * patchSize);
        if (localX < 0)
        {
            patchX--;
            localX += patchSize;
        }

        var patchY = globalY / patchSize;
        var localY = globalY - (patchY * patchSize);
        if (localY < 0)
        {
            patchY--;
            localY += patchSize;
        }

        return terrain[(patchX, patchY)].HeightAt(localX, localY);
    }
}
