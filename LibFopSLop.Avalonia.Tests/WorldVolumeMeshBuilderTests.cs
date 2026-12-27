using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// Pins the LLVolume port (llmath/llvolume.cpp): face numbering, profile/path tessellation, holes,
/// cut faces, sculpt grids and placeholders, plus the mesh decoder's per-face tolerance.
/// </summary>
public sealed class WorldVolumeMeshBuilderTests
{
    private static (List<WorldVertex> Vertices, List<uint> Indices) Build(WorldPrimitiveParameters parameters, float detail = 4f)
    {
        var vertices = new List<WorldVertex>();
        var indices = new List<uint>();
        WorldVolumeMeshBuilder.Add(vertices, indices, CreateObject(parameters), Matrix4x4.Identity, 0, 32, null, detail);
        return (vertices, indices);
    }

    private static WorldSceneObject CreateObject(WorldPrimitiveParameters parameters)
    {
        return new WorldSceneObject(
            Guid.NewGuid(),
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            Parameters = parameters,
        };
    }

    /// <summary>Render space back to Second Life prim-local space.</summary>
    private static Vector3 Sl(Vector3 render) => new(render.X, -render.Z, render.Y);

    private static int[] Faces(List<WorldVertex> vertices) =>
        vertices.Select(vertex => vertex.MaterialSlot).Distinct().Order().ToArray();

    private static IEnumerable<Vector3> FacePositions(List<WorldVertex> vertices, int face) =>
        vertices.Where(vertex => vertex.MaterialSlot == face).Select(vertex => Sl(vertex.Position));

    private static (List<WorldVertex> Vertices, List<uint> Indices) Build(WorldPrimitiveParameters parameters, float detail, bool flatFaces)
    {
        var vertices = new List<WorldVertex>();
        var indices = new List<uint>();
        WorldVolumeMeshBuilder.Add(vertices, indices, CreateObject(parameters), Matrix4x4.Identity, 0, 32, null, detail, flatFaces);
        return (vertices, indices);
    }

    private static Dictionary<int, float> AreaByFace(List<WorldVertex> vertices, List<uint> indices)
    {
        var areas = new Dictionary<int, float>();
        for (var index = 0; index < indices.Count; index += 3)
        {
            var a = vertices[(int)indices[index]];
            var b = vertices[(int)indices[index + 1]];
            var c = vertices[(int)indices[index + 2]];
            var area = Vector3.Cross(b.Position - a.Position, c.Position - a.Position).Length() * 0.5f;
            areas[a.MaterialSlot] = areas.GetValueOrDefault(a.MaterialSlot) + area;
        }

        return areas;
    }

    [Fact]
    public void LiteFlatFacesBuildAPlainBoxFromTwelveTriangles()
    {
        // LLVolume::generate: split = detail * 0.66, so each box side is (split + 1)^2 quads and so is each cap.
        Assert.Equal(48 * 3, Build(new WorldPrimitiveParameters(), 2.5f, flatFaces: false).Indices.Count);
        Assert.Equal(108 * 3, Build(new WorldPrimitiveParameters(), 4f, flatFaces: false).Indices.Count);
        Assert.Equal(12 * 3, Build(new WorldPrimitiveParameters(), 2.5f, flatFaces: true).Indices.Count);
        Assert.Equal(12 * 3, Build(new WorldPrimitiveParameters(), 4f, flatFaces: true).Indices.Count);
    }

