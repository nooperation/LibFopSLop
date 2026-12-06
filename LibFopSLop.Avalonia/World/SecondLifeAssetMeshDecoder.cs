using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using CoreJ2K;
using LibFopSLop.Protocol;
using SkiaSharp;

namespace LibFopSLop.Avalonia.World
{
    public static class SecondLifeAssetMeshDecoder
    {
        private const int MaximumDecodedBytes = 32 * 1024 * 1024;
        private const int MaximumVertices = 250_000;
        private static readonly string[] s_lodNames = ["lowest_lod", "low_lod", "medium_lod", "high_lod"];
        private static readonly int[][] s_lodFallbackOrder = [[0, 1, 2, 3], [1, 0, 2, 3], [2, 3, 1, 0], [3, 2, 1, 0]];

        public static WorldObjectMesh DecodeMesh(ReadOnlySpan<byte> asset)
        {
            return DecodeMesh(asset, 2);
        }

        public static WorldObjectMesh DecodeMesh(ReadOnlySpan<byte> asset, int requestedLod)
        {
            if (requestedLod < 0 || requestedLod >= s_lodNames.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(requestedLod));
            }

            var header = RequireMap(LlsdBinary.ReadPrefix(asset, out var headerSize));
            var block = FindLodBlock(header, asset.Length - headerSize, requestedLod);
            var compressed = asset.Slice(headerSize + block.Offset, block.Size).ToArray();
            var decoded = Decompress(compressed);
            var faces = RequireArray(LlsdBinary.Read(decoded));
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var textureCoordinates = new List<Vector2>();
            var materialSlots = new List<int>();
            var indices = new List<uint>();
            var materialSlot = 0;
            foreach (var faceValue in faces.Items)
            {
                var face = RequireMap(faceValue);
                var currentMaterialSlot = materialSlot++;
                if (face.Entries.ContainsKey("NoGeometry") == true)
                {
                    continue;
                }

                DecodeMeshFace(face, positions, normals, textureCoordinates, materialSlots, indices, currentMaterialSlot);
                if (positions.Count > MaximumVertices)
                {
                    throw new FormatException("MeshVertexLimitExceeded");
                }
            }

            if (positions.Count == 0 || indices.Count < 3)
            {
                throw new FormatException("MeshContainsNoGeometry");
            }

            FillMissingNormals(positions, normals, indices);
            return new WorldObjectMesh(
                positions.ToArray(),
                normals.ToArray(),
                textureCoordinates.ToArray(),
                indices.ToArray())
            {
                MaterialSlots = materialSlots.ToArray(),
            };
        }

        public static WorldObjectMesh DecodeSculpt(ReadOnlySpan<byte> texture, byte sculptType)
        {
            using var input = new MemoryStream(texture.ToArray(), writable: false);
            using var bitmap = J2kImage.DecodeToImage<SKBitmap>(input)
                ?? throw new FormatException("SculptTextureDecodeFailed");
            if (bitmap.Width < 2 || bitmap.Height < 2)
            {
                throw new FormatException("SculptTextureTooSmall");
            }

            var topology = (byte)(sculptType & 0x3F);
            if (topology is < 1 or > 4)
            {
                throw new FormatException("SculptTopologyUnsupported");
            }

            var wrapsHorizontal = topology is 1 or 2 or 4;
            var wrapsVertical = topology == 2;
            var invert = (sculptType & 0x40) != 0;
            var mirror = (sculptType & 0x80) != 0;
            var reverseHorizontal = invert ^ mirror;
            var columns = Math.Min(32, bitmap.Width);
            var rows = Math.Min(32, bitmap.Height);
            var positions = new Vector3[columns * rows];
            var normals = new Vector3[positions.Length];
            var textureCoordinates = new Vector2[positions.Length];
            for (var y = 0; y < rows; y++)
            {
                var sculptMapY = MapSculptCoordinate(y, rows, bitmap.Height);
                for (var x = 0; x < columns; x++)
                {
                    var mapY = sculptMapY;
                    var mapX = MapSculptCoordinate(reverseHorizontal ? columns - x - 1 : x, columns, bitmap.Width);
                    if (mapY == 0 && topology == 1)
                    {
                        mapX = bitmap.Width / 2;
                    }

                    if (mapY == bitmap.Height)
                    {
                        mapY = wrapsVertical ? 0 : bitmap.Height - 1;
                        if (topology == 1)
                        {
                            mapX = bitmap.Width / 2;
                        }
                    }

                    if (mapX == bitmap.Width)
                    {
                        mapX = wrapsHorizontal ? 0 : bitmap.Width - 1;
                    }

                    var pixel = bitmap.GetPixel(mapX, mapY);
                    var position = new Vector3(pixel.Red, pixel.Green, pixel.Blue) / 255f - new Vector3(0.5f);
                    if (mirror == true)
                    {
                        position.X = -position.X;
                    }

                    var index = y * columns + x;
                    positions[index] = position;
                    textureCoordinates[index] = new Vector2(
                        x / (float)(columns - 1),
                        1 - y / (float)(rows - 1));
                }
            }

            var indices = BuildGridIndices(columns, rows);
            FillMissingNormals(positions, normals, indices);
            return new WorldObjectMesh(positions, normals, textureCoordinates, indices);
        }

