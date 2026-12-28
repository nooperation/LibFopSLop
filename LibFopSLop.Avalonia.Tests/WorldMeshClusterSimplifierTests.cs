using System.Numerics;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Lite mode: the avatar attachment clustering, card helpers and the graphics bundle.</summary>
public sealed class WorldMeshClusterSimplifierTests
{
    [Fact]
    public void ADenseSheetShrinksAndKeepsItsOutline()
    {
        // 40 x 40 quads of 5 mm clustered to 4 cm cells. The texture runs once across the sheet, and vertices are
        // only merged within an eighth of a texture repeat, so the result is finer than the 5 x 5 position cells.
        var (vertices, skins, indices) = Sheet(40, 40, 0.005f, Vector3.Zero, material: 0);
        var sourceArea = Area(vertices, indices, indices.Length);

        Assert.True(WorldMeshClusterSimplifier.Simplify(vertices, skins, indices, 0, 0.04f, out var vertexCount, out var indexCount));

        Assert.True(indexCount % 3 == 0);
        Assert.True(indexCount < indices.Length / 4, $"{indexCount} of {indices.Length}");
        Assert.True(vertexCount < vertices.Length / 4, $"{vertexCount} of {vertices.Length}");
        for (var index = 0; index < indexCount; index++)
        {
            Assert.True(indices[index] < (uint)vertexCount);
        }

        var area = Area(vertices, indices, indexCount);
        Assert.InRange(area / sourceArea, 0.7f, 1.3f);
        var (minimum, maximum) = Bounds(vertices, vertexCount);
        Assert.InRange(minimum.X, -0.001f, 0.04f);
        Assert.InRange(maximum.X, 0.16f, 0.201f);
        Assert.InRange(maximum.Y, 0.16f, 0.201f);
    }

    [Fact]
    public void IndicesKeepTheirVertexBase()
    {
        var (vertices, skins, indices) = Sheet(30, 30, 0.005f, Vector3.Zero, material: 0);
        for (var index = 0; index < indices.Length; index++)
        {
            indices[index] += 1000;
        }

        Assert.True(WorldMeshClusterSimplifier.Simplify(vertices, skins, indices, 1000, 0.03f, out var vertexCount, out var indexCount));

        for (var index = 0; index < indexCount; index++)
        {
            Assert.InRange(indices[index], 1000u, 1000u + (uint)vertexCount - 1);
        }
    }

    [Fact]
    public void ACoarseMeshIsLeftAlone()
    {
        // 10 cm quads against a 1 cm cell: nothing to merge.
        var (vertices, skins, indices) = Sheet(12, 12, 0.1f, Vector3.Zero, material: 0);
        var before = indices.ToArray();

        Assert.False(WorldMeshClusterSimplifier.Simplify(vertices, skins, indices, 0, 0.01f, out var vertexCount, out var indexCount));

        Assert.Equal(vertices.Length, vertexCount);
        Assert.Equal(indices.Length, indexCount);
        Assert.Equal(before, indices);
    }

    [Fact]
    public void TooFewTrianglesAndBadInputAreRefused()
    {
        var (vertices, skins, indices) = Sheet(4, 4, 0.001f, Vector3.Zero, material: 0);
        Assert.True(indices.Length / 3 < WorldMeshClusterSimplifier.MinimumTriangles);
        Assert.False(WorldMeshClusterSimplifier.Simplify(vertices, skins, indices, 0, 0.05f, out _, out _));

        var (denseVertices, denseSkins, denseIndices) = Sheet(20, 20, 0.002f, Vector3.Zero, material: 0);
        Assert.False(WorldMeshClusterSimplifier.Simplify(denseVertices, denseSkins, denseIndices, 0, 0f, out _, out _));
        Assert.False(WorldMeshClusterSimplifier.Simplify(denseVertices, denseSkins, denseIndices, 0, float.NaN, out _, out _));
        Assert.False(WorldMeshClusterSimplifier.Simplify(denseVertices, denseSkins.AsSpan(0, 5), denseIndices, 0, 0.05f, out _, out _));
    }

