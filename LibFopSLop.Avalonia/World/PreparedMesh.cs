using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// A mesh level (and a skin) of detail as the disk cache keeps it: unpacked, its bad triangles dropped, the rest already in
    /// vertex cache order, and still in the asset's 16-bit numbers. It takes the place of the asset's own block, a zlib stream of
    /// binary LLSD, and is told from it by its first bytes.
    /// <para>
    /// Of the time to decode a level, 15% was inflating it and 75% <see cref="WorldVertexCacheOptimizer"/>, whose result was
    /// thrown away and worked out again at every visit. Every decode goes through this form, the first one too, so a mesh is the
    /// same whichever way it came. It is some 45% larger than the zlib stream.
    /// </para>
    /// <para>
    /// Layout, in the machine's byte order: magic, face count, vertex count, index count, then a <see cref="FaceHeader"/> per
    /// face, then per face positions (3 x u16), normals (3 x u16), texture coordinates (2 x u16), with weights joints (4 x u8)
    /// and influences (4 x u16, 0 for none), and triangle indices (u16, within the face).
    /// </para>
    /// </summary>
    internal static class PreparedMesh
    {
        // A zlib stream begins with 0x78
        private const uint LodMagic = 0x314D504C;  // LPM1
        private const uint SkinMagic = 0x3153504C; // LPS1
        private const int FileHeaderBytes = 16;
        private const int MaximumFaces = 4096;

        /// <summary>The middle of the packed range: no direction, so the decoder makes a normal from the triangles.</summary>
        private const ushort NoNormal = 32767;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct FaceHeader
        {
            public int MaterialSlot;
            public int VertexCount;
            public int IndexCount;
            public int HasWeights;
            public Vector3 PositionMinimum;
            public Vector3 PositionMaximum;
            public Vector2 TextureMinimum;
            public Vector2 TextureMaximum;

            public readonly long DataBytes => (VertexCount * (HasWeights != 0 ? 28L : 16L)) + (IndexCount * 2L);
        }

        private readonly record struct SourceFace(LlsdXml.Map Map, FaceHeader Header);

        public static bool IsPrepared(ReadOnlySpan<byte> block) =>
            block.Length >= 4 && MemoryMarshal.Read<uint>(block) is LodMagic or SkinMagic;

        public static bool IsPreparedLod(ReadOnlySpan<byte> block) => block.Length >= 4 && MemoryMarshal.Read<uint>(block) == LodMagic;

        public static bool IsPreparedSkin(ReadOnlySpan<byte> block) => block.Length >= 4 && MemoryMarshal.Read<uint>(block) == SkinMagic;

        /// <summary>
        /// Reads the faces of a level, following <c>LLVolume::unpackVolumeFacesInternal</c>'s tolerance: an empty or malformed
        /// face is skipped (its material slot is still consumed), an incomplete last triangle and any triangle with an index out
        /// of range are dropped, and only a face above 65,535 vertices (the U16 index limit) rejects the whole mesh.
        /// </summary>
        public static byte[] PrepareLod(LlsdXml.Array faces, bool optimizeVertexCache, int maximumVertices)
        {
            var sources = new List<SourceFace>(faces.Items.Count);
            var vertices = 0;
            var indices = 0;
            var bytes = (long)FileHeaderBytes;
            for (var slot = 0; slot < faces.Items.Count; slot++)
            {
                if (faces.Items[slot] is not LlsdXml.Map face
                    || face.Entries.ContainsKey("NoGeometry")
                    || TryReadHeader(face, slot, out var header) == false)
                {
                    continue;
                }

                vertices += header.VertexCount;
                indices += header.IndexCount;
                bytes += Unsafe.SizeOf<FaceHeader>() + header.DataBytes;
                if (vertices > maximumVertices)
                {
                    throw new FormatException("MeshVertexLimitExceeded");
                }

                sources.Add(new SourceFace(face, header));
            }

            if (sources.Count > MaximumFaces)
            {
                throw new FormatException("MeshFaceLimitExceeded");
            }

            var prepared = GC.AllocateUninitializedArray<byte>(checked((int)bytes));
            ReadOnlySpan<int> counts = [unchecked((int)LodMagic), sources.Count, vertices, indices];
            MemoryMarshal.AsBytes(counts).CopyTo(prepared);
            var headers = MemoryMarshal.Cast<byte, FaceHeader>(prepared.AsSpan(FileHeaderBytes, sources.Count * Unsafe.SizeOf<FaceHeader>()));
            var rest = prepared.AsSpan(FileHeaderBytes + (sources.Count * Unsafe.SizeOf<FaceHeader>()));
            for (var index = 0; index < sources.Count; index++)
            {
                WorldWorkBudget.Checkpoint();
                headers[index] = sources[index].Header;
                WriteFace(sources[index], ref rest, optimizeVertexCache);
            }

            return prepared;
        }

        public static WorldObjectMesh DecodeLod(ReadOnlySpan<byte> prepared, WorldMeshSkin? skin, int maximumVertices)
        {
            var headers = ReadHeaders(prepared, maximumVertices, out var vertexTotal, out var indexTotal, out var rest);
            if (vertexTotal == 0 || indexTotal < 3)
            {
                throw new FormatException("MeshContainsNoGeometry");
            }

            var hasWeights = false;
            foreach (ref readonly var header in headers)
            {
                hasWeights |= header.HasWeights != 0;
            }

            hasWeights &= skin is not null;
            var positions = GC.AllocateUninitializedArray<Vector3>(vertexTotal);
            var normals = GC.AllocateUninitializedArray<Vector3>(vertexTotal);
            var textureCoordinates = GC.AllocateUninitializedArray<Vector2>(vertexTotal);
            var materialSlots = GC.AllocateUninitializedArray<int>(vertexTotal);
            var indices = GC.AllocateUninitializedArray<uint>(indexTotal);
            // Zeroed: a face without weights in a mesh with some keeps joint 0 and no influence
            var joints = hasWeights ? new byte[vertexTotal * 4] : null;
            var weights = hasWeights ? new Vector4[vertexTotal] : null;
            var vertex = 0;
            var firstIndex = 0;
            foreach (ref readonly var header in headers)
            {
                WorldWorkBudget.Checkpoint();
                var count = header.VertexCount;
                Dequantize(
                    Take<ushort>(ref rest, count * 3),
                    MemoryMarshal.Cast<Vector3, float>(positions.AsSpan(vertex, count)),
                    [header.PositionMinimum.X, header.PositionMinimum.Y, header.PositionMinimum.Z],
                    [header.PositionMaximum.X, header.PositionMaximum.Y, header.PositionMaximum.Z]);
                Dequantize(
                    Take<ushort>(ref rest, count * 3),
                    MemoryMarshal.Cast<Vector3, float>(normals.AsSpan(vertex, count)),
                    [-1, -1, -1],
                    [1, 1, 1]);
                Dequantize(
                    Take<ushort>(ref rest, count * 2),
                    MemoryMarshal.Cast<Vector2, float>(textureCoordinates.AsSpan(vertex, count)),
                    [header.TextureMinimum.X, header.TextureMinimum.Y],
                    [header.TextureMaximum.X, header.TextureMaximum.Y]);
                materialSlots.AsSpan(vertex, count).Fill(header.MaterialSlot);
                if (header.HasWeights != 0)
                {
                    var packedJoints = Take<byte>(ref rest, count * 4);
                    var influences = Take<ushort>(ref rest, count * 4);
                    if (joints is not null && weights is not null)
                    {
                        packedJoints.CopyTo(joints.AsSpan(vertex * 4));
                        ReadInfluences(influences, MemoryMarshal.Cast<Vector4, float>(weights.AsSpan(vertex, count)));
                    }
                }

                var largest = Widen(Take<ushort>(ref rest, header.IndexCount), indices.AsSpan(firstIndex, header.IndexCount), (uint)vertex);
                if (header.IndexCount > 0 && largest >= count)
                {
                    throw new FormatException("PreparedMeshIndexInvalid");
                }

                vertex += count;
                firstIndex += header.IndexCount;
            }

            SecondLifeAssetMeshDecoder.FillMissingNormals(positions, normals, indices);
            return new WorldObjectMesh(positions, normals, textureCoordinates, indices)
            {
                MaterialSlots = materialSlots,
                Skin = skin,
                SkinWeights = joints is not null && weights is not null ? new WorldMeshSkinWeights(joints, weights) : null,
            };
        }

        /// <summary>The faces of a prepared level, once its numbers are known to add up to its length.</summary>
        private static ReadOnlySpan<FaceHeader> ReadHeaders(
            ReadOnlySpan<byte> prepared,
            int maximumVertices,
            out int vertices,
            out int indices,
            out ReadOnlySpan<byte> data)
        {
            if (prepared.Length < FileHeaderBytes || IsPreparedLod(prepared) == false)
            {
                throw new FormatException("PreparedMeshInvalid");
            }

            var counts = MemoryMarshal.Cast<byte, int>(prepared[..FileHeaderBytes]);
            var faces = counts[1];
            vertices = counts[2];
            indices = counts[3];
            data = prepared[FileHeaderBytes..];
            if (faces is < 0 or > MaximumFaces
                || vertices < 0
                || vertices > maximumVertices
                || indices < 0
                || data.Length < faces * Unsafe.SizeOf<FaceHeader>())
            {
                throw new FormatException("PreparedMeshInvalid");
            }

            var headers = MemoryMarshal.Cast<byte, FaceHeader>(data[..(faces * Unsafe.SizeOf<FaceHeader>())]);
            data = data[(faces * Unsafe.SizeOf<FaceHeader>())..];
            long vertexSum = 0;
            long indexSum = 0;
            long byteSum = 0;
            foreach (ref readonly var header in headers)
            {
                if (header.MaterialSlot < 0 || header.VertexCount is <= 0 or > 65535 || header.IndexCount < 0 || header.IndexCount % 3 != 0)
                {
                    throw new FormatException("PreparedMeshInvalid");
                }

                vertexSum += header.VertexCount;
                indexSum += header.IndexCount;
                byteSum += header.DataBytes;
            }

            if (vertexSum != vertices || indexSum != indices || byteSum != data.Length)
            {
                throw new FormatException("PreparedMeshInvalid");
            }

            return headers;
        }

        private static bool TryReadHeader(LlsdXml.Map face, int slot, out FaceHeader header)
        {
            header = default;
            var triangles = MemoryMarshal.Cast<byte, ushort>(SecondLifeAssetMeshDecoder.TryReadBinary(face, "TriangleList"));
            triangles = triangles[..(triangles.Length - (triangles.Length % 3))];
            var vertexCount = SecondLifeAssetMeshDecoder.TryReadBinary(face, "Position").Length / 6;
            if (triangles.Length < 3 || vertexCount == 0)
            {
                // "Empty face present" / "Zero vertices"
                return false;
            }

            if (vertexCount > 65535)
            {
                throw new FormatException("MeshFaceVertexLimitExceeded");
            }

            if (face.Entries.TryGetValue("PositionDomain", out var positionDomainValue) == false
                || positionDomainValue is not LlsdXml.Map positionDomain
                || SecondLifeAssetMeshDecoder.TryReadVector3(positionDomain, "Min", out header.PositionMinimum) == false
                || SecondLifeAssetMeshDecoder.TryReadVector3(positionDomain, "Max", out header.PositionMaximum) == false)
            {
                return false;
            }

            // A face without coordinates has all of them at zero
            if (SecondLifeAssetMeshDecoder.TryReadBinary(face, "TexCoord0").Length >= 4)
            {
                header.TextureMaximum = Vector2.One;
                if (face.Entries.TryGetValue("TexCoord0Domain", out var textureDomainValue)
                    && textureDomainValue is LlsdXml.Map textureDomain
                    && SecondLifeAssetMeshDecoder.TryReadVector2(textureDomain, "Min", out var textureMinimum)
                    && SecondLifeAssetMeshDecoder.TryReadVector2(textureDomain, "Max", out var textureMaximum))
                {
                    header.TextureMinimum = textureMinimum;
                    header.TextureMaximum = textureMaximum;
                }
            }

            header.MaterialSlot = slot;
            header.VertexCount = vertexCount;
            header.HasWeights = SecondLifeAssetMeshDecoder.TryReadBinary(face, "Weights").Length > 0 ? 1 : 0;
            for (var index = 0; index < triangles.Length; index += 3)
            {
                if (IsWithin(triangles, index, vertexCount))
                {
                    header.IndexCount += 3;
                }
            }

            return true;
        }

        private static bool IsWithin(ReadOnlySpan<ushort> triangles, int index, int vertexCount) =>
            triangles[index] < vertexCount && triangles[index + 1] < vertexCount && triangles[index + 2] < vertexCount;

        private static void WriteFace(SourceFace source, ref Span<byte> rest, bool optimizeVertexCache)
        {
            var (face, header) = source;
            var count = header.VertexCount;
            CopyPadded(SecondLifeAssetMeshDecoder.TryReadBinary(face, "Position"), Take<ushort>(ref rest, count * 3), 3, 0);
            CopyPadded(SecondLifeAssetMeshDecoder.TryReadBinary(face, "Normal"), Take<ushort>(ref rest, count * 3), 3, NoNormal);
            CopyPadded(SecondLifeAssetMeshDecoder.TryReadBinary(face, "TexCoord0"), Take<ushort>(ref rest, count * 2), 2, 0);
            if (header.HasWeights != 0)
            {
                var joints = Take<byte>(ref rest, count * 4);
                WriteWeights(SecondLifeAssetMeshDecoder.TryReadBinary(face, "Weights"), joints, Take<ushort>(ref rest, count * 4));
            }

            var triangles = MemoryMarshal.Cast<byte, ushort>(SecondLifeAssetMeshDecoder.TryReadBinary(face, "TriangleList"));
            var written = Take<ushort>(ref rest, header.IndexCount);
            var next = 0;
            for (var index = 0; index + 2 < triangles.Length; index += 3)
            {
                if (IsWithin(triangles, index, count))
                {
                    triangles.Slice(index, 3).CopyTo(written[next..]);
                    next += 3;
                }
            }

            if (optimizeVertexCache && written.Length >= 6)
            {
                OptimizeVertexCache(written, count);
            }
        }

        /// <summary>
        /// The <c>LLVolumeFace::cacheOptimize</c> step of <c>LLVolume::unpackVolumeFacesInternal</c> (llvolume.cpp:2846).
        /// </summary>
        private static void OptimizeVertexCache(Span<ushort> indices, int vertexCount)
        {
            var rented = ArrayPool<int>.Shared.Rent(indices.Length * 2);
            try
            {
                var source = rented.AsSpan(0, indices.Length);
                var ordered = rented.AsSpan(indices.Length, indices.Length);
                for (var index = 0; index < indices.Length; index++)
                {
                    source[index] = indices[index];
                }

                WorldVertexCacheOptimizer.Optimize(source, ordered, vertexCount);
                for (var index = 0; index < indices.Length; index++)
                {
                    indices[index] = (ushort)ordered[index];
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(rented);
            }
        }

        /// <summary>Copies whole vertices; those the asset has no values for get <paramref name="missing"/>.</summary>
        private static void CopyPadded(ReadOnlySpan<byte> packed, Span<ushort> destination, int components, ushort missing)
        {
            var values = MemoryMarshal.Cast<byte, ushort>(packed);
            var length = Math.Min(values.Length - (values.Length % components), destination.Length);
            values[..length].CopyTo(destination);
            destination[length..].Fill(missing);
        }

        /// <summary>Each vertex has up to four joints with an influence each; 0xFF ends a shorter list.</summary>
        private static void WriteWeights(ReadOnlySpan<byte> packed, Span<byte> joints, Span<ushort> influences)
        {
            joints.Clear();
            influences.Clear();
            var offset = 0;
            for (var vertex = 0; vertex < joints.Length; vertex += 4)
            {
                var count = 0;
                var joint = offset < packed.Length ? packed[offset++] : (byte)0xFF;
                while (joint != 0xFF && offset + 1 < packed.Length)
                {
                    joints[vertex + count] = joint;
                    // 0 stands for no influence; one that small is raised to 0.001 in any case
                    influences[vertex + count] = (ushort)Math.Max(1, packed[offset] | (packed[offset + 1] << 8));
                    offset += 2;
                    count++;
                    if (count >= 4)
                    {
                        break;
                    }

                    joint = offset < packed.Length ? packed[offset++] : (byte)0xFF;
                }

                if (count == 0)
                {
                    influences[vertex] = ushort.MaxValue;
                }
            }
        }

        /// <summary>
        /// Unpacks 16-bit fractions of a range, whose limits repeat with every vertex. Vectors of the size every processor the
        /// viewer runs on has (SSE2, NEON); the operations and their order are the scalar ones, so the results are the same bits.
        /// </summary>
        internal static void Dequantize(ReadOnlySpan<ushort> source, Span<float> destination, ReadOnlySpan<float> minimum, ReadOnlySpan<float> maximum)
        {
            const int Block = 12; // Whole vectors and whole vertices, of two components or three
            var components = minimum.Length;
            destination = destination[..source.Length];
            var next = 0;
            if (Vector128.IsHardwareAccelerated && source.Length >= Block)
            {
                Span<float> minima = stackalloc float[Block];
                Span<float> ranges = stackalloc float[Block];
                for (var index = 0; index < Block; index++)
                {
                    minima[index] = minimum[index % components];
                    ranges[index] = maximum[index % components] - minimum[index % components];
                }

                var minimum0 = Vector128.Create<float>(minima);
                var minimum1 = Vector128.Create<float>(minima[4..]);
                var minimum2 = Vector128.Create<float>(minima[8..]);
                var range0 = Vector128.Create<float>(ranges);
                var range1 = Vector128.Create<float>(ranges[4..]);
                var range2 = Vector128.Create<float>(ranges[8..]);
                var scale = Vector128.Create(65535f);
                for (; next + Block <= source.Length; next += Block)
                {
                    var first = Vector128.Create(source[next..]);
                    var last = Vector128.Create(source[(next + 4)..]);
                    var target = destination.Slice(next, Block);
                    (minimum0 + (ToSingle(Vector128.WidenLower(first)) / scale * range0)).CopyTo(target);
                    (minimum1 + (ToSingle(Vector128.WidenUpper(first)) / scale * range1)).CopyTo(target[4..]);
                    (minimum2 + (ToSingle(Vector128.WidenUpper(last)) / scale * range2)).CopyTo(target[8..]);
                }
            }

            for (; next < source.Length; next++)
            {
                var component = next % components;
                destination[next] = minimum[component] + (source[next] / 65535f * (maximum[component] - minimum[component]));
            }
        }

        private static Vector128<float> ToSingle(Vector128<uint> value) => Vector128.ConvertToSingle(value.AsInt32());

        internal static void ReadInfluences(ReadOnlySpan<ushort> source, Span<float> destination)
        {
            destination = destination[..source.Length];
            var next = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                var scale = Vector128.Create(65535f);
                var least = Vector128.Create(0.001f);
                var most = Vector128.Create(0.999f);
                for (; next + 8 <= source.Length; next += 8)
                {
                    var packed = Vector128.Create(source[next..]);
                    var low = ToSingle(Vector128.WidenLower(packed));
                    var high = ToSingle(Vector128.WidenUpper(packed));
                    var target = destination.Slice(next, 8);
                    Vector128.AndNot(Vector128.Min(Vector128.Max(low / scale, least), most), Vector128.Equals(low, Vector128<float>.Zero)).CopyTo(target);
                    Vector128.AndNot(Vector128.Min(Vector128.Max(high / scale, least), most), Vector128.Equals(high, Vector128<float>.Zero)).CopyTo(target[4..]);
                }
            }

            for (; next < source.Length; next++)
            {
                destination[next] = source[next] == 0 ? 0f : Math.Clamp(source[next] / 65535f, 0.001f, 0.999f);
            }
        }

        /// <summary>Moves a face's indices to the mesh's and returns the largest one the face had.</summary>
        internal static uint Widen(ReadOnlySpan<ushort> source, Span<uint> destination, uint firstVertex)
        {
            destination = destination[..source.Length];
            var next = 0;
            var largest = (ushort)0;
            if (Vector128.IsHardwareAccelerated && source.Length >= 8)
            {
                var first = Vector128.Create(firstVertex);
                var maximum = Vector128<ushort>.Zero;
                for (; next + 8 <= source.Length; next += 8)
                {
                    var packed = Vector128.Create(source[next..]);
                    maximum = Vector128.Max(maximum, packed);
                    var target = destination.Slice(next, 8);
                    (Vector128.WidenLower(packed) + first).CopyTo(target);
                    (Vector128.WidenUpper(packed) + first).CopyTo(target[4..]);
                }

                for (var lane = 0; lane < 8; lane++)
                {
                    largest = Math.Max(largest, maximum.GetElement(lane));
                }
            }

            for (; next < source.Length; next++)
            {
                largest = Math.Max(largest, source[next]);
                destination[next] = source[next] + firstVertex;
            }

            return largest;
        }

        private static ReadOnlySpan<T> Take<T>(ref ReadOnlySpan<byte> rest, int count)
            where T : unmanaged
        {
            var taken = MemoryMarshal.Cast<byte, T>(rest[..(count * Unsafe.SizeOf<T>())]);
            rest = rest[(count * Unsafe.SizeOf<T>())..];
            return taken;
        }

        private static Span<T> Take<T>(ref Span<byte> rest, int count)
            where T : unmanaged
        {
            var taken = MemoryMarshal.Cast<byte, T>(rest[..(count * Unsafe.SizeOf<T>())]);
            rest = rest[(count * Unsafe.SizeOf<T>())..];
            return taken;
        }

        public static byte[] PrepareSkin(WorldMeshSkin skin)
        {
            using var stream = new MemoryStream(256 + (skin.JointNames.Length * 160));
            using var writer = new BinaryWriter(stream, Encoding.UTF8);
            writer.Write(SkinMagic);
            writer.Write(skin.JointNames.Length);
            writer.Write(skin.AltInverseBindMatrices is not null);
            writer.Write(skin.LockScaleIfJointPosition);
            writer.Write(skin.PelvisOffset);
            writer.Write(MemoryMarshal.AsBytes([skin.BindShapeMatrix]));
            writer.Write(MemoryMarshal.AsBytes(skin.InverseBindMatrices.AsSpan()));
            writer.Write(MemoryMarshal.AsBytes((skin.AltInverseBindMatrices ?? []).AsSpan()));
            foreach (var name in skin.JointNames)
            {
                writer.Write(name);
            }

            writer.Flush();
            return stream.ToArray();
        }

        public static WorldMeshSkin DecodeSkin(byte[] prepared)
        {
            try
            {
                using var reader = new BinaryReader(new MemoryStream(prepared, writable: false), Encoding.UTF8);
                if (reader.ReadUInt32() != SkinMagic)
                {
                    throw new FormatException("PreparedSkinInvalid");
                }

                var joints = reader.ReadInt32();
                var hasAlternate = reader.ReadBoolean();
                var lockScale = reader.ReadBoolean();
                var pelvisOffset = reader.ReadSingle();
                if (joints <= 0 || joints > prepared.Length / Unsafe.SizeOf<Matrix4x4>())
                {
                    throw new FormatException("PreparedSkinInvalid");
                }

                var bindShape = new Matrix4x4[1];
                var inverse = new Matrix4x4[joints];
                var alternate = hasAlternate ? new Matrix4x4[joints] : null;
                reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(bindShape.AsSpan()));
                reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(inverse.AsSpan()));
                reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(alternate.AsSpan()));
                var names = new string[joints];
                for (var index = 0; index < joints; index++)
                {
                    names[index] = reader.ReadString();
                }

                return new WorldMeshSkin(names, inverse, bindShape[0])
                {
                    AltInverseBindMatrices = alternate,
                    PelvisOffset = pelvisOffset,
                    LockScaleIfJointPosition = lockScale,
                };
            }
            catch (EndOfStreamException exception)
            {
                throw new FormatException("PreparedSkinInvalid", exception);
            }
        }
    }
}