    public static TheoryData<string, WorldPrimitiveParameters> FlatSweeps => new()
    {
        { "box", new WorldPrimitiveParameters() },
        { "profile cut", new WorldPrimitiveParameters { ProfileBegin = 12500, ProfileEnd = 10000 } },
        { "path cut", new WorldPrimitiveParameters { PathBegin = 10000, PathEnd = 5000 } },
        { "hollow", new WorldPrimitiveParameters { ProfileHollow = 25000 } },
        { "round hole", new WorldPrimitiveParameters { ProfileCurve = 0x11, ProfileHollow = 25000 } },
        { "triangle hole, cut", new WorldPrimitiveParameters { ProfileCurve = 0x31, ProfileHollow = 20000, ProfileBegin = 6250 } },
        { "sheared", new WorldPrimitiveParameters { PathShearX = 30, PathShearY = 226 } },
        { "prism", new WorldPrimitiveParameters { ProfileCurve = 0x03 } },
        { "right prism, hollow", new WorldPrimitiveParameters { ProfileCurve = 0x04, ProfileHollow = 30000 } },
        { "turned", new WorldPrimitiveParameters { PathTwist = 40, PathTwistBegin = 40 } },
    };

    [Theory]
    [MemberData(nameof(FlatSweeps))]
    public void LiteFlatFacesKeepTheSurfaceAndItsTextureCoordinates(string name, WorldPrimitiveParameters parameters)
    {
        foreach (var detail in new[] { 1.5f, 2.5f, 4f })
        {
            var official = Build(parameters, detail, flatFaces: false);
            var flat = Build(parameters, detail, flatFaces: true);

            // Detail 1.5 has no split to begin with (1.5 * 0.66 rounds down to 0).
            Assert.True(
                detail < 2f ? flat.Indices.Count == official.Indices.Count : flat.Indices.Count < official.Indices.Count,
                $"{name} at {detail}: {flat.Indices.Count} of {official.Indices.Count}");
            // The same faces with the same area each: nothing is added or left out.
            var officialAreas = AreaByFace(official.Vertices, official.Indices);
            var flatAreas = AreaByFace(flat.Vertices, flat.Indices);
            Assert.Equal(officialAreas.Keys.Order(), flatAreas.Keys.Order());
            foreach (var (face, area) in officialAreas)
            {
                Assert.Equal(area, flatAreas[face], 4);
            }

            // Every vertex that stays is one the official mesh has, normal and texture coordinate included, so the
            // faces (flat, with coordinates linear across them) are drawn the same.
            foreach (var vertex in flat.Vertices)
            {
                Assert.True(
                    official.Vertices.Any(candidate =>
                        candidate.MaterialSlot == vertex.MaterialSlot
                        && Vector3.DistanceSquared(candidate.Position, vertex.Position) < 1e-10f
                        && Vector3.DistanceSquared(candidate.Normal, vertex.Normal) < 1e-8f
                        && Vector2.DistanceSquared(candidate.TextureCoordinate, vertex.TextureCoordinate) < 1e-10f),
                    $"{name} at {detail}: face {vertex.MaterialSlot} {vertex.Position} n {vertex.Normal} uv {vertex.TextureCoordinate}");
            }
        }
    }

    [Fact]
    public void LiteFlatFacesLeaveCurvedAndTwistedPrimsAlone()
    {
        WorldPrimitiveParameters[] shapes =
        [
            new() { PathTwist = 45 },
            new() { PathTwistBegin = -20, PathTwist = 20 },
            new() { ProfileCurve = 0x00 },
            new() { ProfileCurve = 0x05, PathCurve = 0x20 },
            new() { PathCurve = 0x20, ProfileCurve = 0x01 },
            new() { PathCurve = 0x80 },
        ];
        foreach (var shape in shapes)
        {
            var official = Build(shape, 2.5f, flatFaces: false);
            var flat = Build(shape, 2.5f, flatFaces: true);
            Assert.Equal(official.Indices, flat.Indices);
            Assert.Equal(official.Vertices.Select(vertex => vertex.Position), flat.Vertices.Select(vertex => vertex.Position));
        }
    }