    [Fact]
    public void LayersCloserThanACellStayApart()
    {
        // Two unconnected sheets 5 mm apart (skin and a clothing layer) inside 4 cm cells: clustering by position
        // alone would weld them into one surface; they must stay two surfaces with their own materials.
        var (lower, lowerSkins, lowerIndices) = Sheet(40, 40, 0.005f, Vector3.Zero, material: 1);
        var (upper, upperSkins, upperIndices) = Sheet(40, 40, 0.005f, new Vector3(0f, 0f, 0.005f), material: 2);
        var vertices = lower.Concat(upper).ToArray();
        var skins = lowerSkins.Concat(upperSkins).ToArray();
        var indices = lowerIndices.Concat(upperIndices.Select(index => index + (uint)lower.Length)).ToArray();

        Assert.True(WorldMeshClusterSimplifier.Simplify(vertices, skins, indices, 0, 0.04f, out var vertexCount, out var indexCount));

        var materials = new Dictionary<int, int>();
        for (var index = 0; index < indexCount; index += 3)
        {
            var first = vertices[indices[index]].MaterialSlot;
            Assert.Equal(first, vertices[indices[index + 1]].MaterialSlot);
            Assert.Equal(first, vertices[indices[index + 2]].MaterialSlot);
            materials[first] = materials.GetValueOrDefault(first) + 1;
        }

        Assert.True(materials.GetValueOrDefault(1) > 0, "the lower layer is gone");
        Assert.True(materials.GetValueOrDefault(2) > 0, "the upper layer is gone");
        Assert.True(vertexCount < vertices.Length / 4);
    }

    [Fact]
    public void AThinStripSurvives()
    {
        // A 1 mm wide, 30 cm long strap: every cross-section falls into one cell, so plain clustering would
        // collapse it to a line of degenerate triangles and drop it.
        var (vertices, skins, indices) = Sheet(150, 1, 0.002f, Vector3.Zero, material: 0, height: 0.001f);

        if (WorldMeshClusterSimplifier.Simplify(vertices, skins, indices, 0, 0.04f, out var vertexCount, out var indexCount) == false)
        {
            // Left whole is also a kept strap.
            return;
        }

        Assert.True(indexCount >= 3);
        var (minimum, maximum) = Bounds(vertices, vertexCount);
        Assert.True(maximum.X - minimum.X > 0.2f, $"length {maximum.X - minimum.X}");
    }

    [Fact]
    public void AStrapKeptWholeBesideAClusteredSheetKeepsItsTriangles()
    {
        // The sheet clusters; the strap collapses at every refinement level and is kept whole. Its vertices still
        // carried the clusters of the last pass, and the emit step took those for output vertices already written:
        // all its triangles came out pointing below the vertex base and were never drawn.
        var (sheet, sheetSkins, sheetIndices) = Sheet(60, 60, 0.005f, Vector3.Zero, material: 1);
        var (strap, strapSkins, strapIndices) = Sheet(150, 1, 0.002f, new Vector3(0f, 1f, 0.5f), material: 2, height: 0.001f);
        var vertices = sheet.Concat(strap).ToArray();
        var skins = sheetSkins.Concat(strapSkins).ToArray();
        const uint Base = 1000;
        var indices = sheetIndices.Select(index => index + Base)
            .Concat(strapIndices.Select(index => index + Base + (uint)sheet.Length))
            .ToArray();

        Assert.True(WorldMeshClusterSimplifier.Simplify(vertices, skins, indices, Base, 0.04f, out var vertexCount, out var indexCount));

        var strapTriangles = 0;
        for (var index = 0; index < indexCount; index += 3)
        {
            for (var corner = 0; corner < 3; corner++)
            {
                Assert.InRange(indices[index + corner], Base, Base + (uint)vertexCount - 1);
            }

            if (vertices[indices[index] - Base].MaterialSlot == 2)
            {
                strapTriangles++;
            }
        }

        // Kept whole or thinned, the strap is still there over its whole length.
        Assert.True(strapTriangles > 0);
        var strapMinimum = float.MaxValue;
        var strapMaximum = float.MinValue;
        for (var index = 0; index < vertexCount; index++)
        {
            if (vertices[index].MaterialSlot == 2)
            {
                strapMinimum = MathF.Min(strapMinimum, vertices[index].Position.X);
                strapMaximum = MathF.Max(strapMaximum, vertices[index].Position.X);
            }
        }

        Assert.True(strapMaximum - strapMinimum > 0.2f, $"strap length {strapMaximum - strapMinimum}");
    }

