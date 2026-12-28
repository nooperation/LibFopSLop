using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PreparedMeshTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void UnpackingInVectorsGivesTheBitsOfTheScalarFormula(int components)
    {
        var random = new Random(components);
        float[] minimum = [-0.37f, 12.25f, -1f];
        float[] maximum = [0.41f, 12.75f, 1f];
        foreach (var vertices in new[] { 1, 3, 4, 7, 12, 101 })
        {
            var source = Enumerable.Range(0, vertices * components).Select(_ => (ushort)random.Next(65536)).ToArray();
            source[0] = ushort.MaxValue;
            var unpacked = new float[source.Length];
            PreparedMesh.Dequantize(source, unpacked, minimum.AsSpan(0, components), maximum.AsSpan(0, components));
            for (var index = 0; index < source.Length; index++)
            {
                var component = index % components;
                Assert.Equal(minimum[component] + (source[index] / 65535f * (maximum[component] - minimum[component])), unpacked[index]);
            }
        }
    }

    [Fact]
    public void InfluencesAreClampedAndNoneStaysZero()
    {
        ushort[] source = [0, 1, 65, 66, 32768, 65500, 65535, 0, 300, 0, 65535];
        var weights = new float[source.Length];
        PreparedMesh.ReadInfluences(source, weights);
        for (var index = 0; index < source.Length; index++)
        {
            Assert.Equal(source[index] == 0 ? 0f : Math.Clamp(source[index] / 65535f, 0.001f, 0.999f), weights[index]);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(27)]
    public void IndicesMoveToTheMeshAndTheLargestIsFound(int count)
    {
        // The largest one in every place, so in the vectors and in the rest
        for (var place = 0; place < count; place++)
        {
            var source = Enumerable.Range(0, count).Select(index => (ushort)(index == place ? 65535 : index)).ToArray();
            var indices = new uint[count];
            Assert.Equal(65535u, PreparedMesh.Widen(source, indices, 70_000));
            Assert.Equal(source.Select(index => index + 70_000u), indices);
        }
    }

    [Fact]
    public void AKeptLevelDecodesToTheSameMeshAsTheAsset()
    {
        var (layout, header, blocks) = CreateAsset();
        var first = SecondLifeAssetMeshDecoder.DecodeMesh(layout, header, blocks, 3, out var prepared);
        Assert.NotNull(prepared);
        Assert.Equal(["high_lod", "skin"], prepared.Keys.Order());
        Assert.All(prepared.Values, block => Assert.True(PreparedMesh.IsPrepared(block)));
        Assert.All(blocks.Values, block => Assert.False(PreparedMesh.IsPrepared(block)));

        var second = SecondLifeAssetMeshDecoder.DecodeMesh(layout, header, prepared, 3, out var again);
        Assert.Null(again);
        Assert.Equal(first.Positions, second.Positions);
        Assert.Equal(first.Normals, second.Normals);
        Assert.Equal(first.TextureCoordinates, second.TextureCoordinates);
        Assert.Equal(first.Indices, second.Indices);
        Assert.Equal(first.MaterialSlots, second.MaterialSlots);
        Assert.Equal(first.SkinWeights!.JointIndices, second.SkinWeights!.JointIndices);
        Assert.Equal(first.SkinWeights.Weights, second.SkinWeights.Weights);
        Assert.Equal(first.Skin!.JointNames, second.Skin!.JointNames);
        Assert.Equal(first.Skin.InverseBindMatrices, second.Skin.InverseBindMatrices);
        Assert.Equal(first.Skin.AltInverseBindMatrices, second.Skin.AltInverseBindMatrices);
        Assert.Equal(first.Skin.BindShapeMatrix, second.Skin.BindShapeMatrix);
        Assert.Equal(-0.25f, second.Skin.PelvisOffset);
        Assert.True(second.Skin.LockScaleIfJointPosition);

        // Slot 0 has no geometry and slot 2 no range; the triangle with an index too large is gone
        Assert.Equal([1, 1, 1, 1, 3, 3, 3], second.MaterialSlots);
        Assert.Equal(6, second.Indices.Length);
        Assert.Equal([4u, 5u, 6u], second.Indices.Skip(3).Order());
        // Without normals and coordinates in the asset: from the triangle, and zero
        Assert.Equal(Vector3.UnitZ, second.Normals[4]);
        Assert.Equal(Vector2.Zero, second.TextureCoordinates[4]);
        // One joint, none, four and two; the second face has no weights
        Assert.Equal([new Vector4(0.999f, 0, 0, 0), new Vector4(0.999f, 0, 0, 0)], second.SkinWeights.Weights.Take(2));
        Assert.Equal(new Vector4(0.001f, 0.001f, 16384 / 65535f, 32768 / 65535f), second.SkinWeights.Weights[2]);
        Assert.Equal([1, 0, 1, 0], second.SkinWeights.JointIndices.Skip(8).Take(4));
        Assert.Equal(new Vector4(0.999f, 32768 / 65535f, 0, 0), second.SkinWeights.Weights[3]);
        Assert.Equal(Vector4.Zero, second.SkinWeights.Weights[4]);
    }

    [Fact]
    public void ADamagedLevelIsRefusedInsteadOfRead()
    {
        var (layout, header, blocks) = CreateAsset();
        SecondLifeAssetMeshDecoder.DecodeMesh(layout, header, blocks, 3, out var prepared);
        var level = prepared!["high_lod"];
        var skin = prepared["skin"];

        Refuse(level[..^2], skin);
        Refuse(level[..10], skin);
        Refuse([.. level, 0, 0], skin);
        Refuse(level, skin[..^3]);
        // The last index of the last face, which has three vertices
        var outside = level.ToArray();
        MemoryMarshal.Write(outside.AsSpan(outside.Length - 2), (ushort)3);
        Refuse(outside, skin);
        var manyFaces = level.ToArray();
        MemoryMarshal.Write(manyFaces.AsSpan(4), 4000);
        Refuse(manyFaces, skin);

        void Refuse(byte[] damagedLevel, byte[] damagedSkin) => Assert.Throws<FormatException>(() =>
            SecondLifeAssetMeshDecoder.DecodeMesh(
                layout,
                header,
                new Dictionary<string, byte[]> { ["high_lod"] = damagedLevel, ["skin"] = damagedSkin },
                3));
    }

    [Fact]
    public void TheDiskTakesThePreparedFormAndDoesNotGoBack()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fopslop-mesh-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (layout, header, blocks) = CreateAsset();
            SecondLifeAssetMeshDecoder.DecodeMesh(layout, header, blocks, 3, out var prepared);
            using var cache = new MeshBlockDiskCache(directory);
            var id = Guid.NewGuid();
            cache.Write(id, new SecondLifeMeshBlockSet(header, blocks));
            Assert.Equal(blocks["high_lod"], cache.TryRead(id)!.Blocks["high_lod"]);

            cache.Write(id, new SecondLifeMeshBlockSet(header, prepared!));
            Assert.Equal(prepared!["high_lod"], cache.TryRead(id, 3)!.Blocks["high_lod"]);

            var late = new Dictionary<string, byte[]>(blocks) { ["low_lod"] = [1, 2, 3] };
            cache.Write(id, new SecondLifeMeshBlockSet(header, late));
            var kept = cache.TryRead(id)!.Blocks;
            Assert.Equal(prepared["high_lod"], kept["high_lod"]);
            Assert.Equal(prepared["skin"], kept["skin"]);
            Assert.Equal([1, 2, 3], kept["low_lod"]);
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (SecondLifeMeshLayout Layout, byte[] Header, Dictionary<string, byte[]> Blocks) CreateAsset()
    {
        var domain = Map(("Min", Numbers(-0.5, -0.5, -0.5)), ("Max", Numbers(0.5, 0.5, 0.5)));
        var full = Map(
            ("Position", Words(0, 0, 0, 65535, 0, 0, 0, 65535, 0, 65535, 65535, 9)),
            ("Normal", Words(32768, 32768, 65535, 32768, 32768, 65535, 65535, 32768, 32768, 32768, 0, 32768)),
            ("TexCoord0", Words(0, 0, 65535, 0, 0, 65535, 65535, 65535)),
            ("TexCoord0Domain", Map(("Min", Numbers(-1, 0)), ("Max", Numbers(2, 1)))),
            ("PositionDomain", domain),
            ("Weights", Bytes([0, 0xFF, 0xFF, 0xFF, 0xFF, 1, 0, 0, 0, 9, 0, 1, 0, 0x40, 0, 0, 0x80, 1, 0xFF, 0xFF, 0, 0, 0x80, 0xFF])),
            ("TriangleList", Words(0, 1, 2, 1, 3, 4)));
        var plain = Map(
            ("Position", Words(0, 0, 0, 65535, 0, 0, 0, 65535, 0)),
            ("PositionDomain", domain),
            ("TriangleList", Words(0, 1, 2)));
        var withoutRange = Map(("Position", Words(0, 0, 0, 65535, 0, 0, 0, 65535, 0)), ("TriangleList", Words(0, 1, 2)));
        var identity = Numbers([.. Enumerable.Range(0, 16).Select(index => index % 5 == 0 ? 1.0 : 0.125)]);
        var skin = Map(
            ("joint_names", new LlsdXml.Array([new LlsdXml.Scalar<string>("mPelvis"), new LlsdXml.Scalar<string>("mTorso")])),
            ("inverse_bind_matrix", new LlsdXml.Array([identity, identity])),
            ("alt_inverse_bind_matrix", new LlsdXml.Array([identity, identity])),
            ("bind_shape_matrix", identity),
            ("pelvis_offset", new LlsdXml.Scalar<double>(-0.25)),
            ("lock_scale_if_joint_position", new LlsdXml.Scalar<bool>(true)));
        var blocks = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["high_lod"] = Compress(new LlsdXml.Array([Map(("NoGeometry", new LlsdXml.Scalar<bool>(true))), full, withoutRange, plain])),
            ["skin"] = Compress(skin),
        };
        var header = LlsdBinary.Write(
            Map(
                ("high_lod", Map(("offset", new LlsdXml.Scalar<int>(0)), ("size", new LlsdXml.Scalar<int>(blocks["high_lod"].Length)))),
                ("skin", Map(("offset", new LlsdXml.Scalar<int>(blocks["high_lod"].Length)), ("size", new LlsdXml.Scalar<int>(blocks["skin"].Length))))),
            includeHeader: false);
        Assert.True(SecondLifeAssetMeshDecoder.TryReadLayout(header, out var layout));
        return (layout!, header, blocks);
    }

    private static byte[] Compress(LlsdXml.Value value)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(LlsdBinary.Write(value, includeHeader: false));
        }

        return output.ToArray();
    }

    private static LlsdXml.Map Map(params (string Name, LlsdXml.Value Value)[] entries) =>
        new(entries.ToDictionary(static entry => entry.Name, static entry => entry.Value));

    private static LlsdXml.Array Numbers(params double[] values) =>
        new([.. values.Select(static value => (LlsdXml.Value)new LlsdXml.Scalar<double>(value))]);

    private static LlsdXml.Scalar<ReadOnlyMemory<byte>> Bytes(byte[] bytes) => new(bytes);

    private static LlsdXml.Scalar<ReadOnlyMemory<byte>> Words(params ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2), values[index]);
        }

        return Bytes(bytes);
    }
}