    [Fact]
    public void BoxFaceZeroIsThePathBeginTopCap()
    {
        var (vertices, _) = Build(new WorldPrimitiveParameters());

        Assert.Equal([0, 1, 2, 3, 4, 5], Faces(vertices));
        // LL_FACE_PATH_BEGIN takes TOP_MASK and is built from the last path row (+Z).
        Assert.All(FacePositions(vertices, 0), position => Assert.Equal(0.5f, position.Z, 4));
        Assert.All(FacePositions(vertices, 5), position => Assert.Equal(-0.5f, position.Z, 4));
        // Outer side 0 runs from profile t = 0 (-0.5, -0.5) to t = 0.25 (0.5, -0.5): the -Y side.
        Assert.All(FacePositions(vertices, 1), position => Assert.Equal(-0.5f, position.Y, 4));
        Assert.All(
            vertices.Where(vertex => vertex.MaterialSlot == 0),
            vertex => Assert.True(Sl(vertex.Normal).Z > 0.99f));
    }

    [Fact]
    public void HollowBoxAddsTheInnerFaceBeforeTheBottomCap()
    {
        var (vertices, _) = Build(new WorldPrimitiveParameters { ProfileHollow = 25000 });

        Assert.Equal([0, 1, 2, 3, 4, 5, 6], Faces(vertices));
        // The square hole is an independent ring scaled by the hollow (0.5).
        Assert.All(FacePositions(vertices, 5), position =>
            Assert.Equal(0.25f, MathF.Max(MathF.Abs(position.X), MathF.Abs(position.Y)), 3));
        Assert.All(FacePositions(vertices, 6), position => Assert.Equal(-0.5f, position.Z, 4));
    }

    [Fact]
    public void CutBoxNumbersItsKeptSidesConsecutivelyAndKeepsCorners()
    {
        // Profile begin 0.5 keeps sides 2 and 3: top 0, sides 1-2, bottom 3, cuts 4-5.
        var (halfBox, _) = Build(new WorldPrimitiveParameters { ProfileBegin = 25000 });
        Assert.Equal([0, 1, 2, 3, 4, 5], Faces(halfBox));

        // Profile begin 0.125 starts halfway along side 0 and still keeps every corner.
        var (cut, _) = Build(new WorldPrimitiveParameters { ProfileBegin = 6250 });
        var side = FacePositions(cut, 1).ToArray();
        Assert.Contains(side, position => MathF.Abs(position.X) < 0.001f && MathF.Abs(position.Y + 0.5f) < 0.001f);
        Assert.Contains(side, position => MathF.Abs(position.X - 0.5f) < 0.001f && MathF.Abs(position.Y + 0.5f) < 0.001f);
        var all = cut.Select(vertex => Sl(vertex.Position)).ToArray();
        foreach (var corner in new[] { new Vector2(0.5f, 0.5f), new Vector2(-0.5f, 0.5f), new Vector2(-0.5f, -0.5f) })
        {
            Assert.Contains(all, position => Vector2.Distance(new Vector2(position.X, position.Y), corner) < 0.001f);
        }
    }

    [Fact]
    public void ProfileBeginCutFacesOutOfTheSolid()
    {
        // Profile begin 0.25 removes the -Y quadrant wedge; the profile-begin cut (face 5) runs from the
        // center to (0.5, -0.5) and must face into the removed wedge.
        var (vertices, _) = Build(new WorldPrimitiveParameters { ProfileBegin = 12500 });
        Assert.Equal([0, 1, 2, 3, 4, 5, 6], Faces(vertices));
        var expected = Vector3.Normalize(new Vector3(-1, -1, 0));
        Assert.All(
            vertices.Where(vertex => vertex.MaterialSlot == 5),
            vertex => Assert.True(Vector3.Dot(Sl(vertex.Normal), expected) > 0.99f, $"normal {Sl(vertex.Normal)}"));
    }