    [Fact]
    public void ASmallDenseObjectKeepsSomethingToDraw()
    {
        // A 1 cm bead of 800 triangles in a 12 cm cell: all of it lands in one cluster.
        var (vertices, skins, indices) = Sheet(20, 20, 0.0005f, new Vector3(1f, 2f, 3f), material: 0);

        if (WorldMeshClusterSimplifier.Simplify(vertices, skins, indices, 0, 0.12f, out var vertexCount, out var indexCount))
        {
            Assert.True(indexCount >= 3, "the bead vanished");
            Assert.True(indexCount <= 36, $"{indexCount} indices for a proxy");
            var (minimum, maximum) = Bounds(vertices, vertexCount);
            Assert.InRange(minimum.X, 0.95f, 1.05f);
            Assert.InRange(maximum.Y, 1.95f, 2.05f);
        }
    }

    [Fact]
    public void TiersGrowByAFixedStepUpToTheCap()
    {
        Assert.Equal(0f, WorldMeshClusterSimplifier.CellSize(0));
        Assert.Equal(WorldMeshClusterSimplifier.MinimumCell, WorldMeshClusterSimplifier.CellSize(1), 5);
        Assert.Equal(
            WorldMeshClusterSimplifier.CellSize(3) * WorldMeshClusterSimplifier.TierStep,
            WorldMeshClusterSimplifier.CellSize(4),
            5);
        Assert.Equal(
            WorldMeshClusterSimplifier.CellSize(WorldMeshClusterSimplifier.MaximumTier),
            WorldMeshClusterSimplifier.CellSize(WorldMeshClusterSimplifier.MaximumTier + 5));
        Assert.True(WorldMeshClusterSimplifier.CellSize(WorldMeshClusterSimplifier.MaximumTier) <= WorldMeshClusterSimplifier.MaximumCell);
    }

    [Fact]
    public void TierSelectionPicksTheNearestTierAndHoldsNearABoundary()
    {
        Assert.Equal(0, WorldMeshClusterSimplifier.SelectTier(0f));
        Assert.Equal(0, WorldMeshClusterSimplifier.SelectTier(float.NaN));
        Assert.Equal(0, WorldMeshClusterSimplifier.SelectTier(WorldMeshClusterSimplifier.MinimumCell * 0.5f));
        for (var tier = 1; tier <= WorldMeshClusterSimplifier.MaximumTier; tier++)
        {
            Assert.Equal(tier, WorldMeshClusterSimplifier.SelectTier(WorldMeshClusterSimplifier.CellSize(tier) * 1.02f));
        }

        Assert.Equal(WorldMeshClusterSimplifier.MaximumTier, WorldMeshClusterSimplifier.SelectTier(10f));

        // Just past the midpoint between tiers 3 and 4: a fresh pick takes 4, an avatar already on 3 stays there.
        var boundary = WorldMeshClusterSimplifier.CellSize(3) * MathF.Pow(WorldMeshClusterSimplifier.TierStep, 0.55f);
        Assert.Equal(4, WorldMeshClusterSimplifier.SelectTier(boundary));
        Assert.Equal(3, WorldMeshClusterSimplifier.SelectTier(boundary, currentTier: 3));
        // Well past it the held tier lets go.
        var beyond = WorldMeshClusterSimplifier.CellSize(3) * MathF.Pow(WorldMeshClusterSimplifier.TierStep, 0.9f);
        Assert.Equal(4, WorldMeshClusterSimplifier.SelectTier(beyond, currentTier: 3));
        // Tier 1 is held a little below the smallest cell.
        Assert.Equal(1, WorldMeshClusterSimplifier.SelectTier(WorldMeshClusterSimplifier.MinimumCell * 0.9f, currentTier: 1));
        Assert.Equal(0, WorldMeshClusterSimplifier.SelectTier(WorldMeshClusterSimplifier.MinimumCell * 0.9f));
    }

