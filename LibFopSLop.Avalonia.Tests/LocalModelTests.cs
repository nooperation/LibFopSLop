using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LocalModelTests
{
    [Fact]
    public void AFileOfSeveralShapesCanBeTriedWholeOrInParts()
    {
        var model = Build(3, 3);
        Assert.Equal(4, model.Parts.Count);
        Assert.Equal(LocalModel.Together, model.Parts[0].Name);
        Assert.Equal(3, model.Parts[0].Faces);
        Assert.Equal(12, model.Parts[0].Triangles);
        // Three pyramids of 1 m, 2 m apart
        Assert.True(Vector3.Distance(new Vector3(5, 1, 1), model.Parts[0].Size) < 1e-4f);
        Assert.All(model.Parts.Skip(1), static part => Assert.True(Vector3.Distance(Vector3.One, part.Size) < 1e-4f));
        var decoded = SecondLifeAssetMeshDecoder.DecodeMesh(model.Parts[0].Asset, 3);
        Assert.Equal(36, decoded.Indices.Length);
        Assert.Equal([0, 1, 2], decoded.MaterialSlots.Distinct().Order());
        Assert.Empty(model.Notes);
    }

    [Fact]
    public void AFileOfOneShapeHasNoChoice()
    {
        Assert.Equal("part 0", Assert.Single(Build(1, 1).Parts).Name);
    }

    [Fact]
    public void TooManyMaterialsShareTheLastFace()
    {
        var model = Build(10, 10);
        Assert.Equal(ModelGeometry.MaximumFaces, model.Parts[0].Faces);
        Assert.Equal(40, model.Parts[0].Triangles);
        Assert.Contains("share the last one", Assert.Single(model.Notes));
        Assert.Equal(1, Build(3, 1).Parts[0].Faces);
    }

    [Fact]
    public void MeshesAreFoundUntilTheyAreRemoved()
    {
        var registry = new LocalMeshRegistry();
        var id = registry.Add([1, 2]);
        Assert.Equal([1, 2], registry.Find(id)!);
        Assert.Null(registry.Find(Guid.NewGuid()));
        registry.Remove(id);
        Assert.Null(registry.Find(id));
    }

    private static LocalModel Build(int shapes, int materials)
    {
        Vector3[] corners = [new(-0.5f, -0.5f, 0), new(0.5f, -0.5f, 0), new(0, 0.5f, 0), new(0, 0, 1)];
        int[] indices = [0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3];
        var meshes = Enumerable.Range(0, shapes).Select(index => new ImportedMesh($"part {index}", new ModelGeometry(
            [new ModelFace(corners, [.. corners.Select(static corner => Vector3.Normalize(corner))], new Vector2[4], indices) { Material = index % materials }]))).ToArray();
        var instances = meshes.Select(static (mesh, index) => new ImportedInstance(index, mesh.Name, Matrix4x4.CreateTranslation(index * 2, 0, 0))).ToArray();
        return LocalModel.Build("test.glb", DateTime.UnixEpoch, new ImportedModel("test", Enumerable.Repeat(ImportedMaterial.Default, materials).ToArray(), meshes, instances));
    }
}
