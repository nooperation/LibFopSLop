using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// Static cell reassembly: patching from the previous assembly, sharing vertex-side arrays on a
/// texture-alpha change, and the retired-buffer pool's ownership rules.
/// </summary>
public sealed class WorldStaticCellAssemblyTests
{
    private const int GridWidth = 20;
    private const int GridHeight = 10;

    [Fact]
    public void PatchedAssemblyIsByteIdenticalToFullAssembly()
    {
        var (scene, objects) = CreateDenseCellScene();
        var cache = new WorldStaticCellCache();
        var cold = Build(scene.Capture(), cache, reuse: true);
        var coldCell = Assert.Single(cold.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        Assert.Equal(1, cache.AssembledFullCells);
        Assert.Equal(0, cache.AssembledPatchedCells);
        var coldPackedCopy = coldCell.PackedVertices!.ToArray();
        var coldTagsCopy = coldCell.PickTags!.ToArray();
        var coldIndicesCopy = coldCell.LocalIndices.ToArray();

        // Two separated objects change colour (same tessellation size), so the layout matches and the
        // unchanged runs before, between and after them are copied from the previous assembly.
        scene.AddOrUpdate(objects[3] with { Color = new Vector4(1, 0, 0, 1) });
        scene.AddOrUpdate(objects[150] with { Color = new Vector4(0, 0, 1, 1) });
        var snapshot = scene.Capture();
        var patched = Build(snapshot, cache, reuse: true);
        var patchedCell = Assert.Single(patched.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        Assert.Equal(1, cache.AssembledPatchedCells);
        Assert.False(patchedCell.Reused);
        Assert.NotSame(coldCell.PackedVertices, patchedCell.PackedVertices);
        Assert.NotSame(coldCell.LocalIndices, patchedCell.LocalIndices);

        // The previous (still live) arrays were only read.
        Assert.Equal(coldPackedCopy, coldCell.PackedVertices);
        Assert.Equal(coldTagsCopy, coldCell.PickTags);
        Assert.Equal(coldIndicesCopy, coldCell.LocalIndices);

        var fresh = Build(snapshot, new WorldStaticCellCache(), reuse: false);
        var freshCell = Assert.Single(fresh.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        AssertCellsIdentical(freshCell, patchedCell);
        // Static cells bake the RGB tint into vertex colours (BakeStaticTint), so the change shows up there.
        Assert.NotNull(patchedCell.PackedVertices);
        Assert.False(coldPackedCopy.AsSpan().SequenceEqual(patchedCell.PackedVertices));

        // The patched cell names the cold content as its base, and writing only its dirty ranges over the cold
        // bytes reproduces it exactly (the renderer's in-place arena patch).
        Assert.NotEqual(0, coldCell.VertexContentSerial);
        Assert.Equal(coldCell.VertexContentSerial, patchedCell.VertexBaseSerial);
        Assert.NotEqual(coldCell.VertexContentSerial, patchedCell.VertexContentSerial);
        var ranges = Assert.IsType<int[]>(patchedCell.DirtyVertexRanges);
        Assert.NotEmpty(ranges);
        var stride = WorldVertexPacker.Stride;
        var rebuilt = coldPackedCopy.ToArray();
        for (var index = 0; index < ranges.Length; index += 2)
        {
            patchedCell.PackedVertices.AsSpan(ranges[index] * stride, ranges[index + 1] * stride)
                .CopyTo(rebuilt.AsSpan(ranges[index] * stride));
        }

        Assert.Equal(patchedCell.PackedVertices.AsSpan(0, rebuilt.Length).ToArray(), rebuilt);
    }

    [Fact]
    public void TextureAlphaChangeSharesVertexArraysAndMatchesFullAssembly()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var textureId = Guid.NewGuid();
        var worldObject = CreateObject(id, 10, new Vector3(4, 4, 0)) with
        {
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = textureId }],
        };
        scene.AddOrUpdate(worldObject);
        var cache = new WorldStaticCellCache();
        var cold = Build(scene.Capture(), cache, reuse: true);
        var coldCell = Assert.Single(cold.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));