    [Fact]
    public void PlacedHeightUsesTheStrongestSlotsFallback()
    {
        // Render (x, y, z) is Second Life (x, -z, y). A rigged vertex 0.2 m above its bind origin whose slot places
        // the bind origin 0.9 m below the avatar root stands at -0.7 m, not at the raw +0.2 m.
        var slots = new[]
        {
            new WorldSkinSlot(WorldSkinSlotKind.Fixed, Guid.Empty, Guid.Empty, 0, Matrix4x4.Identity),
            new WorldSkinSlot(WorldSkinSlotKind.Fixed, Guid.Empty, Guid.Empty, 1, Matrix4x4.CreateTranslation(0f, 0f, -0.9f)),
        };
        var position = new Vector3(0.3f, 0.2f, 0.1f);

        Assert.Equal(0.2f, WorldAvatarOverlayBuilder.AvatarFragment.PlacedHeight(position, WorldVertexSkin.Single(0), slots), 4);
        Assert.Equal(-0.7f, WorldAvatarOverlayBuilder.AvatarFragment.PlacedHeight(position, WorldVertexSkin.Single(1), slots), 4);
        var blended = new WorldVertexSkin(new Vector4(0, 1, 0, 0), new Vector4(0.3f, 0.7f, 0f, 0f));
        Assert.Equal(-0.7f, WorldAvatarOverlayBuilder.AvatarFragment.PlacedHeight(position, blended, slots), 4);
        // No usable slot: the raw height.
        Assert.Equal(0.2f, WorldAvatarOverlayBuilder.AvatarFragment.PlacedHeight(position, WorldVertexSkin.Single(7), slots), 4);
        var broken = new[] { new WorldSkinSlot(WorldSkinSlotKind.Fixed, Guid.Empty, Guid.Empty, 0, new Matrix4x4 { M43 = float.NaN }) };
        Assert.Equal(0.2f, WorldAvatarOverlayBuilder.AvatarFragment.PlacedHeight(position, WorldVertexSkin.Single(0), broken), 4);
    }

    [Fact]
    public void CardsRebakeFasterTheLargerTheyAre()
    {
        // The argument is (radius / distance) squared.
        Assert.Equal(0.2f, WorldViewport.LiteCardRebakeSeconds(0.5f * 0.5f), 3);
        Assert.Equal(1.5f, WorldViewport.LiteCardRebakeSeconds(0.001f * 0.001f), 3);
        Assert.Equal(1.5f, WorldViewport.LiteCardRebakeSeconds(0f), 3);
        var near = WorldViewport.LiteCardRebakeSeconds(0.1f * 0.1f);
        var far = WorldViewport.LiteCardRebakeSeconds(0.05f * 0.05f);
        Assert.InRange(near, 0.2f, 1.5f);
        Assert.True(far > near);
    }

    [Fact]
    public void CardDepthPlanesHugTheAvatar()
    {
        var (near, far) = WorldViewport.LiteCardDepthRange(20f, 1f);
        Assert.Equal(17f, near, 3);
        Assert.Equal(23f, far, 3);
        // A small avatar still gets 2.5 m either way, and the near plane never reaches the eye.
        (near, far) = WorldViewport.LiteCardDepthRange(1f, 0.2f);
        Assert.Equal(0.05f, near, 3);
        Assert.Equal(3.5f, far, 3);
    }