        private static (int Offset, int Size) FindLodBlock(LlsdXml.Map header, int payloadLength, int requestedLod)
        {
            foreach (var lod in s_lodFallbackOrder[requestedLod])
            {
                var name = s_lodNames[lod];
                if (header.Entries.TryGetValue(name, out var value) == false || value is not LlsdXml.Map block)
                {
                    continue;
                }

                var offset = ReadInteger(block, "offset");
                var size = ReadInteger(block, "size");
                if (offset >= 0 && size > 0 && offset <= payloadLength - size)
                {
                    return (offset, size);
                }
            }

            throw new FormatException("MeshLodMissingOrInvalid");
        }

        private static void DecodeMeshFace(
            LlsdXml.Map face,
            List<Vector3> positions,
            List<Vector3> normals,
            List<Vector2> textureCoordinates,
            List<int> materialSlots,
            List<uint> indices,
            int materialSlot)
        {
            var packedPositions = ReadBinary(face, "Position");
            var packedIndices = ReadBinary(face, "TriangleList");
            if (packedPositions.Length % 6 != 0 || packedIndices.Length < 6)
            {
                throw new FormatException("MeshFaceDataInvalid");
            }

            var vertexCount = packedPositions.Length / 6;
            var positionMinimum = ReadVector3(RequireMap(face.Entries["PositionDomain"]), "Min");
            var positionMaximum = ReadVector3(RequireMap(face.Entries["PositionDomain"]), "Max");
            var textureMinimum = face.Entries.TryGetValue("TexCoord0Domain", out var textureDomainValue) == true
                ? ReadVector2(RequireMap(textureDomainValue), "Min")
                : Vector2.Zero;
            var textureMaximum = face.Entries.TryGetValue("TexCoord0Domain", out textureDomainValue) == true
                ? ReadVector2(RequireMap(textureDomainValue), "Max")
                : Vector2.One;
            var packedNormals = face.Entries.ContainsKey("Normal") == true ? ReadBinary(face, "Normal") : ReadOnlySpan<byte>.Empty;
            var packedTextureCoordinates = face.Entries.ContainsKey("TexCoord0") == true
                ? ReadBinary(face, "TexCoord0")
                : ReadOnlySpan<byte>.Empty;
            var firstVertex = checked((uint)positions.Count);
            for (var index = 0; index < vertexCount; index++)
            {
                var positionOffset = index * 6;
                materialSlots.Add(materialSlot);
                positions.Add(new Vector3(
                    DecodeUnsigned(packedPositions, positionOffset, positionMinimum.X, positionMaximum.X),
                    DecodeUnsigned(packedPositions, positionOffset + 2, positionMinimum.Y, positionMaximum.Y),
                    DecodeUnsigned(packedPositions, positionOffset + 4, positionMinimum.Z, positionMaximum.Z)));
                if (packedNormals.Length >= positionOffset + 6)
                {
                    normals.Add(new Vector3(
                        DecodeUnsigned(packedNormals, positionOffset, -1, 1),
                        DecodeUnsigned(packedNormals, positionOffset + 2, -1, 1),
                        DecodeUnsigned(packedNormals, positionOffset + 4, -1, 1)));
                }
                else
                {
                    normals.Add(Vector3.Zero);
                }

                var textureOffset = index * 4;
                textureCoordinates.Add(packedTextureCoordinates.Length >= textureOffset + 4
                    ? new Vector2(
                        DecodeUnsigned(packedTextureCoordinates, textureOffset, textureMinimum.X, textureMaximum.X),
                        DecodeUnsigned(packedTextureCoordinates, textureOffset + 2, textureMinimum.Y, textureMaximum.Y))
                    : Vector2.Zero);
            }

            var indexCount = packedIndices.Length / 2;
            indexCount -= indexCount % 3;
            for (var index = 0; index < indexCount; index++)
            {
                var localIndex = BinaryPrimitives.ReadUInt16LittleEndian(packedIndices.Slice(index * 2, 2));
                if (localIndex >= vertexCount)
                {
                    throw new FormatException("MeshIndexOutOfRange");
                }

                indices.Add(firstVertex + localIndex);
            }
        }