        scene.ApplyTexture(new WorldTextureAsset(textureId, 1, 1, [255, 255, 255, 128], HasAlpha: true));
        scene.AddOrUpdate(worldObject with { RegionHandle = 3UL });
        var snapshot = scene.Capture();
        var alpha = Build(snapshot, cache, reuse: true);
        var alphaCell = Assert.Single(alpha.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));

        Assert.Equal(1, cache.AssembledSharedCells);
        Assert.Same(coldCell.PackedVertices, alphaCell.PackedVertices);
        // Identical vertex bytes keep the serial: the renderer rewrites only the indices.
        Assert.Equal(coldCell.VertexContentSerial, alphaCell.VertexContentSerial);
        Assert.Equal(coldCell.VertexContentSerial, alphaCell.VertexBaseSerial);
        Assert.Empty(Assert.IsType<int[]>(alphaCell.DirtyVertexRanges));
        Assert.Same(coldCell.PickTags, alphaCell.PickTags);
        Assert.Same(coldCell.PickTable, alphaCell.PickTable);
        Assert.NotSame(coldCell.LocalIndices, alphaCell.LocalIndices);
        Assert.Contains(alphaCell.LocalBatches, batch => batch.Material.AlphaMode == WorldAlphaMode.Blend);

        var fresh = Build(snapshot, new WorldStaticCellCache(), reuse: false);
        var freshCell = Assert.Single(fresh.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        AssertCellsIdentical(freshCell, alphaCell);
    }

    [Fact]
    public void RetiredBuffersAreRentedOnlyAfterReleaseAndNeverWhileLive()
    {
        var (scene, objects) = CreateDenseCellScene();
        var cache = new WorldStaticCellCache { RetireAssemblyBuffers = true };
        var pool = cache.BufferPool;
        var buildA = Build(scene.Capture(), cache, reuse: true);
        var packedA = Assert.Single(buildA.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0)).PackedVertices!;
        Assert.True(packedA.Length >= StaticCellBufferPool.MinimumPooledBytes);

        // B replaces A's assembly: A's arrays are retired (pending), B's are live and never pooled.
        scene.AddOrUpdate(objects[10] with { Color = new Vector4(1, 0, 0, 1) });
        var buildB = Build(scene.Capture(), cache, reuse: true);
        var packedB = Assert.Single(buildB.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0)).PackedVertices!;
        Assert.True(pool.Contains(packedA));
        Assert.False(pool.Contains(packedB));
        Assert.True(cache.AssemblyBufferPendingBytes >= packedA.Length);

        // Without a release nothing is rentable, so C allocates even though A's array has the right size.
        scene.AddOrUpdate(objects[10] with { Color = new Vector4(0, 1, 0, 1) });
        var buildC = Build(scene.Capture(), cache, reuse: true);
        var packedC = Assert.Single(buildC.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0)).PackedVertices!;
        Assert.NotSame(packedA, packedC);
        Assert.NotSame(packedB, packedC);
        Assert.Equal(0, cache.AssemblyBufferRents);
        Assert.True(pool.Contains(packedB));
        Assert.False(pool.Contains(packedC));

        // The owner asserts that build C's mesh is the only one in use; A and B become rentable.
        cache.ReleaseRetiredAssemblyBuffers(cache.BuildSequence);
        Assert.Equal(0, cache.AssemblyBufferPendingBytes);
        Assert.True(cache.AssemblyBufferPooledBytes >= packedA.Length + packedB.Length);

        scene.AddOrUpdate(objects[10] with { Color = new Vector4(0, 0, 1, 1) });
        var snapshotD = scene.Capture();
        var buildD = Build(snapshotD, cache, reuse: true);
        var cellD = Assert.Single(buildD.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0));
        var packedD = cellD.PackedVertices!;
        Assert.True(cache.AssemblyBufferRents > 0);
        Assert.True(ReferenceEquals(packedD, packedA) || ReferenceEquals(packedD, packedB));
        // C's arrays were live (cached) while D assembled, so D never received them.
        Assert.NotSame(packedC, packedD);
        Assert.True(pool.Contains(packedC));

        // Nothing the cache still holds is in the pool.
        Assert.True(cache.TryGetCachedGeometry(StaticCellTestHelper.RegionCell(0), out var cached));
        Assert.Same(packedD, cached.PackedVertices);
        Assert.False(pool.Contains(cached.PackedVertices!));
        Assert.False(pool.Contains(cached.PickTags!));
        Assert.False(pool.Contains(cached.LocalIndices));
        Assert.False(pool.Contains(cached.PickTable!.Indices));

        // The rented array held another build's bytes; the assembly overwrote every element.
        var fresh = Build(snapshotD, new WorldStaticCellCache(), reuse: false);
        AssertCellsIdentical(Assert.Single(fresh.StaticCells, layout => layout.CellIndex == StaticCellTestHelper.RegionCell(0)), cellD);
    }

    [Fact]
    public void PoolHandsOutOnlyReleasedExactLengthLargeArrays()
    {
        var pool = new StaticCellBufferPool();
        var large = new byte[StaticCellBufferPool.MinimumPooledBytes + 44];
        var small = new byte[1024];
        var indices = new uint[StaticCellBufferPool.MinimumPooledBytes];

        pool.Retire(5, large);
        pool.Retire(5, small);
        pool.Retire(6, indices);
        Assert.True(pool.Contains(large));
        Assert.False(pool.Contains(small));
        Assert.Null(pool.RentBytes(large.Length));

        pool.Release(5);
        Assert.Null(pool.RentBytes(large.Length - 1));
        Assert.Null(pool.RentUInts(indices.Length));
        Assert.Same(large, pool.RentBytes(large.Length));
        Assert.Null(pool.RentBytes(large.Length));
        Assert.False(pool.Contains(large));

        pool.Release(6);
        Assert.Same(indices, pool.RentUInts(indices.Length));

        // A released array nobody rents is dropped once it has been idle long enough.
        pool.Retire(7, large);
        pool.Release(7);
        pool.Release(7 + StaticCellBufferPool.MaximumIdleSequences + 1);
        Assert.False(pool.Contains(large));
        Assert.Null(pool.RentBytes(large.Length));
    }

    private static (WorldScene Scene, WorldSceneObject[] Objects) CreateDenseCellScene()
    {
        // 200 boxes inside cell 0 (0..32 m) so the packed vertex array is a large-object-heap array.
        var scene = new WorldScene();
        var objects = new WorldSceneObject[GridWidth * GridHeight];
        for (var y = 0; y < GridHeight; y++)
        {
            for (var x = 0; x < GridWidth; x++)
            {
                var index = y * GridWidth + x;
                var worldObject = CreateObject(
                    Guid.NewGuid(),
                    (uint)(100 + index),
                    new Vector3(1f + x * 1.5f, 1f + y * 1.5f, 0.5f + (index % 3) * 0.25f)) with
                {
                    Color = new Vector4((index % 7) / 7f, (index % 5) / 5f, (index % 3) / 3f, 1f),
                };
                objects[index] = worldObject;
                scene.AddOrUpdate(worldObject);
            }
        }

        return (scene, objects);
    }

    private static WorldMesh Build(WorldSceneSnapshot snapshot, WorldStaticCellCache cache, bool reuse)
    {
        return WorldMeshBuilder.Build(
            snapshot,
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: cache,
            reuseStaticCells: reuse);
    }

    private static void AssertCellsIdentical(WorldStaticCellLayout expected, WorldStaticCellLayout actual)
    {
        Assert.Equal(expected.PackedVertices, actual.PackedVertices);
        Assert.Equal(expected.PickTags, actual.PickTags);
        Assert.Equal(expected.LocalIndices, actual.LocalIndices);
        Assert.Equal(expected.Materials, actual.Materials);
        Assert.Equal(expected.PickVertexObjects, actual.PickVertexObjects);
        Assert.Equal(expected.Center, actual.Center);
        Assert.Equal(expected.BoundsRadius, actual.BoundsRadius);
        Assert.Equal(expected.PickTable is null, actual.PickTable is null);
        if (expected.PickTable is { } expectedPick)
        {
            Assert.Equal(expectedPick.Indices, actual.PickTable!.Indices);
            Assert.Equal(expectedPick.Objects, actual.PickTable.Objects);
            Assert.Equal(expectedPick.HasUntrackedTriangles, actual.PickTable.HasUntrackedTriangles);
        }

        Assert.Equal(expected.LocalBatches.Count, actual.LocalBatches.Count);
        for (var index = 0; index < expected.LocalBatches.Count; index++)
        {
            var left = expected.LocalBatches[index];
            var right = actual.LocalBatches[index];
            Assert.Equal(left.StartIndex, right.StartIndex);
            Assert.Equal(left.IndexCount, right.IndexCount);
            Assert.Equal(left.Material, right.Material);
            Assert.Equal(left.SortCenter, right.SortCenter);
            Assert.Equal(left.BoundingRadius, right.BoundingRadius);
        }
    }

    private static WorldSceneObject CreateObject(Guid id, uint localId, Vector3 position)
    {
        return new WorldSceneObject(
            id,
            localId,
            0,
            position,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One);
    }
}
