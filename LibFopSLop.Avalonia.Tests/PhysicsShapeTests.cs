using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using LibFopSLop.Client.Models;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PhysicsShapeTests
{
    [Fact]
    public void ConvexHullOfACubeIgnoresInteriorPointsAndFacesOutward()
    {
        var points = new List<Vector3>();
        for (var index = 0; index < 8; index++)
        {
            points.Add(new Vector3((index & 1) == 0 ? -1 : 1, (index & 2) == 0 ? -1 : 1, (index & 4) == 0 ? -1 : 1));
        }

        points.Add(Vector3.Zero);
        points.Add(new Vector3(0.5f, -0.25f, 0.1f));
        var triangles = new List<Vector3>();

        Assert.True(ConvexHull3D.Build(points.ToArray(), triangles));

        Assert.Equal(12 * 3, triangles.Count);
        for (var index = 0; index < triangles.Count; index += 3)
        {
            var normal = Vector3.Cross(triangles[index + 1] - triangles[index], triangles[index + 2] - triangles[index]);
            var centroid = (triangles[index] + triangles[index + 1] + triangles[index + 2]) / 3f;
            Assert.True(Vector3.Dot(normal, centroid) > 0f);
            Assert.DoesNotContain(Vector3.Zero, triangles.Skip(index).Take(3));
        }
    }

    [Fact]
    public void CoplanarPointsHaveNoHull()
    {
        Vector3[] points = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, new(1, 1, 0)];

        Assert.False(ConvexHull3D.Build(points, []));
    }

    [Fact]
    public void DefaultBoxIsAnImplicitBoxAndCostColoursFollowTheRamp()
    {
        var box = WorldVolumeMeshBuilder.PhysicsVolumeParams(Object(new WorldPrimitiveParameters(), new Vector3(1f)));

        var spec = SecondLifePhysicsShapes.Determine(box, new Vector3(1f), isMesh: false, isSculpt: false, hasDecomposition: false, forceConvex: false);

        Assert.Equal(PhysicsShapeKind.Box, spec.Kind);
        Assert.Equal(SecondLifePhysicsShapes.CostLowColor, SecondLifePhysicsShapes.CostColor(0f));
        Assert.Equal(SecondLifePhysicsShapes.CostMidColor, SecondLifePhysicsShapes.CostColor(SecondLifePhysicsShapes.CostHighThreshold * MathF.Log(2f)), new Vector4Comparer());
    }

    [Fact]
    public void ShapeClassificationFollowsDeterminePhysicsShape()
    {
        var sphere = WorldVolumeMeshBuilder.CanonicalVolume(sphere: true);
        var cylinder = WorldVolumeMeshBuilder.CanonicalVolume(sphere: false);
        var hollowBox = WorldVolumeMeshBuilder.PhysicsVolumeParams(Object(new WorldPrimitiveParameters { ProfileHollow = 25000 }, Vector3.One));

        Assert.Equal(PhysicsShapeKind.Sphere, Determine(sphere, new Vector3(2f)).Kind);
        Assert.Equal(PhysicsShapeKind.Cylinder, Determine(cylinder, new Vector3(1f, 1f, 3f)).Kind);
        Assert.Equal(PhysicsShapeKind.Box, Determine(sphere, new Vector3(0.1f, 0.1f, 2f)).Kind);
        Assert.Equal(PhysicsShapeKind.PrimMesh, Determine(hollowBox, new Vector3(4f)).Kind);
        Assert.Equal(PhysicsShapeKind.UserConvex, SecondLifePhysicsShapes.Determine(hollowBox, new Vector3(4f), false, false, false, forceConvex: true).Kind);
        Assert.Equal(PhysicsShapeKind.UserMesh, SecondLifePhysicsShapes.Determine(hollowBox, new Vector3(4f), isMesh: true, false, hasDecomposition: false, false).Kind);
        Assert.Equal(PhysicsShapeKind.PrimConvex, SecondLifePhysicsShapes.Determine(hollowBox, new Vector3(0.3f, 4f, 4f), isMesh: true, false, hasDecomposition: false, false).Kind);
        Assert.Equal(1, SecondLifePhysicsShapes.PhysicsDetail(new Vector3(5f)));
        Assert.Equal(3, SecondLifePhysicsShapes.PhysicsDetail(new Vector3(30f)));
    }

    [Fact]
    public void DecompositionDequantizesHullsAndBaseHull()
    {
        var positions = new byte[4 * 6];
        WritePoint(positions, 0, 0, 0, 0);
        WritePoint(positions, 1, 65535, 0, 0);
        WritePoint(positions, 2, 0, 65535, 0);
        WritePoint(positions, 3, 0, 0, 65535);
        var block = Compress(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["HullList"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(new byte[] { 4 }),
            ["Positions"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(positions),
            ["BoundingVerts"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(positions),
        }));

        var (hulls, baseHull) = SecondLifeAssetMeshDecoder.DecodeDecomposition(block);

        var hull = Assert.Single(hulls);
        Assert.Equal(new Vector3(-0.5f), hull[0]);
        Assert.Equal(new Vector3(0.5f, -0.5f, -0.5f), hull[1]);
        Assert.Equal(4, baseHull.Length);
        Assert.Equal(new Vector3(-0.5f, -0.5f, 0.5f), baseHull[3]);
    }

    [Fact]
    public void BuilderDrawsBoxesWithoutWireframeAndPrimMeshesWithIt()
    {
        var builder = new WorldPhysicsShapeBuilder();
        var box = Object(new WorldPrimitiveParameters(), new Vector3(2f));
        var hollow = Object(new WorldPrimitiveParameters { ProfileHollow = 25000 }, new Vector3(4f));
        var none = Object(new WorldPrimitiveParameters(), Vector3.One);

        var overlay = builder.Build(
        [
            new PhysicsShapeInput(box, Matrix4x4.CreateScale(box.Scale), SecondLifePhysicsShapes.ShapeTypePrim, 0f, null),
            new PhysicsShapeInput(hollow, Matrix4x4.CreateScale(hollow.Scale), SecondLifePhysicsShapes.ShapeTypePrim, 200f, null),
            new PhysicsShapeInput(none, Matrix4x4.Identity, SecondLifePhysicsShapes.ShapeTypeNone, 0f, null),
        ]);

        Assert.Equal(2, overlay.ObjectCount);
        Assert.Equal(2, overlay.FillRanges.Count);
        Assert.Equal(36, overlay.FillRanges[0].VertexCount);
        Assert.Equal(SecondLifePhysicsShapes.CostLowColor, overlay.FillRanges[0].Color);
        var lines = Assert.Single(overlay.LineRanges);
        Assert.Equal(overlay.FillRanges[1].VertexCount * 2, lines.VertexCount);
        Assert.Equal(SecondLifePhysicsShapes.CostColor(200f) * 0.5f, lines.Color);
    }

    private static PhysicsShapeSpec Determine(WorldVolumeMeshBuilder.VolumeParams volume, Vector3 scale) =>
        SecondLifePhysicsShapes.Determine(volume, scale, isMesh: false, isSculpt: false, hasDecomposition: false, forceConvex: false);

    [Fact]
    public void VolumeFaceCountMatchesThePrimTextureEntryCount()
    {
        // LLVolume face counts for the default prims (one TE per volume face).
        Assert.Equal(6, WorldVolumeMeshBuilder.VolumeFaceCount(Object(new WorldPrimitiveParameters(), Vector3.One)));
        Assert.Equal(7, WorldVolumeMeshBuilder.VolumeFaceCount(Object(new WorldPrimitiveParameters { ProfileHollow = 25000 }, Vector3.One)));
        Assert.Equal(3, WorldVolumeMeshBuilder.VolumeFaceCount(Object(new WorldPrimitiveParameters(), Vector3.One) with { Shape = WorldPrimitiveShape.Cylinder }));
        Assert.Equal(1, WorldVolumeMeshBuilder.VolumeFaceCount(Object(new WorldPrimitiveParameters(), Vector3.One) with { Shape = WorldPrimitiveShape.Sphere }));
        Assert.Equal(0, WorldVolumeMeshBuilder.VolumeFaceCount(Object(new WorldPrimitiveParameters(), Vector3.One) with { Shape = WorldPrimitiveShape.Avatar }));
    }

    [Fact]
    public void OnlyFacesThatExistAskForTextures()
    {
        var entry = Enumerable.Repeat(new WorldSurfaceMaterial { Color = Vector4.One }, 45).ToArray();
        var box = Object(new WorldPrimitiveParameters(), Vector3.One) with { FaceMaterials = entry };
        Assert.Equal(6, WorldVolumeMeshBuilder.TexturedFaceCount(box));
        Assert.Equal(7, WorldVolumeMeshBuilder.TexturedFaceCount(box with { Parameters = new WorldPrimitiveParameters { ProfileHollow = 25000 } }));
        Assert.Equal(1, WorldVolumeMeshBuilder.TexturedFaceCount(box with { GeometryAssetId = Guid.NewGuid(), SculptType = 1 }));
        Assert.Equal(45, WorldVolumeMeshBuilder.TexturedFaceCount(box with { Shape = WorldPrimitiveShape.Avatar }));
        Assert.Equal(1, WorldVolumeMeshBuilder.TexturedFaceCount(box with { FaceMaterials = entry[..1] }));

        // LL_SCULPT_MESH_MAX_FACES until the mesh is here, then its own
        var mesh = box with { GeometryAssetId = Guid.NewGuid(), SculptType = 5 };
        Assert.Equal(8, WorldVolumeMeshBuilder.TexturedFaceCount(mesh));
        var shape = new WorldObjectMesh([], [], [], []) { MaterialSlots = [0, 0, 2] };
        Assert.Equal(3, shape.MaterialSlotCount);
        Assert.Equal(3, WorldVolumeMeshBuilder.TexturedFaceCount(mesh with { Geometry = shape }));
    }

    private static WorldSceneObject Object(WorldPrimitiveParameters parameters, Vector3 scale) =>
        new(Guid.NewGuid(), 1, 0, Vector3.Zero, Quaternion.Identity, scale, WorldPrimitiveShape.Box, Vector4.One)
        {
            Parameters = parameters,
        };

    private static void WritePoint(byte[] target, int index, ushort x, ushort y, ushort z)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(index * 6), x);
        BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan((index * 6) + 2), y);
        BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan((index * 6) + 4), z);
    }

    private static byte[] Compress(LlsdXml.Value value)
    {
        var body = LlsdBinary.Write(value, includeHeader: false);
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(body);
        }

        return output.ToArray();
    }

    private sealed class Vector4Comparer : IEqualityComparer<Vector4>
    {
        public bool Equals(Vector4 x, Vector4 y) => Vector4.Distance(x, y) < 1e-4f;

        public int GetHashCode(Vector4 obj) => 0;
    }
}