    [Fact]
    public void TheLiteBundleCoversOnlyGraphicsSettingsAndRoundTrips()
    {
        var settings = new ViewerSettings { WorldQualityLevel = 2, WorldDrawDistance = 160, WorldRenderScale = 1.0, WorldTonemap = true };
        var captured = GraphicsPresetStore.Capture(settings);
        Assert.Equal(GraphicsPresetStore.SettingNames.OrderBy(name => name), captured.Keys.OrderBy(name => name));
        foreach (var (name, value) in GraphicsPresetStore.LiteValues)
        {
            Assert.Contains(name, GraphicsPresetStore.SettingNames);
            GraphicsPresetStore.Property(name).SetValue(settings, value);
        }

        Assert.Equal(0, settings.WorldQualityLevel);
        Assert.Equal(64, settings.WorldDrawDistance);
        // Leaving ultra-lite goes back to these, so it may only set what they set
        Assert.All(GraphicsPresetStore.UltraLiteValues.Keys, name => Assert.Contains(name, GraphicsPresetStore.LiteValues.Keys));
        Assert.False(GraphicsPresetStore.Matches(GraphicsPresetStore.Restore(captured), settings));

        // The record survives the settings file and puts every value back.
        var json = System.Text.Json.JsonSerializer.Serialize(new ViewerSettings { WorldLiteMode = true, WorldLiteRestore = captured }, ViewerSettings.SerializerOptions);
        var reloaded = System.Text.Json.JsonSerializer.Deserialize<ViewerSettings>(json, ViewerSettings.SerializerOptions)!;
        Assert.True(reloaded.WorldLiteMode);
        var restore = GraphicsPresetStore.Restore(reloaded.WorldLiteRestore!);
        foreach (var (name, value) in restore)
        {
            GraphicsPresetStore.Property(name).SetValue(settings, value);
        }

        Assert.Equal(2, settings.WorldQualityLevel);
        Assert.Equal(160, settings.WorldDrawDistance);
        Assert.True(settings.WorldTonemap);
        Assert.True(GraphicsPresetStore.Matches(restore, settings));
    }

    [Fact]
    public void TheSimplifyCacheKeysOnTheWholeInputButNotOnWhereItSitsInABuild()
    {
        var (vertices, skins, indices) = Sheet(10, 10, 0.005f, Vector3.Zero, material: 0);
        var key = WorldMeshSimplifyCache.KeyOf(vertices, skins, indices, 0, 0.04f);

        var moved = indices.Select(index => index + 500).ToArray();
        Assert.Equal(key, WorldMeshSimplifyCache.KeyOf(vertices, skins, moved, 500, 0.04f));

        Assert.NotEqual(key, WorldMeshSimplifyCache.KeyOf(vertices, skins, indices, 0, 0.06f));
        var recolored = vertices.ToArray();
        recolored[57] = recolored[57] with { Color = new Vector4(1f, 0f, 0f, 1f) };
        Assert.NotEqual(key, WorldMeshSimplifyCache.KeyOf(recolored, skins, indices, 0, 0.04f));
        var reskinned = skins.ToArray();
        reskinned[3] = WorldVertexSkin.Single(2);
        Assert.NotEqual(key, WorldMeshSimplifyCache.KeyOf(vertices, reskinned, indices, 0, 0.04f));
        var rewound = indices.ToArray();
        (rewound[^1], rewound[^2]) = (rewound[^2], rewound[^1]);
        Assert.NotEqual(key, WorldMeshSimplifyCache.KeyOf(vertices, skins, rewound, 0, 0.04f));
        Assert.NotEqual(key, WorldMeshSimplifyCache.KeyOf(vertices, skins, indices.AsSpan(0, indices.Length - 3), 0, 0.04f));
    }

