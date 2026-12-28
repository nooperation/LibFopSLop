using System.Numerics;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldMaterialTableTests
{
    /// <summary>The world shader's transformUv and the flip of its texture reads, line by line.</summary>
    private static Vector2 Shader(WorldSurfaceMaterial material, Vector2 coordinates)
    {
        var transform = material.GetShaderTextureTransform();
        var legacy = material.UsesCenteredTextureTransform;
        if (material.FlipTextureInputV)
        {
            coordinates.Y = 1f - coordinates.Y;
        }

        var rotation = legacy ? transform.Rotation : -transform.Rotation;
        var (sine, cosine) = MathF.SinCos(rotation);
        var source = legacy ? coordinates : coordinates * transform.Scale;
        var rotated = new Vector2((source.X * cosine) - (source.Y * sine), (source.X * sine) + (source.Y * cosine));
        var result = (legacy ? rotated * transform.Scale : rotated) + transform.Offset;
        return material.FlipTextureV ? new Vector2(result.X, 1f - result.Y) : result;
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    public void AffineIsTheShadersTransform(bool legacy, bool flip, bool flipInput)
    {
        var material = new WorldSurfaceMaterial
        {
            UsesCenteredTextureTransform = legacy,
            FlipTextureV = flip,
            FlipTextureInputV = flipInput,
            TextureScale = new Vector2(3.5f, -0.75f),
            TextureOffset = new Vector2(0.2f, -0.4f),
            TextureRotation = 0.7f,
        };
        var affine = WorldTextureAffine.Of(material);
        foreach (var point in new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY, new Vector2(0.3f, 0.9f), new Vector2(-2f, 5f) })
        {
            var expected = Shader(material, point);
            var actual = affine.Apply(point);
            Assert.InRange(Vector2.Distance(expected, actual), 0f, 1e-4f);
        }
    }

    [Fact]
    public void CodesHoldTheCellAndTheNumber()
    {
        var code = WorldMaterialTable.Code(WorldScene.StaticCellCount - 1, 65_000);
        Assert.Equal(WorldScene.StaticCellCount - 1, WorldMaterialTable.Cell(code));
        Assert.Equal(65_000, WorldMaterialTable.Slot(code));
        Assert.Equal(WorldMaterialTable.NoCode, WorldMaterialTable.Code(-1, 0));
        Assert.Equal(WorldMaterialTable.NoCode, WorldMaterialTable.Code(WorldScene.StaticCellCount, 0));
        Assert.Equal(WorldMaterialTable.NoCode, WorldMaterialTable.Code(0, WorldMaterialTable.MaximumSlots));
    }

    [Fact]
    public void CellsGetTheirOwnEntriesAndTheTableGrows()
    {
        var table = new WorldMaterialTable();
        var rows = table.Rows;
        var first = table.AddCell(3, 100);
        var second = table.AddCell(4, 100);
        Assert.True(first >= WorldScene.StaticCellCount);
        Assert.True(second >= first + 100 || first >= second + 100);
        Assert.Equal(first, table.Data[3 * WorldSkinPalette.FloatsPerMatrix]);
        table.Write(first, new WorldTextureAffine(1, 2, 3, 4, 5, 6), 7, new Vector4(8, 9, 10, 11));

        Assert.True(table.AddCell(5, rows * WorldSkinPalette.MatricesPerRow) > 0);
        Assert.True(table.Rows > rows);
        Assert.Equal(new float[] { 1, 2, 3, 4, 5, 6, 7, 0, 8, 9, 10, 11 }, table.Data.AsSpan(first * WorldSkinPalette.FloatsPerMatrix, 12).ToArray());

        table.RemoveCell(first, 100);
        Assert.Equal(first, table.AddCell(6, 100));
        Assert.Equal(-1, table.AddCell(7, 1024 * WorldSkinPalette.MatricesPerRow));
    }

    [Fact]
    public void OnlyChangedRowsAreSent()
    {
        var table = new WorldMaterialTable();
        Assert.False(table.TryTakeDirtyRows(0, out _, out _));
        var start = table.AddCell(0, 1000);
        table.TryTakeDirtyRows(0, out var row, out var count);
        Assert.Equal((0, 1), (row, count));
        table.Write(start + 340, default, 0, Vector4.One);
        table.Write(start + 700, default, 0, Vector4.One);
        Assert.True(table.TryTakeDirtyRows(0, out row, out count));
        Assert.Equal(((start + 340) / 340, 2), (row, count));
        Assert.False(table.TryTakeDirtyRows(row + count, out _, out _));
        table.PointAt(0, start);
        Assert.False(table.TryTakeDirtyRows(0, out _, out _));
    }

    [Fact]
    public void VerticesCarryTheCodeOfTheirBatchAndKeepItWhenAMaterialIsAdded()
    {
        var scene = new WorldScene();
        var cache = new WorldStaticCellCache();
        var textures = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        // The number of the first object is taken by the last one's in the order of the objects
        var ids = Enumerable.Range(1, 4).Select(number => new Guid(number, 0, 0, new byte[8])).ToArray();
        for (var index = 1; index < 4; index++)
        {
            Add(index);
        }

        var before = Codes();
        Add(0);
        var after = Codes();
        Assert.Equal(3, before.Count);
        Assert.Equal(4, after.Count);
        Assert.Equal(4, after.Values.Distinct().Count());
        foreach (var (texture, code) in before)
        {
            Assert.Equal(code, after[texture]);
        }

        void Add(int index)
        {
            scene.AddOrUpdate(new WorldSceneObject(
                ids[index], (uint)(index + 1), 0, new Vector3(4 + index, 4, 0), Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One) with
            {
                FaceMaterials = [new WorldSurfaceMaterial { TextureId = textures[index], AutoDetectAlpha = false }],
            });
        }

        Dictionary<Guid, uint> Codes()
        {
            var mesh = WorldMeshBuilder.Build(
                scene.Capture(), Vector3.Zero, 200, includeAvatars: false, geometryFilter: WorldGeometryFilter.Static, staticCellCache: cache, reuseStaticCells: true);
            var codes = new Dictionary<Guid, uint>();
            foreach (var cell in mesh.StaticCells)
            {
                foreach (var batch in cell.LocalBatches.Where(batch => textures.Contains(batch.Material.TextureId)))
                {
                    codes.Add(batch.Material.TextureId, batch.TableCode);
                    Assert.Equal(cell.CellIndex, WorldMaterialTable.Cell(batch.TableCode));
                    for (var index = batch.StartIndex; index < batch.StartIndex + batch.IndexCount; index++)
                    {
                        var at = ((int)cell.LocalIndices[index] * WorldVertexPacker.Stride) + WorldVertexPacker.MaterialCodeByteOffset;
                        Assert.Equal(batch.TableCode, BitConverter.ToUInt32(cell.PackedVertices!, at));
                    }
                }
            }

            return codes;
        }
    }

    [Fact]
    public void OnlyTheTableProgramReadsTheTable()
    {
        var vertex = WorldViewport.GetShaderSources(global::Avalonia.OpenGL.GlProfileType.OpenGLES)[0].VertexShader;
        Assert.Contains(GlProgramVariantGroup.MaterialTableTest, vertex, StringComparison.Ordinal);
        const int Table = GlProgramVariantGroup.MaterialTableMode << GlProgramVariantGroup.RenderModeShift;
        const int BaseArray = 1 << GlProgramVariantGroup.BaseArrayBit;
        Assert.True(Table > 0);
        Assert.False(GlProgramVariantGroup.CanServe(Table, 0));
        Assert.False(GlProgramVariantGroup.CanServe(0, Table));
        Assert.Contains("if (true)", GlProgramVariantGroup.SpecializeVertex(vertex, Table | BaseArray), StringComparison.Ordinal);
        Assert.Contains("if (false)", GlProgramVariantGroup.SpecializeVertex(vertex, BaseArray), StringComparison.Ordinal);
    }
}