    [Theory]
    [InlineData(0x10, 0x01, 0, 0, 0)]
    [InlineData(0x10, 0x01, 25000, 0, 0)]
    [InlineData(0x10, 0x01, 0, 12500, 0)]
    [InlineData(0x10, 0x00, 25000, 0, 0)]
    [InlineData(0x10, 0x20, 30000, 0, 0)]
    [InlineData(0x10, 0x03, 20000, 10000, 0)]
    [InlineData(0x20, 0x05, 0, 0, 0)]
    [InlineData(0x20, 0x00, 0, 0, 40)]
    public void TrianglesWindTheSameWayAsTheirNormals(byte pathCurve, byte profileCurve, ushort hollow, ushort profileBegin, sbyte twist)
    {
        var (vertices, indices) = Build(new WorldPrimitiveParameters
        {
            PathCurve = pathCurve,
            ProfileCurve = profileCurve,
            ProfileHollow = hollow,
            ProfileBegin = profileBegin,
            PathTwist = twist,
            PathScaleY = pathCurve == 0x20 && profileCurve != 0x05 ? (byte)150 : (byte)100,
        });

        Assert.NotEmpty(indices);
        var agreeing = 0;
        var total = 0;
        for (var index = 0; index < indices.Count; index += 3)
        {
            var a = vertices[(int)indices[index]];
            var b = vertices[(int)indices[index + 1]];
            var c = vertices[(int)indices[index + 2]];
            var geometric = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (geometric.LengthSquared() < 1e-10f)
            {
                continue;
            }

            total++;
            if (Vector3.Dot(geometric, a.Normal + b.Normal + c.Normal) > 0)
            {
                agreeing++;
            }
        }

        // A twisted torus pinches through its own center, where a few slivers fold over.
        Assert.True(agreeing >= total * 0.99f, $"{agreeing} of {total} triangles agree with their normals");
    }

    [Fact]
    public void TwistedTorusOpensItsPathAndAddsBothCaps()
    {
        var torus = new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x00, PathScaleY = 150 };
        var (closed, _) = Build(torus);
        Assert.Equal([0], Faces(closed));