        private static byte[] Decompress(byte[] compressed)
        {
            using var input = new MemoryStream(compressed, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var read = zlib.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }

                output.Write(buffer, 0, read);
                if (output.Length > MaximumDecodedBytes)
                {
                    throw new FormatException("MeshBlockTooLarge");
                }
            }

            return output.ToArray();
        }

        private static uint[] BuildGridIndices(int columns, int rows)
        {
            var indices = new List<uint>((columns - 1) * (rows - 1) * 6);
            for (var y = 0; y < rows - 1; y++)
            {
                for (var x = 0; x < columns - 1; x++)
                {
                    var a = checked((uint)(y * columns + x));
                    var b = a + 1;
                    var d = checked((uint)((y + 1) * columns + x));
                    var c = d + 1;
                    indices.Add(a);
                    indices.Add(b);
                    indices.Add(c);
                    indices.Add(a);
                    indices.Add(c);
                    indices.Add(d);
                }
            }

            return indices.ToArray();
        }

        internal static void FillMissingNormals(IReadOnlyList<Vector3> positions, IList<Vector3> normals, IReadOnlyList<uint> indices)
        {
            var generated = new Vector3[positions.Count];
            for (var index = 0; index + 2 < indices.Count; index += 3)
            {
                var a = indices[index];
                var b = indices[index + 1];
                var c = indices[index + 2];
                var normal = Vector3.Cross(positions[(int)b] - positions[(int)a], positions[(int)c] - positions[(int)a]);
                generated[(int)a] += normal;
                generated[(int)b] += normal;
                generated[(int)c] += normal;
            }

            for (var index = 0; index < normals.Count; index++)
            {
                var normal = normals[index].LengthSquared() >= 0.000001f ? normals[index] : generated[index];
                normals[index] = normal.LengthSquared() >= 0.000001f ? Vector3.Normalize(normal) : Vector3.UnitZ;
            }
        }

        private static int MapSculptCoordinate(int index, int count, int sourceCount)
        {
            return (int)((long)index * sourceCount / (count - 1));
        }

        private static float DecodeUnsigned(ReadOnlySpan<byte> bytes, int offset, float minimum, float maximum)
        {
            var encoded = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2));
            return minimum + encoded / 65535f * (maximum - minimum);
        }

        private static int ReadInteger(LlsdXml.Map map, string name)
        {
            return map.Entries.TryGetValue(name, out var value) == true && value is LlsdXml.Scalar<int> integer
                ? integer.Data
                : throw new FormatException("MeshIntegerMissing");
        }

        private static ReadOnlySpan<byte> ReadBinary(LlsdXml.Map map, string name)
        {
            return map.Entries.TryGetValue(name, out var value) == true
                && value is LlsdXml.Scalar<ReadOnlyMemory<byte>> binary
                ? binary.Data.Span
                : throw new FormatException("MeshBinaryMissing");
        }

        private static Vector3 ReadVector3(LlsdXml.Map map, string name)
        {
            var values = ReadNumbers(map, name, 3);
            return new Vector3(values[0], values[1], values[2]);
        }

        private static Vector2 ReadVector2(LlsdXml.Map map, string name)
        {
            var values = ReadNumbers(map, name, 2);
            return new Vector2(values[0], values[1]);
        }

        private static float[] ReadNumbers(LlsdXml.Map map, string name, int count)
        {
            if (map.Entries.TryGetValue(name, out var value) == false || value is not LlsdXml.Array array || array.Items.Count < count)
            {
                throw new FormatException("MeshDomainMissing");
            }

            var result = new float[count];
            for (var index = 0; index < count; index++)
            {
                result[index] = array.Items[index] switch
                {
                    LlsdXml.Scalar<double> real => (float)real.Data,
                    LlsdXml.Scalar<int> integer => integer.Data,
                    _ => throw new FormatException("MeshDomainInvalid"),
                };
            }

            return result;
        }

        private static LlsdXml.Map RequireMap(LlsdXml.Value value)
        {
            return value as LlsdXml.Map ?? throw new FormatException("MeshMapExpected");
        }

        private static LlsdXml.Array RequireArray(LlsdXml.Value value)
        {
            return value as LlsdXml.Array ?? throw new FormatException("MeshArrayExpected");
        }
    }
}
