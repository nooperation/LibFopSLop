using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldAssetMeshDecoderTests
{
    private static readonly Guid s_gltfTextureId = Guid.Parse("9B2A6E5F-4C3D-4A1B-8C7D-6E5F4A3B2C1D");

    [Fact]
    public void MeshAssetDecodesQuantizedGeometryAndTextureCoordinates()
    {
        var asset = CreateMeshAsset();

        var mesh = SecondLifeAssetMeshDecoder.DecodeMesh(asset);

        Assert.Equal(3, mesh.Positions.Length);
        Assert.Equal(new uint[] { 0, 1, 2 }, mesh.Indices);
        Assert.InRange(mesh.Positions[0].X, -0.50001f, -0.49999f);
        Assert.InRange(mesh.Positions[0].Y, -0.50001f, -0.49999f);
        Assert.InRange(mesh.Positions[0].Z, -0.00001f, 0.00001f);
        Assert.Equal(0.5f, mesh.Positions[1].X);
        Assert.Equal(0.5f, mesh.Positions[2].Y);
        Assert.Equal(new[] { 0, 0, 0 }, mesh.MaterialSlots);
        Assert.All(mesh.Normals, normal => Assert.True(normal.Z > 0.99f));
    }

    [Fact]
    public void MeshAssetWithDeprecatedBinaryHeaderKeepsLodOffsetsAligned()
    {
        var asset = CreateMeshAsset(includeHeader: true);

        var mesh = SecondLifeAssetMeshDecoder.DecodeMesh(asset);

        Assert.Equal(3, mesh.Positions.Length);
        Assert.Equal(-0.5f, mesh.Positions[0].X);
    }

    [Fact]
    public void MeshAssetDecodesSkinBindingsAndVertexWeights()
    {
        var asset = CreateMeshAsset(includeSkin: true);

        var mesh = SecondLifeAssetMeshDecoder.DecodeMesh(asset);

        var skin = Assert.IsType<WorldMeshSkin>(mesh.Skin);
        Assert.Equal(new[] { "mPelvis", "mTorso" }, skin.JointNames);
        Assert.Equal(Matrix4x4.Identity, skin.InverseBindMatrices[0]);
        Assert.Equal(Matrix4x4.Identity, skin.BindShapeMatrix);
        var weights = Assert.IsType<WorldMeshSkinWeights>(mesh.SkinWeights);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0 }, weights.JointIndices);
        Assert.Equal(0.999f, weights.Weights[0].X, 3);
        Assert.Equal(0.5f, weights.Weights[1].X, 3);
        Assert.Equal(0.5f, weights.Weights[2].X, 3);
        Assert.Equal(0.5f, weights.Weights[2].Y, 3);
    }

    [Fact]
    public void MeshAssetSelectsTheRequestedLodAndDefaultsToMedium()
    {
        var asset = CreateMeshAsset();

        var medium = SecondLifeAssetMeshDecoder.DecodeMesh(asset);
        var high = SecondLifeAssetMeshDecoder.DecodeMesh(asset, 3);

        Assert.Equal(-0.5f, medium.Positions[0].X);
        Assert.Equal(2, high.Positions[0].X);
    }

    [Fact]
    public void GltfAssetDecodesExternalBuffersNodeTransformsAndSecondLifeCoordinates()
    {
        var fixture = CreateGltfAsset();
        var bufferId = Assert.Single(SecondLifeGltfMeshDecoder.ReadBufferAssetIds(fixture.Asset));
        var imageId = Assert.Single(SecondLifeGltfMeshDecoder.ReadImageAssetIds(fixture.Asset));

        var mesh = SecondLifeGltfMeshDecoder.Decode(fixture.Asset, [fixture.Buffer]);

        Assert.Equal(fixture.BufferId, bufferId);
        Assert.Equal(s_gltfTextureId, imageId);
        Assert.Equal(new uint[] { 0, 1, 2 }, mesh.Indices);
        Assert.Equal(2, mesh.Positions[0].X);
        Assert.Equal(-3, mesh.Positions[0].Y);
        Assert.InRange(mesh.Positions[0].Z, 1.99999f, 2.00001f);
        Assert.Equal(new[] { 0, 0, 0 }, mesh.MaterialSlots);
        var textureCoordinates1 = Assert.IsType<Vector2[]>(mesh.TextureCoordinates1);
        Assert.Equal(new Vector2(0.25f, 0.5f), textureCoordinates1[0]);
        Assert.Equal(new Vector2(0.75f, 0.75f), textureCoordinates1[1]);
        var textureCoordinates2 = Assert.IsType<Vector2[]>(mesh.TextureCoordinates2);
        Assert.Equal(new Vector2(0.1f, 0.8f), textureCoordinates2[0]);
        var textureCoordinates3 = Assert.IsType<Vector2[]>(mesh.TextureCoordinates3);
        Assert.Equal(new Vector2(0.4f, 0.7f), textureCoordinates3[0]);
        var material = Assert.Single(mesh.Materials);
        Assert.Equal(1, material.TextureCoordinateSet);
        Assert.Equal(3, material.NormalTextureCoordinateSet);
        Assert.Equal(s_gltfTextureId, material.TextureId);
        Assert.Equal(s_gltfTextureId, material.NormalTextureId);
        Assert.Equal(0.6f, material.NormalScale);
        Assert.Equal(s_gltfTextureId, material.PbrMetallicRoughnessTextureId);
        Assert.Equal(2, material.PbrMetallicRoughnessTextureCoordinateSet);
        Assert.Equal(s_gltfTextureId, material.PbrEmissiveTextureId);
        Assert.Equal(2, material.PbrEmissiveTextureCoordinateSet);
        Assert.Equal(s_gltfTextureId, material.OcclusionTextureId);
        Assert.Equal(3, material.OcclusionTextureCoordinateSet);
        Assert.Equal(new WorldTextureTransform(new Vector2(4, 5), new Vector2(0.1f, 0.2f), 0.25f), material.OcclusionTextureTransform);
        Assert.Equal(0.4f, material.OcclusionStrength);
        Assert.Equal(new Vector4(0.2f, 0.3f, 0.4f, 0.5f), material.Color);
        Assert.Equal(new Vector2(2, 3), material.TextureScale);
        Assert.Equal(new Vector2(0.25f, 0.5f), material.TextureOffset);
        Assert.Equal(0.5f, material.TextureRotation);
        Assert.Equal(0.25f, material.Metallic);
        Assert.Equal(0.75f, material.Roughness);
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), material.EmissiveColor);
        Assert.Equal(WorldAlphaMode.Mask, material.AlphaMode);
        Assert.Equal(0.25f, material.AlphaCutoff);
        Assert.True(material.DoubleSided);
        Assert.All(mesh.Normals, normal => Assert.True(float.IsFinite(normal.X) && float.IsFinite(normal.Y) && float.IsFinite(normal.Z)));
    }

    [Fact]
    public void GltfSkinnedMeshAppliesBindPoseJointAndIgnoresMeshNodeTransform()
    {
        var fixture = CreateSkinnedGltfAsset();

        var mesh = SecondLifeGltfMeshDecoder.Decode(fixture.Asset, [fixture.Buffer]);

        Assert.Equal(3, mesh.Positions.Length);
        Assert.Equal(11f, mesh.Positions[0].X);
        Assert.Equal(10f, mesh.Positions[1].X);
        Assert.Equal(1f, mesh.Positions[1].Z);
        Assert.Equal(-1f, mesh.Positions[2].Y);
        Assert.All(mesh.Positions, position => Assert.True(float.IsFinite(position.X)));
    }

    [Fact]
    public void GltfMaterialRejectsTextureCoordinateSetsBeyondUv3()
    {
        var fixture = CreateGltfAsset();
        var invalidAsset = System.Text.Encoding.UTF8.GetString(fixture.Asset)
            .Replace("\"texCoord\":3", "\"texCoord\":4", StringComparison.Ordinal);

        var exception = Assert.Throws<FormatException>(() =>
            SecondLifeGltfMeshDecoder.Decode(System.Text.Encoding.UTF8.GetBytes(invalidAsset), [fixture.Buffer]));

        Assert.Equal("GltfTextureCoordinateSetUnsupported", exception.Message);
    }

    [Fact]
    public void SculptTextureDecodesTopologyAndHonorsInvertAndMirrorFlags()
    {
        using var bitmap = new SKBitmap(32, 32);
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                bitmap.SetPixel(x, y, new SKColor(
                    (byte)(x * 255 / (bitmap.Width - 1)),
                    (byte)(y * 255 / (bitmap.Height - 1)),
                    128));
            }
        }

        var texture = TestJpeg2000.Encode(bitmap);

        var regular = SecondLifeAssetMeshDecoder.DecodeSculpt(texture, 3);
        var inverted = SecondLifeAssetMeshDecoder.DecodeSculpt(texture, 3 | 0x40);
        var mirrored = SecondLifeAssetMeshDecoder.DecodeSculpt(texture, 3 | 0x80);
        var sphere = SecondLifeAssetMeshDecoder.DecodeSculpt(texture, 1);
        var mapMesh = SecondLifeAssetMeshDecoder.DecodeSculptMap(texture, 3);
        Assert.Empty(mapMesh.Positions);
        Assert.Empty(mapMesh.Indices);
        Assert.NotNull(mapMesh.SculptMap);
        Assert.Equal(32, mapMesh.SculptMap.Width);
        Assert.Equal(32, mapMesh.SculptMap.Height);
        Assert.Equal(3, mapMesh.SculptMap.SculptType);
        // Type none (with or without flags) is a valid sculpt, not a decode failure.
        Assert.Equal(0x80, SecondLifeAssetMeshDecoder.DecodeSculptMap(texture, 0x80).SculptMap!.SculptType);
        Assert.Equal(1024, SecondLifeAssetMeshDecoder.DecodeSculpt(texture, 0).Positions.Length);

        Assert.Equal(1024, regular.Positions.Length);
        Assert.Equal(5766, regular.Indices.Length);
        Assert.Equal(regular.Indices, inverted.Indices);
        Assert.True(inverted.Positions[0].X > regular.Positions[0].X + 0.8f);
        Assert.InRange(System.Numerics.Vector3.Distance(regular.Positions[0], mirrored.Positions[0]), 0, 0.04f);
        Assert.All(sphere.Positions.Take(32), position => Assert.InRange(position.X, sphere.Positions[0].X - 0.08f, sphere.Positions[0].X + 0.08f));
        Assert.All(sphere.Positions.Skip(31 * 32).Take(32), position => Assert.InRange(position.X, sphere.Positions[31 * 32].X - 0.08f, sphere.Positions[31 * 32].X + 0.08f));
        Assert.All(regular.Positions, position =>
        {
            Assert.InRange(position.X, -0.51f, 0.51f);
            Assert.InRange(position.Y, -0.51f, 0.51f);
            Assert.InRange(position.Z, -0.51f, 0.51f);
        });
    }

    [Fact]
    public void SculptMapBuildsPathProfileGeometryWithContinuousTextureCoordinates()
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var offset = (y * size + x) * 4;
                pixels[offset] = (byte)(x * 4);
                pixels[offset + 1] = (byte)(y * 4);
                pixels[offset + 2] = 128;
                pixels[offset + 3] = byte.MaxValue;
            }
        }

        var scene = new WorldScene();
        var objectId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        scene.AddOrUpdate(new WorldSceneObject(
            objectId,
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            // Sculpted prims carry a circle path and circle profile.
            Parameters = new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x00, PathScaleY = 150 },
            GeometryAssetId = assetId,
            Geometry = new WorldObjectMesh([], [], [], [])
            {
                SculptMap = new WorldSculptMap(pixels, size, size, 3),
            },
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 32);

        Assert.NotEmpty(mesh.Vertices);
        Assert.True(mesh.Vertices.Select(vertex => vertex.TextureCoordinate.Y).Distinct().Count() > 4);
        Assert.All(mesh.Vertices, vertex =>
        {
            // Sculpted surfaces use the viewer's face coordinate order (LLVolumeFace::createSide
            // sets tc = (ss, tt)): S is the profile coordinate and T is the path coordinate.
            Assert.InRange(vertex.TextureCoordinate.X, 0, 1);
            Assert.InRange(vertex.TextureCoordinate.Y, 0, 1);
            Assert.True(float.IsFinite(vertex.Normal.X) && float.IsFinite(vertex.Normal.Y) && float.IsFinite(vertex.Normal.Z));
        });
    }

    [Fact]
    public void SculptSideTrianglesFaceOutward()
    {
        // A plane sculpt (R -> local X, G -> local Y). Sculpt maps are stored bottom-up as the
        // viewer's LLImageRaw is, so row 0 is the bottom of the image and G grows upward.
        const int size = 32;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var offset = (y * size + x) * 4;
                pixels[offset] = (byte)(x * 8);
                pixels[offset + 1] = (byte)(y * 8);
                pixels[offset + 2] = 128;
                pixels[offset + 3] = byte.MaxValue;
            }
        }

        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldSceneObject(
            Guid.NewGuid(),
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            Parameters = new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x00, PathScaleY = 150 },
            GeometryAssetId = Guid.NewGuid(),
            Geometry = new WorldObjectMesh([], [], [], [])
            {
                SculptMap = new WorldSculptMap(pixels, size, size, 3),
            },
        });

        var mesh = WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 32);
        Assert.NotEmpty(mesh.Indices);

        // With X growing along the profile and Y along the path, the official (BL,TR,TL) winding faces
        // Second Life +Z, which is render-space +Y.
        var triangleNormal = Vector3.Cross(
            mesh.Vertices[mesh.Indices[1]].Position - mesh.Vertices[mesh.Indices[0]].Position,
            mesh.Vertices[mesh.Indices[2]].Position - mesh.Vertices[mesh.Indices[0]].Position);
        Assert.True(triangleNormal.Y > 0, $"sculpt triangle normal Y was {triangleNormal.Y}");
        Assert.True(mesh.Vertices[mesh.Indices[0]].Normal.Y > 0);
    }

    [Fact]
    public void SceneRejectsGeometryForAReplacedAsset()
    {
        var scene = new WorldScene();
        var objectId = Guid.NewGuid();
        var firstAsset = Guid.NewGuid();
        var secondAsset = Guid.NewGuid();
        var worldObject = new WorldSceneObject(
            objectId,
            1,
            0,
            System.Numerics.Vector3.Zero,
            System.Numerics.Quaternion.Identity,
            System.Numerics.Vector3.One,
            WorldPrimitiveShape.Box,
            System.Numerics.Vector4.One)
        {
            GeometryAssetId = firstAsset,
        };
        scene.AddOrUpdate(worldObject);
        scene.AddOrUpdate(worldObject with { GeometryAssetId = secondAsset });
        var geometry = new WorldObjectMesh(
            [System.Numerics.Vector3.Zero],
            [System.Numerics.Vector3.UnitZ],
            [System.Numerics.Vector2.Zero],
            []);

        var applied = scene.ApplyGeometry(objectId, firstAsset, geometry);

        Assert.False(applied);
        Assert.Null(Assert.Single(scene.Capture().Objects).Geometry);
    }

    [Fact]
    public void SceneRejectsGeometryForAReplacedLodOrRegionGeneration()
    {
        var objectId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var scene = new WorldScene();
        var worldObject = new WorldSceneObject(
            objectId,
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            GeometryAssetId = assetId,
            GeometryLod = 3,
        };
        scene.AddOrUpdate(worldObject);
        var requestedGeneration = scene.Capture().Generation;
        var geometry = new WorldObjectMesh([], [], [], []);
        scene.AddOrUpdate(worldObject with { GeometryLod = 2 });

        Assert.False(scene.ApplyGeometry(objectId, assetId, geometry, 3, requestedGeneration));

        scene.Clear();
        scene.AddOrUpdate(worldObject with { GeometryLod = 2 });
        Assert.False(scene.ApplyGeometry(objectId, assetId, geometry, 2, requestedGeneration));
        Assert.Null(Assert.Single(scene.Capture().Objects).Geometry);
    }

    [Fact]
    public void RetaggingLodKeepsThePreviousGeometryUntilTheNewGeometryArrives()
    {
        var objectId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var scene = new WorldScene();
        var worldObject = new WorldSceneObject(
            objectId,
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            GeometryAssetId = assetId,
            GeometryLod = 3,
        };
        scene.AddOrUpdate(worldObject);
        var previous = new WorldObjectMesh([Vector3.Zero], [Vector3.UnitZ], [Vector2.Zero], []);
        Assert.True(scene.ApplyGeometry(objectId, assetId, previous, 3));

        // The view model retags the requested LOD but keeps the loaded mesh visible while the
        // replacement downloads; clearing it made worn clothing vanish during every transition.
        scene.AddOrUpdate(scene.Capture().Objects.Single() with { GeometryLod = 2 });

        var duringDownload = scene.Capture().Objects.Single();
        Assert.Equal(2, duringDownload.GeometryLod);
        Assert.Same(previous, duringDownload.Geometry);

        var replacement = new WorldObjectMesh([], [], [], []);
        Assert.True(scene.ApplyGeometry(objectId, assetId, replacement, 2));
        Assert.Same(replacement, scene.Capture().Objects.Single().Geometry);
    }

    [Fact]
    public void ApplyingDecodedGeometryPublishesItsMaterialsToTheSceneObject()
    {
        var objectId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var scene = new WorldScene();
        scene.AddOrUpdate(new WorldSceneObject(
            objectId,
            1,
            0,
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            GeometryAssetId = assetId,
        });
        var materials = new[] { new WorldSurfaceMaterial { TextureId = s_gltfTextureId } };
        var geometry = new WorldObjectMesh([], [], [], []) { Materials = materials };

        Assert.True(scene.ApplyGeometry(objectId, assetId, geometry));

        Assert.Equal(materials, Assert.Single(scene.Capture().Objects).FaceMaterials);
    }

    private static (byte[] Asset, Guid BufferId, byte[] Buffer) CreateGltfAsset()
    {
        var bufferId = Guid.NewGuid();
        var buffer = new byte[114];
        WriteFloat(buffer, 0, 1);
        WriteFloat(buffer, 4, 0);
        WriteFloat(buffer, 8, 0);
        WriteFloat(buffer, 12, 0);
        WriteFloat(buffer, 16, 1);
        WriteFloat(buffer, 20, 0);
        WriteFloat(buffer, 24, 0);
        WriteFloat(buffer, 28, 0);
        WriteFloat(buffer, 32, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(36, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(38, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(40, 2), 2);
        WriteFloat(buffer, 42, 0.25f);
        WriteFloat(buffer, 46, 0.5f);
        WriteFloat(buffer, 50, 0.75f);
        WriteFloat(buffer, 54, 0.25f);
        WriteFloat(buffer, 58, 0.5f);
        WriteFloat(buffer, 62, 0.75f);
        WriteFloat(buffer, 66, 0.1f);
        WriteFloat(buffer, 70, 0.2f);
        WriteFloat(buffer, 74, 0.3f);
        WriteFloat(buffer, 78, 0.4f);
        WriteFloat(buffer, 82, 0.5f);
        WriteFloat(buffer, 86, 0.6f);
        WriteFloat(buffer, 90, 0.4f);
        WriteFloat(buffer, 94, 0.3f);
        WriteFloat(buffer, 98, 0.2f);
        WriteFloat(buffer, 102, 0.1f);
        WriteFloat(buffer, 106, 0.8f);
        WriteFloat(buffer, 110, 0.7f);
        var asset = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            asset = new { version = "2.0" },
            buffers = new[] { new { uri = bufferId.ToString("D"), byteLength = buffer.Length } },
            images = new[] { new { uri = s_gltfTextureId.ToString("D") } },
            textures = new[] { new { source = 0 } },
            materials = new[]
            {
                new
                {
                    pbrMetallicRoughness = new
                    {
                        baseColorFactor = new[] { 0.2f, 0.3f, 0.4f, 0.5f },
                        baseColorTexture = new
                        {
                            index = 0,
                            texCoord = 0,
                            extensions = new
                            {
                                KHR_texture_transform = new
                                {
                                    offset = new[] { 0.25f, 0.5f },
                                        scale = new[] { 2f, 3f },
                                        rotation = 0.5f,
                                        texCoord = 1,
                                    },
                            },
                        },
                        metallicFactor = 0.25f,
                        roughnessFactor = 0.75f,
                            metallicRoughnessTexture = new { index = 0, texCoord = 2 },
                        },
                        normalTexture = new { index = 0, scale = 0.6f, texCoord = 3 },
                        occlusionTexture = new
                        {
                            index = 0,
                            texCoord = 2,
                            strength = 0.4f,
                        extensions = new
                        {
                            KHR_texture_transform = new
                            {
                                offset = new[] { 0.1f, 0.2f },
                                    scale = new[] { 4f, 5f },
                                    rotation = 0.25f,
                                    texCoord = 3,
                                },
                        },
                    },
                    emissiveTexture = new { index = 0, texCoord = 2 },
                    emissiveFactor = new[] { 0.1f, 0.2f, 0.3f },
                    alphaMode = "MASK",
                    alphaCutoff = 0.25f,
                    doubleSided = true,
                },
            },
            bufferViews = new[]
            {
                new { buffer = 0, byteOffset = 0, byteLength = 36 },
                new { buffer = 0, byteOffset = 36, byteLength = 6 },
                    new { buffer = 0, byteOffset = 42, byteLength = 24 },
                    new { buffer = 0, byteOffset = 66, byteLength = 24 },
                    new { buffer = 0, byteOffset = 90, byteLength = 24 },
                },
                accessors = new[]
                {
                    new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3" },
                    new { bufferView = 1, componentType = 5123, count = 3, type = "SCALAR" },
                    new { bufferView = 2, componentType = 5126, count = 3, type = "VEC2" },
                    new { bufferView = 3, componentType = 5126, count = 3, type = "VEC2" },
                    new { bufferView = 4, componentType = 5126, count = 3, type = "VEC2" },
                },
                meshes = new[]
                {
                    new { primitives = new[] { new { attributes = new { POSITION = 0, TEXCOORD_1 = 2, TEXCOORD_2 = 3, TEXCOORD_3 = 4 }, indices = 1, material = 0, mode = 4 } } },
            },
            nodes = new[] { new { mesh = 0, translation = new[] { 1f, 2f, 3f } } },
            scenes = new[] { new { nodes = new[] { 0 } } },
            scene = 0,
        });

        return (asset, bufferId, buffer);
    }

    private static (byte[] Asset, byte[] Buffer) CreateSkinnedGltfAsset()
    {
        var buffer = new byte[168];
        WriteFloat(buffer, 0, 1);
        WriteFloat(buffer, 4, 0);
        WriteFloat(buffer, 8, 0);
        WriteFloat(buffer, 12, 0);
        WriteFloat(buffer, 16, 1);
        WriteFloat(buffer, 20, 0);
        WriteFloat(buffer, 24, 0);
        WriteFloat(buffer, 28, 0);
        WriteFloat(buffer, 32, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(36, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(38, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(40, 2), 2);
        for (var vertex = 0; vertex < 3; vertex++)
        {
            var jointsOffset = 44 + vertex * 4;
            buffer[jointsOffset] = 0;
            var weightsOffset = 56 + vertex * 16;
            WriteFloat(buffer, weightsOffset, 1);
            WriteFloat(buffer, weightsOffset + 4, 0);
            WriteFloat(buffer, weightsOffset + 8, 0);
            WriteFloat(buffer, weightsOffset + 12, 0);
        }

        for (var index = 0; index < 16; index++)
        {
            WriteFloat(buffer, 104 + index * 4, index % 5 == 0 ? 1 : 0);
        }

        var asset = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            asset = new { version = "2.0" },
            buffers = new[] { new { uri = Guid.NewGuid().ToString("D"), byteLength = buffer.Length } },
            bufferViews = new[]
            {
                new { buffer = 0, byteOffset = 0, byteLength = 36 },
                new { buffer = 0, byteOffset = 36, byteLength = 6 },
                new { buffer = 0, byteOffset = 44, byteLength = 12 },
                new { buffer = 0, byteOffset = 56, byteLength = 48 },
                new { buffer = 0, byteOffset = 104, byteLength = 64 },
            },
            accessors = new[]
            {
                new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3" },
                new { bufferView = 1, componentType = 5123, count = 3, type = "SCALAR" },
                new { bufferView = 2, componentType = 5121, count = 3, type = "VEC4" },
                new { bufferView = 3, componentType = 5126, count = 3, type = "VEC4" },
                new { bufferView = 4, componentType = 5126, count = 1, type = "MAT4" },
            },
            meshes = new[]
            {
                new { primitives = new[] { new { attributes = new { POSITION = 0, JOINTS_0 = 2, WEIGHTS_0 = 3 }, indices = 1, mode = 4 } } },
            },
            skins = new[] { new { joints = new[] { 1 }, inverseBindMatrices = 4 } },
            nodes = new object[]
            {
                new { mesh = 0, skin = 0, translation = new[] { 5f, 0f, 0f } },
                new { translation = new[] { 10f, 0f, 0f } },
            },
            scenes = new[] { new { nodes = new[] { 0, 1 } } },
            scene = 0,
        });

        return (asset, buffer);
    }

    private static void WriteFloat(byte[] target, int offset, float value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(target.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));
    }

    [Fact]
    public void MeshHeaderLayoutExposesBlockRangesForRangeFetches()
    {
        var asset = CreateMeshAsset(includeSkin: true);

        Assert.True(SecondLifeAssetMeshDecoder.TryReadLayout(asset, out var layout));
        Assert.NotNull(layout);
        Assert.True(layout.HeaderSize > 0);
        Assert.Equal(asset.Length, layout.TotalSize);
        var medium = layout.Blocks["medium_lod"];
        var high = layout.Blocks["high_lod"];
        var skin = layout.Blocks["skin"];
        Assert.Equal(0, medium.Offset);
        Assert.Equal(medium.Size, high.Offset);
        Assert.Equal(medium.Size + high.Size, skin.Offset);
        Assert.Equal("high_lod", SecondLifeAssetMeshDecoder.GetLodBlockNames(3)[0]);
    }

    [Fact]
    public void AMeshDecodesTheSameWithAndWithoutTheKeptScratchLists()
    {
        var asset = CreateMeshAsset(includeSkin: true);
        var saved = SecondLifeAssetMeshDecoder.FaceScratch.Enabled;
        try
        {
            SecondLifeAssetMeshDecoder.FaceScratch.Enabled = false;
            var plain = SecondLifeAssetMeshDecoder.DecodeMesh(asset, 3);
            SecondLifeAssetMeshDecoder.FaceScratch.Enabled = true;
            var first = SecondLifeAssetMeshDecoder.DecodeMesh(asset, 3);
            var reusesBefore = SecondLifeAssetMeshDecoder.FaceScratch.Totals.Reuses;
            // The second decode fills the lists the first one left behind; nothing of the first may show in it.
            var second = SecondLifeAssetMeshDecoder.DecodeMesh(asset, 3);

            Assert.True(SecondLifeAssetMeshDecoder.FaceScratch.Totals.Reuses > reusesBefore);
            foreach (var mesh in new[] { first, second })
            {
                Assert.Equal(plain.Positions, mesh.Positions);
                Assert.Equal(plain.Normals, mesh.Normals);
                Assert.Equal(plain.TextureCoordinates, mesh.TextureCoordinates);
                Assert.Equal(plain.Indices, mesh.Indices);
                Assert.Equal(plain.MaterialSlots, mesh.MaterialSlots);
                Assert.Equal(plain.SkinWeights?.JointIndices, mesh.SkinWeights?.JointIndices);
                Assert.Equal(plain.SkinWeights?.Weights, mesh.SkinWeights?.Weights);
            }

            Assert.NotSame(first.Positions, second.Positions);
        }
        finally
        {
            SecondLifeAssetMeshDecoder.FaceScratch.Enabled = saved;
        }
    }

    [Fact]
    public void MissingNormalsAreGeneratedAndPresentOnesOnlyNormalized()
    {
        Vector3[] positions = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)];
        uint[] indices = [0, 1, 2];

        var present = new List<Vector3> { new(0, 0, 2), new(0, 3, 0), new(4, 0, 0) };
        SecondLifeAssetMeshDecoder.FillMissingNormals(positions, present, indices);
        Assert.Equal([Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX], present);

        var missing = new List<Vector3> { Vector3.Zero, new(0, 3, 0), Vector3.Zero };
        SecondLifeAssetMeshDecoder.FillMissingNormals(positions, missing, indices);
        // The triangle's own normal for the two that had none.
        Assert.Equal([Vector3.UnitZ, Vector3.UnitY, Vector3.UnitZ], missing);
    }

    [Fact]
    public void MeshDecodesFromHeaderAndSelectedRangeBlocks()
    {
        var asset = CreateMeshAsset(includeSkin: true);
        Assert.True(SecondLifeAssetMeshDecoder.TryReadLayout(asset, out var layout));
        Assert.NotNull(layout);
        var payload = asset.AsSpan(layout.HeaderSize);
        var header = asset.AsSpan(0, layout.HeaderSize).ToArray();
        var blocks = new Dictionary<string, byte[]>();
        foreach (var name in SecondLifeAssetMeshDecoder.GetLodBlockNames(3))
        {
            if (layout.Blocks.TryGetValue(name, out var block) == true)
            {
                blocks[name] = payload.Slice(block.Offset, block.Size).ToArray();
                break;
            }
        }

        var skin = layout.Blocks["skin"];
        blocks["skin"] = payload.Slice(skin.Offset, skin.Size).ToArray();

        var mesh = SecondLifeAssetMeshDecoder.DecodeMesh(layout, header, blocks, 3);

        Assert.Equal(2, mesh.Positions[0].X);
        Assert.Equal(new[] { "mPelvis", "mTorso" }, Assert.IsType<WorldMeshSkin>(mesh.Skin).JointNames);
    }

    [Fact]
    public void ABlockThatCameWithTheHeaderNeedsNoRequest()
    {
        var asset = CreateMeshAsset(includeSkin: true);
        Assert.True(SecondLifeAssetMeshDecoder.TryReadLayout(asset, out var layout));
        Assert.NotNull(layout);
        var medium = layout.Blocks["medium_lod"];
        var end = layout.HeaderSize + medium.Offset + medium.Size;

        Assert.Equal(
            asset.AsSpan(layout.HeaderSize + medium.Offset, medium.Size).ToArray(),
            SecondLifeAssetMeshDecoder.TakeBlock(asset.AsSpan(0, end), layout, "medium_lod"));
        Assert.Null(SecondLifeAssetMeshDecoder.TakeBlock(asset.AsSpan(0, end - 1), layout, "medium_lod"));
        Assert.Null(SecondLifeAssetMeshDecoder.TakeBlock(asset.AsSpan(0, end), layout, "high_lod"));
        Assert.Null(SecondLifeAssetMeshDecoder.TakeBlock(asset, layout, "no_such_block"));
    }

    [Fact]
    public async Task ABlockCacheReadForOneLodLeavesTheOtherLodBlocksOnDisk()
    {
        var asset = CreateMeshAsset(includeSkin: true);
        Assert.True(SecondLifeAssetMeshDecoder.TryReadLayout(asset, out var layout));
        Assert.NotNull(layout);
        var payload = asset.AsSpan(layout.HeaderSize);
        var header = asset.AsSpan(0, layout.HeaderSize).ToArray();
        var blocks = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var pair in layout.Blocks)
        {
            blocks[pair.Key] = payload.Slice(pair.Value.Offset, pair.Value.Size).ToArray();
        }

        Assert.Equal(3, blocks.Count);
        var directory = Path.Combine(Path.GetTempPath(), "fopslop-mesh-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new Services.MeshBlockDiskCache(directory);
            var assetId = Guid.NewGuid();
            await cache.WriteAsync(assetId, new SecondLifeMeshBlockSet(header, blocks), CancellationToken.None);

            var high = await cache.TryReadAsync(assetId, 3, CancellationToken.None);
            Assert.NotNull(high);
            Assert.Equal(["high_lod", "skin"], high.Blocks.Keys.Order());
            var mesh = SecondLifeAssetMeshDecoder.DecodeMesh(layout, high.Header, high.Blocks, 3);
            Assert.Equal(2, mesh.Positions[0].X);
            Assert.Equal(new[] { "mPelvis", "mTorso" }, Assert.IsType<WorldMeshSkin>(mesh.Skin).JointNames);

            // The lowest LOD has no block of its own here: the read takes the block the decoder falls back to.
            var lowest = await cache.TryReadAsync(assetId, 0, CancellationToken.None);
            Assert.NotNull(lowest);
            Assert.Equal(2, lowest.Blocks.Count);
            Assert.Equal(
                SecondLifeAssetMeshDecoder.DecodeMesh(asset, 0).Positions,
                SecondLifeAssetMeshDecoder.DecodeMesh(layout, lowest.Header, lowest.Blocks, 0).Positions);

            // A read without a LOD (the one that precedes a write of the set) still returns everything.
            Assert.Equal(3, (await cache.TryReadAsync(assetId, CancellationToken.None))!.Blocks.Count);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void MeshFacesDecodeInVertexCacheOrder()
    {
        // A 24x24 grid face stored in shuffled triangle order, as an exporter might leave it.
        const int Side = 24;
        var triangles = new List<(ushort A, ushort B, ushort C)>();
        for (var y = 0; y < Side; y++)
        {
            for (var x = 0; x < Side; x++)
            {
                var corner = (ushort)((y * (Side + 1)) + x);
                triangles.Add((corner, (ushort)(corner + 1), (ushort)(corner + Side + 1)));
                triangles.Add(((ushort)(corner + 1), (ushort)(corner + Side + 2), (ushort)(corner + Side + 1)));
            }
        }

        var random = new Random(11);
        for (var index = triangles.Count - 1; index > 0; index--)
        {
            var other = random.Next(index + 1);
            (triangles[index], triangles[other]) = (triangles[other], triangles[index]);
        }

        var vertexCount = (Side + 1) * (Side + 1);
        var positions = new byte[vertexCount * 6];
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            WriteVector(positions, vertex * 6, (ushort)(vertex % (Side + 1) * 2000), (ushort)(vertex / (Side + 1) * 2000), 32768);
        }

        var triangleList = new byte[triangles.Count * 6];
        for (var index = 0; index < triangles.Count; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(triangleList.AsSpan(index * 6, 2), triangles[index].A);
            BinaryPrimitives.WriteUInt16LittleEndian(triangleList.AsSpan((index * 6) + 2, 2), triangles[index].B);
            BinaryPrimitives.WriteUInt16LittleEndian(triangleList.AsSpan((index * 6) + 4, 2), triangles[index].C);
        }

        var face = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["Position"] = Binary(positions),
            ["TriangleList"] = Binary(triangleList),
            ["PositionDomain"] = Domain([-0.5, -0.5, -0.5], [0.5, 0.5, 0.5]),
        });
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(LlsdBinary.Write(new LlsdXml.Array([face]), includeHeader: false));
        }

        var block = compressed.ToArray();
        var header = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["high_lod"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["offset"] = new LlsdXml.Scalar<int>(0),
                ["size"] = new LlsdXml.Scalar<int>(block.Length),
            }),
        });
        byte[] asset = [.. LlsdBinary.Write(header, includeHeader: false), .. block];

        var mesh = SecondLifeAssetMeshDecoder.DecodeMesh(asset);

        var decoded = mesh.Indices.Select(index => (int)index).ToArray();
        var stored = triangles.SelectMany(triangle => new[] { (int)triangle.A, triangle.B, triangle.C }).ToArray();
        static List<(int, int, int)> Sorted(int[] indices)
        {
            var list = new List<(int, int, int)>();
            for (var index = 0; index + 2 < indices.Length; index += 3)
            {
                list.Add((indices[index], indices[index + 1], indices[index + 2]));
            }

            list.Sort();
            return list;
        }

        // Same triangles with the same winding, in an order that reuses vertices (LLVolumeFace::cacheOptimize).
        Assert.Equal(Sorted(stored), Sorted(decoded));
        Assert.True(WorldVertexCacheOptimizer.AverageCacheMissRatio(stored) > 2.5);
        Assert.True(WorldVertexCacheOptimizer.AverageCacheMissRatio(decoded) < 0.85);
    }

    private static byte[] CreateMeshAsset(bool includeHeader = false, bool includeSkin = false)
    {
        var medium = CreateMeshLodBlock(-0.5, 0.5, includeSkin ? CreateMeshWeights() : null);
        var high = CreateMeshLodBlock(2, 3);
        var entries = new Dictionary<string, LlsdXml.Value>
        {
            ["medium_lod"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["offset"] = new LlsdXml.Scalar<int>(0),
                ["size"] = new LlsdXml.Scalar<int>(medium.Length),
            }),
            ["high_lod"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["offset"] = new LlsdXml.Scalar<int>(medium.Length),
                ["size"] = new LlsdXml.Scalar<int>(high.Length),
            }),
        };
        var skin = includeSkin ? CreateMeshSkinBlock() : [];
        if (includeSkin == true)
        {
            entries["skin"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["offset"] = new LlsdXml.Scalar<int>(medium.Length + high.Length),
                ["size"] = new LlsdXml.Scalar<int>(skin.Length),
            });
        }

        var header = new LlsdXml.Map(entries);
        return [.. LlsdBinary.Write(header, includeHeader), .. medium, .. high, .. skin];
    }

    private static byte[] CreateMeshWeights()
    {
        return
        [
            0, 0xFF, 0xFF, 0xFF,
            1, 0x00, 0x80, 0xFF,
            0, 0x00, 0x80, 1, 0x00, 0x80, 0xFF,
        ];
    }

    private static byte[] CreateMeshSkinBlock()
    {
        var identity = new LlsdXml.Array(
            Enumerable.Range(0, 16)
                .Select(index => (LlsdXml.Value)new LlsdXml.Scalar<double>(index % 5 == 0 ? 1 : 0))
                .ToArray());
        var skin = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["joint_names"] = new LlsdXml.Array(
            [
                new LlsdXml.Scalar<string>("mPelvis"),
                new LlsdXml.Scalar<string>("mTorso"),
            ]),
            ["inverse_bind_matrix"] = new LlsdXml.Array([identity, identity]),
            ["bind_shape_matrix"] = identity,
        });
        var body = LlsdBinary.Write(skin, includeHeader: false);
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(body);
        }

        return output.ToArray();
    }

    private static byte[] CreateMeshLodBlock(double minimumX, double maximumX, byte[]? weights = null)
    {
        var positions = new byte[18];
        WriteVector(positions, 0, 0, 0, 32768);
        WriteVector(positions, 6, 65535, 0, 32768);
        WriteVector(positions, 12, 0, 65535, 32768);
        var triangle = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(triangle.AsSpan(0, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(triangle.AsSpan(2, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(triangle.AsSpan(4, 2), 2);
        var faceEntries = new Dictionary<string, LlsdXml.Value>
        {
            ["Position"] = Binary(positions),
            ["TriangleList"] = Binary(triangle),
            ["PositionDomain"] = Domain([minimumX, -0.5, -0.5], [maximumX, 0.5, 0.5]),
        };
        if (weights is not null)
        {
            faceEntries["Weights"] = Binary(weights);
        }

        var face = new LlsdXml.Map(faceEntries);
        var body = LlsdBinary.Write(new LlsdXml.Array([face]), includeHeader: false);
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(body);
        }

        return output.ToArray();
    }

    private static LlsdXml.Map Domain(double[] minimum, double[] maximum)
    {
        return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["Min"] = new LlsdXml.Array(minimum.Select(value => (LlsdXml.Value)new LlsdXml.Scalar<double>(value)).ToArray()),
            ["Max"] = new LlsdXml.Array(maximum.Select(value => (LlsdXml.Value)new LlsdXml.Scalar<double>(value)).ToArray()),
        });
    }

    private static LlsdXml.Scalar<ReadOnlyMemory<byte>> Binary(byte[] bytes)
    {
        return new LlsdXml.Scalar<ReadOnlyMemory<byte>>(bytes);
    }

    private static void WriteVector(byte[] target, int offset, ushort x, ushort y, ushort z)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(offset, 2), x);
        BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(offset + 2, 2), y);
        BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(offset + 4, 2), z);
    }
}
