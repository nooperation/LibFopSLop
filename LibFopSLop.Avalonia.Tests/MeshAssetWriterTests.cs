using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>What the mesh writer writes, read back by the decoder that draws the grid's own meshes.</summary>
public sealed class MeshAssetWriterTests
{
    [Fact]
    public void AWrittenMeshReadsBackAtEveryLevel()
    {
        var mesh = Build(ModelPhysicsKind.ConvexHull);
        var asset = MeshAssetWriter.Write(mesh);

        var levels = new[] { mesh.Lowest, mesh.Low, mesh.Medium, mesh.High };
        for (var level = 0; level < levels.Length; level++)
        {
            var decoded = SecondLifeAssetMeshDecoder.DecodeMesh(asset, level);
            Assert.Equal(levels[level].TriangleCount, decoded.Indices.Length / 3);
            Assert.Equal(levels[level].Faces.Where(static face => face.TriangleCount > 0).Select((_, index) => index), decoded.MaterialSlots.Distinct().Order());
        }

        // The decoder reorders vertices, so compare as sets of corners.
        var high = SecondLifeAssetMeshDecoder.DecodeMesh(asset, 3);
        var written = mesh.High.Faces.SelectMany(static face => face.Positions.Select((position, index) => (position, face.Normals[index], face.TextureCoordinates[index]))).ToArray();
        Assert.Equal(written.Length, high.Positions.Length);
        for (var index = 0; index < high.Positions.Length; index += 7)
        {
            Assert.Contains(written, corner => Vector3.Distance(corner.position, high.Positions[index]) < 5e-5f
                && Vector3.Distance(corner.Item2, high.Normals[index]) < 1e-3f
                && Vector2.Distance(corner.Item3, high.TextureCoordinates[index]) < 5e-5f);
        }
    }

    [Theory]
    [InlineData(ModelPhysicsKind.ConvexHull, 0, false)]
    [InlineData(ModelPhysicsKind.Box, 1, false)]
    [InlineData(ModelPhysicsKind.HullPerPart, 2, false)]
    [InlineData(ModelPhysicsKind.LowestTriangles, 0, true)]
    public void PhysicsReadsBack(ModelPhysicsKind kind, int hulls, bool triangles)
    {
        var mesh = Build(kind);
        var asset = MeshAssetWriter.Write(mesh);
        Assert.True(SecondLifeAssetMeshDecoder.TryReadLayout(asset, out var layout));
        Assert.Equal(asset.Length, layout!.TotalSize);

        var decoded = SecondLifeAssetMeshDecoder.DecodeDecomposition(Block("physics_convex"));
        Assert.Equal(hulls, decoded.Hulls.Count);
        Assert.Equal(mesh.Physics.BaseHull.Count, decoded.BaseHull.Length);
        Assert.All(decoded.BaseHull.Zip(mesh.Physics.BaseHull), static pair => Assert.True(Vector3.Distance(pair.First, pair.Second) < 5e-5f));
        Assert.Equal(triangles, layout.Blocks.ContainsKey("physics_mesh"));
        Assert.Equal(hulls > 0 || triangles, mesh.Physics.IsDetailed);
        if (triangles)
        {
            Assert.Equal(mesh.Lowest.TriangleCount, SecondLifeAssetMeshDecoder.DecodePhysicsMesh(Block("physics_mesh")).Indices.Length / 3);
        }

        byte[] Block(string name)
        {
            var block = layout.Blocks[name];
            return asset.AsSpan(layout.HeaderSize + block.Offset, block.Size).ToArray();
        }
    }

    [Fact]
    public void AFlatSheetHasNoThicknessButStaysInPlace()
    {
        var sheet = new ModelFace([new(0, 0, 5), new(2, 0, 5), new(2, 2, 5), new(0, 2, 5)], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [new(0, 0), new(0, 0), new(0, 0), new(0, 0)], [0, 1, 2, 0, 2, 3]);
        var built = ModelBuilder.Build(Import(new ModelGeometry([sheet])), new ModelBuildOptions());
        var decoded = SecondLifeAssetMeshDecoder.DecodeMesh(MeshAssetWriter.Write(built.Meshes[0]), 3);

        Assert.All(decoded.Positions, static position => Assert.Equal(0, position.Z));
        Assert.All(decoded.Positions, static position => Assert.True(float.IsFinite(position.X + position.Y)));
        Assert.Equal(6, decoded.Indices.Length);
    }

    private static ModelMesh Build(ModelPhysicsKind kind)
    {
        // Two separate rings of boxes in two materials, uneven in size so that no axis hides a mistake in another.
        var faces = new List<ModelFace>();
        for (var part = 0; part < 2; part++)
        {
            faces.Add(Blob(new Vector3(part * 6, 0, 1), new Vector3(1, 2, 3)) with { Material = part });
        }

        return Assert.Single(ModelBuilder.Build(Import(new ModelGeometry(faces)), new ModelBuildOptions { Physics = kind }).Meshes);
    }

    private static ImportedModel Import(ModelGeometry geometry)
    {
        return new ImportedModel("test", [ImportedMaterial.Default, ImportedMaterial.Default], [new ImportedMesh("test", geometry)],
            [new ImportedInstance(0, "test", Matrix4x4.Identity)]);
    }

    private static ModelFace Blob(Vector3 center, Vector3 size)
    {
        const int columns = 16;
        const int rows = 10;
        var positions = new List<Vector3>();
        var coordinates = new List<Vector2>();
        var indices = new List<int>();
        for (var row = 0; row <= rows; row++)
        {
            for (var column = 0; column <= columns; column++)
            {
                var (sine, z) = MathF.SinCos(MathF.PI * row / rows);
                var (y, x) = MathF.SinCos(MathF.Tau * (column % columns) / columns);
                sine = row is 0 or rows ? 0 : sine;
                positions.Add(center + (new Vector3(sine * x, sine * y, z) * size));
                coordinates.Add(new Vector2(column * 0.25f, row * 0.1f));
                if (row < rows && column < columns)
                {
                    int a = (row * (columns + 1)) + column, b = a + columns + 1;
                    if (row > 0)
                    {
                        indices.AddRange([a, b, a + 1]);
                    }

                    if (row < rows - 1)
                    {
                        indices.AddRange([a + 1, b, b + 1]);
                    }
                }
            }
        }

        return new ModelFace([.. positions], [.. positions.Select(position => Vector3.Normalize((position - center) / size))], [.. coordinates], [.. indices]);
    }
}