        var (twisted, _) = Build(torus with { PathTwist = 50 });
        Assert.Equal([0, 1, 2], Faces(twisted));
    }

    [Fact]
    public void LowestDetailCylinderUsesSixSidesAndTheSmallPolygonScale()
    {
        var (vertices, _) = Build(new WorldPrimitiveParameters { ProfileCurve = 0x00 }, detail: 1f);

        // Six profile sides (seven points) over a two-row line path.
        var outer = FacePositions(vertices, 1).ToArray();
        Assert.Equal(14, outer.Length);
        // tableScale[6] = 0.525 compensates the hexagon to fill the bounding box.
        Assert.All(outer, position => Assert.Equal(0.525f, new Vector2(position.X, position.Y).Length(), 3));
    }

    [Fact]
    public void HollowCircleInnerFaceUsesTheHoleVertexTextureCoordinate()
    {
        var (vertices, _) = Build(new WorldPrimitiveParameters { ProfileCurve = 0x00, ProfileHollow = 25000 });

        // Cylinder: top 0, outer 1, inner 2, bottom 3. addHole scales the hole's t by the hollow.
        Assert.Equal([0, 1, 2, 3], Faces(vertices));
        var innerU = vertices.Where(vertex => vertex.MaterialSlot == 2).Select(vertex => vertex.TextureCoordinate.X).ToArray();
        Assert.All(innerU, u => Assert.InRange(u, -1e-5f, 0.5f + 1e-5f));
        Assert.Contains(innerU, u => u > 0.45f);
        Assert.Contains(innerU, u => u < 0.05f);
    }

    [Fact]
    public void PathCircle2DiffersFromACirclePath()
    {
        var (circle, _) = Build(new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x01 });
        var (circle2, _) = Build(new WorldPrimitiveParameters { PathCurve = 0x30, ProfileCurve = 0x01 });

        Assert.NotEmpty(circle2);
        // LL_PCODE_PATH_CIRCLE2 toggles every path point's X between +0.5 and -0.5.
        var xs = circle2.Select(vertex => Sl(vertex.Position).X).ToArray();
        Assert.Contains(xs, x => x > 0.6f);
        Assert.Contains(xs, x => x < -0.6f);
        Assert.NotEqual(
            circle.Select(vertex => vertex.Position).ToArray(),
            circle2.Select(vertex => vertex.Position).ToArray());
    }

    private static WorldSculptMap GradientMap(int size, byte sculptType)
    {
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var offset = (y * size + x) * 4;
                pixels[offset] = (byte)(x * 255 / (size - 1));
                pixels[offset + 1] = (byte)(y * 255 / (size - 1));
                pixels[offset + 2] = (byte)((x + y) * 2);
                pixels[offset + 3] = 255;
            }
        }

        return new WorldSculptMap(pixels, size, size, sculptType);
    }

    private static List<WorldVertex> BuildSculpt(WorldSculptMap map, float detail)
    {
        var vertices = new List<WorldVertex>();
        var indices = new List<uint>();
        var sculpt = CreateObject(new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x00, PathScaleY = 150 });
        WorldVolumeMeshBuilder.AddSculpt(vertices, indices, sculpt, map, Matrix4x4.Identity, 0, 8, detail);
        return vertices;
    }

    [Fact]
    public void FullDetailSculptGridIsThirtyThreeByThirtyThree()
    {
        var vertices = BuildSculpt(GradientMap(64, 3), 4f);

        Assert.Equal([0], Faces(vertices));
        Assert.Equal(33 * 33, vertices.Count);
    }

    [Fact]
    public void SculptTypeNoneBuildsTheClampedPlaneGridIncludingTheMirrorFlag()
    {
        // LL_SCULPT_TYPE_NONE with a sculpt texture (seen as type 0 and 128 = none + mirror on worn linksets)
        // still maps the texture; its vertices clamp at every edge exactly like a plane sculpt.
        var plane = BuildSculpt(GradientMap(64, 3), 4f);
        var none = BuildSculpt(GradientMap(64, 0), 4f);
        var mirroredNone = BuildSculpt(GradientMap(64, 0x80), 4f);
        var mirroredPlane = BuildSculpt(GradientMap(64, 3 | 0x80), 4f);

        Assert.Equal(33 * 33, none.Count);
        Assert.Equal(plane.Select(vertex => vertex.Position), none.Select(vertex => vertex.Position));
        Assert.Equal(mirroredPlane.Select(vertex => vertex.Position), mirroredNone.Select(vertex => vertex.Position));
        Assert.NotEqual(none.Select(vertex => vertex.Position), mirroredNone.Select(vertex => vertex.Position));
    }

    [Fact]
    public void DegenerateSculptBecomesTheSpherePlaceholder()
    {
        var pixels = Enumerable.Repeat((byte)128, 32 * 32 * 4).ToArray();
        var map = new WorldSculptMap(pixels, 32, 32, 1);

        var placeholder = BuildSculpt(map, 4f);
        Assert.NotEmpty(placeholder);
        Assert.All(placeholder, vertex => Assert.Equal(0.3f, Sl(vertex.Position).Length(), 3));

        // The lowest LOD skips the area test (legacy content), keeping the collapsed map.
        var lowest = BuildSculpt(map, 1f);
        Assert.All(lowest, vertex => Assert.True(Sl(vertex.Position).Length() < 0.01f));
    }

    /// <summary>Every point in another corner: the triangles overlap in many times the area of the box around them.</summary>
    private static WorldSculptMap NoiseMap()
    {
        var random = new Random(5);
        var pixels = new byte[64 * 64 * 4];
        for (var index = 0; index < pixels.Length; index++)
        {
            pixels[index] = random.Next(2) == 0 ? byte.MinValue : byte.MaxValue;
        }

        return new WorldSculptMap(pixels, 64, 64, 3);
    }

    [Fact]
    public void ASculptMadeOfNoiseIsNotDrawn()
    {
        Assert.Empty(BuildSculpt(NoiseMap(), 2.5f));
        // Up close it exceeds the older limit for the whole area and is the sphere
        Assert.All(BuildSculpt(NoiseMap(), 4f), vertex => Assert.Equal(0.3f, Sl(vertex.Position).Length(), 3));
    }

    [Fact]
    public void ANoisySculptLeavesOtherShapesOfTheSameMeshAlone()
    {
        var vertices = new List<WorldVertex>();
        var indices = new List<uint>();
        var sculpt = CreateObject(new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x00, PathScaleY = 150 });
        WorldVolumeMeshBuilder.AddSculpt(vertices, indices, sculpt, GradientMap(64, 3), Matrix4x4.Identity, 0, 8, 2.5f);
        var before = (vertices.Count, indices.Count);

        WorldVolumeMeshBuilder.AddSculpt(vertices, indices, sculpt, NoiseMap(), Matrix4x4.Identity, 0, 8, 2.5f);

        Assert.Equal(before, (vertices.Count, indices.Count));
    }

    [Fact]
    public void SculptMapIsStoredBottomUp()
    {
        using var bitmap = new SKBitmap(32, 32, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                // Image row 0 (top) is dark, the bottom row bright.
                bitmap.SetPixel(x, y, new SKColor(128, (byte)(y * 255 / (bitmap.Height - 1)), 128));
            }
        }

        var texture = TestJpeg2000.Encode(bitmap);

        var map = SecondLifeAssetMeshDecoder.DecodeSculptMap(texture, 3).SculptMap!;
        var firstRowGreen = map.Rgba[1];
        var lastRowGreen = map.Rgba[(31 * 32) * 4 + 1];
        Assert.True(firstRowGreen > 200, $"map row 0 green {firstRowGreen}");
        Assert.True(lastRowGreen < 55, $"map row 31 green {lastRowGreen}");
    }

    [Fact]
    public void MeshMirrorNegatesTheWholePositionAndNormal()
    {
        var position = new Vector3(1, 2, 3);
        var normal = new Vector3(0, 0, 1);
        SecondLifeAssetMeshDecoder.ApplyMeshSculptFlags(0x80 | 0x05, ref position, ref normal);
        Assert.Equal(new Vector3(-1, -2, -3), position);
        Assert.Equal(new Vector3(0, 0, -1), normal);
        Assert.True(SecondLifeAssetMeshDecoder.MeshSculptFlagsReverseWinding(0x80 | 0x05));

        position = new Vector3(1, 2, 3);
        normal = new Vector3(0, 0, 1);
        SecondLifeAssetMeshDecoder.ApplyMeshSculptFlags(0xC0 | 0x05, ref position, ref normal);
        Assert.Equal(new Vector3(-1, -2, -3), position);
        Assert.Equal(new Vector3(0, 0, 1), normal);
        Assert.False(SecondLifeAssetMeshDecoder.MeshSculptFlagsReverseWinding(0xC0 | 0x05));
    }

    [Fact]
    public void OneBadMeshFaceDoesNotFailTheMesh()
    {
        var good = MeshFace([0, 1, 2]);
        var empty = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["Position"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(new byte[18]),
            ["TriangleList"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(Array.Empty<byte>()),
            ["PositionDomain"] = Domain(),
        });
        // One out-of-range triangle and one valid triangle, plus a dangling index.
        var partial = MeshFace([0, 1, 7, 2, 1, 0, 1]);
        var asset = MeshAsset([good, empty, partial]);

        var mesh = SecondLifeAssetMeshDecoder.DecodeMesh(asset, 3);

        Assert.Equal(6, mesh.Positions.Length);
        Assert.Equal(new uint[] { 0, 1, 2, 5, 4, 3 }, mesh.Indices);
        // The empty face still consumes material slot 1.
        Assert.Equal(new[] { 0, 0, 0, 2, 2, 2 }, mesh.MaterialSlots);
    }

    [Fact]
    public void AttachmentPointOffsetIsScaledByTheParentJoint()
    {
        var pose = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(ReadOnlySpan<byte>.Empty, null);
        var attachmentPoint = SecondLifeAvatarGeometryBuilder.GetAttachmentPoint(2)!;
        var attachment = CreateObject(new WorldPrimitiveParameters()) with { AttachmentPoint = 2 };
        var boneIndex = SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf(attachmentPoint.Joint);

        var world = WorldAttachmentTransforms.Compose(attachment, attachmentPoint, pose, Matrix4x4.Identity);

        var expected = pose.WorldPositions[boneIndex]
            + Vector3.Transform(attachmentPoint.Position * pose.LocalScales[boneIndex], pose.WorldRotations[boneIndex]);
        Assert.True(Vector3.Distance(expected, world.Translation) < 0.0001f);
    }

    [Fact]
    public void TreeLodFactorCoarsensTrees()
    {
        var scale = new Vector3(3, 3, 10);
        var fine = WorldFoliageMeshBuilder.SelectTreeLod(scale, 0, 30f, 1.0f, 1.0f);
        var coarse = WorldFoliageMeshBuilder.SelectTreeLod(scale, 0, 30f, 0.5f, 1.0f);

        Assert.Equal(1, fine);
        Assert.Equal(3, coarse);
        Assert.Equal(0, WorldFoliageMeshBuilder.SelectTreeLod(scale, 0, 5f, 0.5f, 1.0f));
    }

    [Fact]
    public void GrassNormalTakesZBeforeNormalising()
    {
        var grass = new WorldSceneObject(
            Guid.NewGuid(),
            1,
            0,
            new Vector3(10, 10, 20),
            Quaternion.Identity,
            new Vector3(4, 4, 1),
            WorldPrimitiveShape.Grass,
            Vector4.One);
        var vertices = new List<WorldVertex>();
        var indices = new List<uint>();
        WorldFoliageMeshBuilder.Add(vertices, indices, grass, Matrix4x4.CreateScale(grass.Scale) * Matrix4x4.CreateTranslation(grass.Position), 0, null, 32);

        Assert.True(vertices.Count >= 8);
        for (var blade = 0; blade + 7 < vertices.Count; blade += 8)
        {
            var bottom = Sl(vertices[blade].Position);
            var top = Sl(vertices[blade + 2].Position);
            var otherBottom = Sl(vertices[blade + 4].Position);
            var raw = Vector3.Cross(bottom - top, top - otherBottom);
            var expected = Vector3.Normalize(new Vector3(raw.X, raw.Y, 0.75f));
            Assert.True(Vector3.Distance(expected, Sl(vertices[blade].Normal)) < 0.001f, $"blade {blade / 8}: {Sl(vertices[blade].Normal)} vs {expected}");
        }
    }

    private static LlsdXml.Map Domain()
    {
        static LlsdXml.Array Vector(double value) => new([
            new LlsdXml.Scalar<double>(value),
            new LlsdXml.Scalar<double>(value),
            new LlsdXml.Scalar<double>(value),
        ]);
        return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["Min"] = Vector(-0.5),
            ["Max"] = Vector(0.5),
        });
    }

    private static LlsdXml.Map MeshFace(ushort[] triangleList)
    {
        var positions = new byte[18];
        BinaryPrimitives.WriteUInt16LittleEndian(positions.AsSpan(6, 2), 65535);
        BinaryPrimitives.WriteUInt16LittleEndian(positions.AsSpan(14, 2), 65535);
        var triangles = new byte[triangleList.Length * 2];
        for (var index = 0; index < triangleList.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(triangles.AsSpan(index * 2, 2), triangleList[index]);
        }

        return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["Position"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(positions),
            ["TriangleList"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(triangles),
            ["PositionDomain"] = Domain(),
        });
    }

    private static byte[] MeshAsset(LlsdXml.Value[] faces)
    {
        var body = LlsdBinary.Write(new LlsdXml.Array(faces), includeHeader: false);
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(body);
        }

        var block = output.ToArray();
        var header = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["high_lod"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["offset"] = new LlsdXml.Scalar<int>(0),
                ["size"] = new LlsdXml.Scalar<int>(block.Length),
            }),
        });
        return [.. LlsdBinary.Write(header, false), .. block];
    }
}
