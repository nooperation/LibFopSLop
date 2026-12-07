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
        // llmeshrepository.cpp searches down to lower LODs before trying higher ones.
        private static readonly int[][] s_lodFallbackOrder = [[0, 1, 2, 3], [1, 0, 2, 3], [2, 1, 0, 3], [3, 2, 1, 0]];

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
            var payload = asset[headerSize..];
            var block = FindLodBlock(header, payload.Length, requestedLod);
            var compressed = payload.Slice(block.Offset, block.Size).ToArray();
            var decoded = Decompress(compressed);
            var faces = RequireArray(LlsdBinary.Read(decoded));
            var skin = ReadSkin(header, payload);
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var textureCoordinates = new List<Vector2>();
            var materialSlots = new List<int>();
            var indices = new List<uint>();
            var jointIndices = new List<byte>();
            var weights = new List<Vector4>();
            var hasWeights = false;
            var materialSlot = 0;
            foreach (var faceValue in faces.Items)
            {
                var face = RequireMap(faceValue);
                var currentMaterialSlot = materialSlot++;
                if (face.Entries.ContainsKey("NoGeometry") == true)
                {
                    continue;
                }

                var packedWeights = face.Entries.ContainsKey("Weights") == true
                    ? ReadBinary(face, "Weights")
                    : ReadOnlySpan<byte>.Empty;
                hasWeights |= packedWeights.Length > 0;
                DecodeMeshFace(
                    face,
                    positions,
                    normals,
                    textureCoordinates,
                    materialSlots,
                    indices,
                    jointIndices,
                    weights,
                    packedWeights,
                    currentMaterialSlot);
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
                Skin = skin,
                SkinWeights = skin is not null && hasWeights == true && jointIndices.Count == positions.Count * 4
                    ? new WorldMeshSkinWeights(jointIndices.ToArray(), weights.ToArray())
                    : null,
            };
        }

        /// <summary>
        /// Decodes the sculpt texture to an RGBA map without imposing a grid. The prim's own path/profile
        /// parameters determine the topology, matching the viewer's sculpt volume generation.
        /// </summary>
        public static WorldObjectMesh DecodeSculptMap(ReadOnlySpan<byte> texture, byte sculptType)
        {
            using var input = new MemoryStream(texture.ToArray(), writable: false);
            using var bitmap = J2kImage.DecodeToImage<SKBitmap>(input)
                ?? throw new FormatException("SculptTextureDecodeFailed");
            if (bitmap.Width < 1 || bitmap.Height < 1)
            {
                throw new FormatException("SculptTextureTooSmall");
            }

            var topology = (byte)(sculptType & 0x3F);
            if (topology is < 1 or > 4)
            {
                throw new FormatException("SculptTopologyUnsupported");
            }

            var pixels = new byte[checked(bitmap.Width * bitmap.Height * 4)];
            for (var y = 0; y < bitmap.Height; y++)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var color = bitmap.GetPixel(x, y);
                    var offset = (y * bitmap.Width + x) * 4;
                    pixels[offset] = color.Red;
                    pixels[offset + 1] = color.Green;
                    pixels[offset + 2] = color.Blue;
                    pixels[offset + 3] = color.Alpha;
                }
            }

            return new WorldObjectMesh([], [], [], [])
            {
                SculptMap = new WorldSculptMap(pixels, bitmap.Width, bitmap.Height, sculptType),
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
            List<byte> jointIndices,
            List<Vector4> weights,
            ReadOnlySpan<byte> packedWeights,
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
            var weightOffset = 0;
            for (var index = 0; index < vertexCount; index++)
            {
                var positionOffset = index * 6;
                materialSlots.Add(materialSlot);
                DecodeVertexWeights(packedWeights, ref weightOffset, jointIndices, weights);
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

        private static WorldMeshSkin? ReadSkin(LlsdXml.Map header, ReadOnlySpan<byte> payload)
        {
            if (header.Entries.TryGetValue("skin", out var value) == false || value is not LlsdXml.Map block)
            {
                return null;
            }

            try
            {
                var offset = ReadInteger(block, "offset");
                var size = ReadInteger(block, "size");
                if (offset < 0 || size <= 0 || offset > payload.Length - size)
                {
                    return null;
                }

                var skin = RequireMap(LlsdBinary.Read(Decompress(payload.Slice(offset, size).ToArray())));
                if (skin.Entries.TryGetValue("joint_names", out var namesValue) == false
                    || namesValue is not LlsdXml.Array names
                    || skin.Entries.TryGetValue("inverse_bind_matrix", out var matricesValue) == false
                    || matricesValue is not LlsdXml.Array matrices
                    || names.Items.Count == 0
                    || names.Items.Count != matrices.Items.Count)
                {
                    return null;
                }

                var jointNames = new string[names.Items.Count];
                for (var index = 0; index < jointNames.Length; index++)
                {
                    if (names.Items[index] is not LlsdXml.Scalar<string> name || string.IsNullOrWhiteSpace(name.Data))
                    {
                        return null;
                    }

                    jointNames[index] = name.Data;
                }

                var inverseBindMatrices = new Matrix4x4[matrices.Items.Count];
                for (var index = 0; index < inverseBindMatrices.Length; index++)
                {
                    if (TryReadMatrix(matrices.Items[index], out inverseBindMatrices[index]) == false)
                    {
                        return null;
                    }
                }

                var bindShapeMatrix = Matrix4x4.Identity;
                if (skin.Entries.TryGetValue("bind_shape_matrix", out var bindShapeValue) == true
                    && TryReadMatrix(bindShapeValue, out var parsedBindShape) == true)
                {
                    bindShapeMatrix = parsedBindShape;
                }

                Matrix4x4[]? alternateBindMatrices = null;
                if (skin.Entries.TryGetValue("alt_inverse_bind_matrix", out var alternateValue) == true
                    && alternateValue is LlsdXml.Array alternateArray
                    && alternateArray.Items.Count == jointNames.Length)
                {
                    var parsedAlternate = new Matrix4x4[alternateArray.Items.Count];
                    var complete = true;
                    for (var index = 0; index < parsedAlternate.Length; index++)
                    {
                        if (TryReadMatrix(alternateArray.Items[index], out parsedAlternate[index]) == false)
                        {
                            complete = false;
                            break;
                        }
                    }

                    if (complete == true)
                    {
                        alternateBindMatrices = parsedAlternate;
                    }
                }

                var pelvisOffset = 0f;
                if (skin.Entries.TryGetValue("pelvis_offset", out var pelvisValue) == true)
                {
                    pelvisOffset = pelvisValue switch
                    {
                        LlsdXml.Scalar<double> real => (float)real.Data,
                        LlsdXml.Scalar<int> integer => integer.Data,
                        _ => 0f,
                    };
                    if (float.IsFinite(pelvisOffset) == false)
                    {
                        pelvisOffset = 0;
                    }
                }

                var lockScale = skin.Entries.TryGetValue("lock_scale_if_joint_position", out var lockValue) == true
                    && lockValue switch
                    {
                        LlsdXml.Scalar<bool> flag => flag.Data,
                        LlsdXml.Scalar<int> integer => integer.Data != 0,
                        _ => false,
                    };

                return new WorldMeshSkin(jointNames, inverseBindMatrices, bindShapeMatrix)
                {
                    AltInverseBindMatrices = alternateBindMatrices,
                    PelvisOffset = pelvisOffset,
                    LockScaleIfJointPosition = lockScale,
                };
            }
            catch (Exception exception) when (exception is FormatException or InvalidDataException or ArgumentException or IOException)
            {
                return null;
            }
        }

        private static bool TryReadMatrix(LlsdXml.Value value, out Matrix4x4 matrix)
        {
            matrix = Matrix4x4.Identity;
            if (value is not LlsdXml.Array array || array.Items.Count < 16)
            {
                return false;
            }

            var values = new float[16];
            for (var index = 0; index < values.Length; index++)
            {
                values[index] = array.Items[index] switch
                {
                    LlsdXml.Scalar<double> real => (float)real.Data,
                    LlsdXml.Scalar<int> integer => integer.Data,
                    _ => float.NaN,
                };
                if (float.IsFinite(values[index]) == false)
                {
                    return false;
                }
            }

            matrix = new Matrix4x4(
                values[0], values[1], values[2], values[3],
                values[4], values[5], values[6], values[7],
                values[8], values[9], values[10], values[11],
                values[12], values[13], values[14], values[15]);
            return true;
        }

        private static void DecodeVertexWeights(
            ReadOnlySpan<byte> packed,
            ref int offset,
            List<byte> jointIndices,
            List<Vector4> weights)
        {
            if (packed.Length == 0)
            {
                jointIndices.Add(0);
                jointIndices.Add(0);
                jointIndices.Add(0);
                jointIndices.Add(0);
                weights.Add(Vector4.Zero);
                return;
            }

            Span<byte> joints = stackalloc byte[4];
            Span<float> values = stackalloc float[4];
            joints.Clear();
            values.Clear();
            var count = 0;
            var joint = offset < packed.Length ? packed[offset++] : (byte)0xFF;
            while (joint != 0xFF && offset + 1 < packed.Length && count < 4)
            {
                var influence = (ushort)(packed[offset] | (packed[offset + 1] << 8));
                offset += 2;
                joints[count] = joint;
                values[count] = Math.Clamp(influence / 65535f, 0.001f, 0.999f);
                count++;
                if (count >= 4)
                {
                    break;
                }

                joint = offset < packed.Length ? packed[offset++] : (byte)0xFF;
            }

            if (count == 0)
            {
                joints[0] = 0;
                values[0] = 0.999f;
            }

            for (var index = 0; index < 4; index++)
            {
                jointIndices.Add(joints[index]);
            }

            weights.Add(new Vector4(values[0], values[1], values[2], values[3]));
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