    [Fact]
    public void TheSimplifyCacheReturnsResultsRelativeToTheAttachmentAndForgetsUnusedOnes()
    {
        var cache = new WorldMeshSimplifyCache(generationVertexBudget: 10);
        var vertices = Enumerable.Range(0, 6).Select(index => new WorldVertex(new Vector3(index, 0f, 0f), Vector3.UnitZ, Vector2.Zero, Vector4.One)).ToArray();
        var skins = Enumerable.Repeat(WorldVertexSkin.Single(0), 6).ToArray();
        var first = new WorldMeshSimplifyCache.Key(1, 1, 6, 6);
        var second = new WorldMeshSimplifyCache.Key(2, 2, 6, 6);
        var third = new WorldMeshSimplifyCache.Key(3, 3, 6, 6);

        Assert.False(cache.TryGet(first, out _));
        cache.Store(first, vertices, skins, [100, 101, 102, 103, 104, 105], vertexBase: 100);
        Assert.True(cache.TryGet(first, out var entry));
        Assert.Equal(new uint[] { 0, 1, 2, 3, 4, 5 }, entry.Indices);
        Assert.Equal(vertices, entry.Vertices);
        Assert.Equal(skins, entry.Skins);

        cache.StoreUnchanged(second);
        Assert.True(cache.TryGet(second, out entry));
        Assert.Null(entry.Vertices);

        // The budget of 10 vertices turns the generation over: `first` survives only because it is used again.
        cache.Store(third, vertices, skins, [0, 1, 2, 3, 4, 5], vertexBase: 0);
        Assert.True(cache.TryGet(first, out _));
        cache.Store(new WorldMeshSimplifyCache.Key(4, 4, 6, 6), vertices, skins, [0, 1, 2, 3, 4, 5], vertexBase: 0);
        cache.Store(new WorldMeshSimplifyCache.Key(5, 5, 6, 6), vertices, skins, [0, 1, 2, 3, 4, 5], vertexBase: 0);
        Assert.False(cache.TryGet(second, out _));
        Assert.Equal(2, cache.Misses);
        Assert.True(cache.Hits >= 3);

        cache.Clear();
        Assert.Equal(0, cache.Count);
    }

    /// <summary>A flat grid in the XY plane, one material, every vertex on slot 0.</summary>
    private static (WorldVertex[] Vertices, WorldVertexSkin[] Skins, uint[] Indices) Sheet(
        int columns,
        int rows,
        float size,
        Vector3 origin,
        int material,
        float height = 0f)
    {
        var rowSize = height > 0f ? height : size;
        var vertices = new WorldVertex[(columns + 1) * (rows + 1)];
        var skins = new WorldVertexSkin[vertices.Length];
        for (var row = 0; row <= rows; row++)
        {
            for (var column = 0; column <= columns; column++)
            {
                var index = (row * (columns + 1)) + column;
                vertices[index] = new WorldVertex(
                    origin + new Vector3(column * size, row * rowSize, 0f),
                    Vector3.UnitZ,
                    new Vector2(column / (float)columns, row / (float)rows),
                    Vector4.One)
                {
                    MaterialSlot = material,
                };
                skins[index] = WorldVertexSkin.Single(0);
            }
        }

        var indices = new uint[columns * rows * 6];
        var next = 0;
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var corner = (uint)((row * (columns + 1)) + column);
                var right = corner + 1;
                var above = corner + (uint)columns + 1;
                indices[next++] = corner;
                indices[next++] = right;
                indices[next++] = above;
                indices[next++] = right;
                indices[next++] = above + 1;
                indices[next++] = above;
            }
        }

        return (vertices, skins, indices);
    }

    private static float Area(WorldVertex[] vertices, uint[] indices, int indexCount)
    {
        var area = 0f;
        for (var index = 0; index + 2 < indexCount; index += 3)
        {
            var a = vertices[indices[index]].Position;
            var b = vertices[indices[index + 1]].Position;
            var c = vertices[indices[index + 2]].Position;
            area += Vector3.Cross(b - a, c - a).Length() * 0.5f;
        }

        return area;
    }

    private static (Vector3 Minimum, Vector3 Maximum) Bounds(WorldVertex[] vertices, int count)
    {
        var minimum = new Vector3(float.MaxValue);
        var maximum = new Vector3(float.MinValue);
        for (var index = 0; index < count; index++)
        {
            minimum = Vector3.Min(minimum, vertices[index].Position);
            maximum = Vector3.Max(maximum, vertices[index].Position);
        }

        return (minimum, maximum);
    }
}
