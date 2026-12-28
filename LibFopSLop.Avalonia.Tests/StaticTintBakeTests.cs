using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class StaticTintBakeTests
{
    private static WorldVertex Vertex(int slot) =>
        new(Vector3.Zero, Vector3.UnitZ, Vector2.Zero, Vector4.One) { MaterialSlot = slot };

    [Fact]
    public void TintMovesIntoVertexColourAndTintedFacesShareOneMaterial()
    {
        var red = new WorldSurfaceMaterial { TextureId = Guid.NewGuid(), Color = new Vector4(1f, 0f, 0f, 1f) };
        var blue = red with { Color = new Vector4(0f, 0f, 1f, 0.5f) };
        var black = red with { Color = new Vector4(0f, 0f, 0f, 1f) };
        var linear = red with { Color = new Vector4(0.2f, 0.3f, 0.4f, 1f), ColorFactorsAreLinear = true };
        var white = red with { Color = Vector4.One };
        var materials = new List<WorldSurfaceMaterial> { red, blue, black, linear, white };
        var vertices = new List<WorldVertex> { Vertex(0), Vertex(1), Vertex(2), Vertex(3), Vertex(4) };

        WorldMeshBuilder.BakeStaticTint(vertices, materials);

        Assert.Equal(new Vector4(1f, 0f, 0f, 1f), vertices[0].Color);
        Assert.Equal(new Vector4(0f, 0f, 1f, 1f), vertices[1].Color);
        Assert.Equal(new Vector4(0f, 0f, 0f, 1f), vertices[2].Color);
        Assert.Equal(Vector4.One, vertices[3].Color);
        Assert.Equal(Vector4.One, vertices[4].Color);

        // RGB leaves the material, alpha stays (alpha mode and the transparent lists read it).
        Assert.Equal(Vector4.One, materials[0].Color);
        Assert.Equal(new Vector4(1f, 1f, 1f, 0.5f), materials[1].Color);
        Assert.Equal(materials[0], materials[2]);
        Assert.Same(linear, materials[3]);
        Assert.Same(white, materials[4]);
    }

    [Fact]
    public void BakedVariantIsCachedPerSourceMaterial()
    {
        var material = new WorldSurfaceMaterial { Color = new Vector4(0.5f, 0.25f, 1f, 1f) };
        Assert.Same(material.WithBakedTint(), material.WithBakedTint());
    }
}

public sealed class StaticLayerMergeTests
{
    [Fact]
    public void FacesDifferingOnlyInTextureShareAMergeGroupAndTheirVerticesCarryTheSlot()
    {
        var scene = new WorldScene();
        var textures = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        uint localId = 10;
        foreach (var textureId in textures)
        {
            for (var copy = 0; copy < 2; copy++)
            {
                scene.AddOrUpdate(new WorldSceneObject(
                    Guid.NewGuid(),
                    localId++,
                    0,
                    new Vector3(4 + (localId % 5), 4 + (localId / 5 % 5), 0),
                    Quaternion.Identity,
                    Vector3.One,
                    WorldPrimitiveShape.Box,
                    Vector4.One) with
                {
                    FaceMaterials = [new WorldSurfaceMaterial { TextureId = textureId, AutoDetectAlpha = false }],
                });
            }
        }

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: new WorldStaticCellCache(),
            reuseStaticCells: true);
        var cell = Assert.Single(mesh.StaticCells, layout => layout.LocalBatches.Any(batch => UsesTexture(batch, textures)));
        var batches = cell.LocalBatches.Where(batch => UsesTexture(batch, textures)).ToArray();
        Assert.Equal(3, batches.Length);
        Assert.All(batches, batch => Assert.NotEqual(0, batch.MergeGroup));
        Assert.Single(batches.Select(batch => batch.MergeGroup).Distinct());
        Assert.Equal([0, 1, 2], batches.Select(batch => batch.MergeSlot).Order().ToArray());

        // Members are consecutive in the index buffer, and every vertex a member references carries its slot.
        var ordered = batches.OrderBy(batch => batch.StartIndex).ToArray();
        for (var index = 1; index < ordered.Length; index++)
        {
            Assert.Equal(ordered[index - 1].StartIndex + ordered[index - 1].IndexCount, ordered[index].StartIndex);
        }

        var packed = cell.PackedVertices!;
        foreach (var batch in batches)
        {
            for (var index = batch.StartIndex; index < batch.StartIndex + batch.IndexCount; index++)
            {
                var vertex = (int)cell.LocalIndices[index];
                Assert.Equal(batch.MergeSlot, WorldMeshBuilder.UnpackLayerSlots(packed[(vertex * WorldVertexPacker.Stride) + WorldVertexPacker.NormalByteOffset + 3]).MergeSlot);
            }
        }
    }

    [Fact]
    public void BlendedFacesCarryTheSlotOfTheirTextureInEveryCell()
    {
        var scene = new WorldScene();
        var texture = Guid.Parse("c2b91cd2-3328-424c-6f18-65afed30ae0d");
        var glass = new WorldSurfaceMaterial { TextureId = texture, AutoDetectAlpha = false, AlphaMode = WorldAlphaMode.Blend };
        // Far enough apart for two cells
        foreach (var (localId, x) in new[] { (10u, 4f), (11u, 100f) })
        {
            scene.AddOrUpdate(new WorldSceneObject(
                Guid.NewGuid(), localId, 0, new Vector3(x, 4, 0), Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One) with
            {
                FaceMaterials = [glass],
            });
        }

        var mesh = WorldMeshBuilder.Build(
            scene.Capture(),
            Vector3.Zero,
            200,
            includeAvatars: false,
            geometryFilter: WorldGeometryFilter.Static,
            staticCellCache: new WorldStaticCellCache(),
            reuseStaticCells: true);
        var cells = mesh.StaticCells.Where(layout => layout.LocalBatches.Any(batch => batch.Material.TextureId == texture)).ToArray();
        Assert.Equal(2, cells.Length);
        foreach (var cell in cells)
        {
            var batch = Assert.Single(cell.LocalBatches, batch => batch.Material.TextureId == texture);
            Assert.Equal(0, batch.MergeGroup);
            Assert.Equal(0x0d % WorldMeshBuilder.BlendLayerSlots, batch.BlendSlot);
            for (var index = batch.StartIndex; index < batch.StartIndex + batch.IndexCount; index++)
            {
                var vertex = (int)cell.LocalIndices[index];
                Assert.Equal((0, batch.BlendSlot), WorldMeshBuilder.UnpackLayerSlots(cell.PackedVertices![(vertex * WorldVertexPacker.Stride) + WorldVertexPacker.NormalByteOffset + 3]));
            }
        }
    }

    private static bool UsesTexture(WorldDrawBatch batch, Guid[] textures) => textures.Contains(batch.Material.TextureId);
}
