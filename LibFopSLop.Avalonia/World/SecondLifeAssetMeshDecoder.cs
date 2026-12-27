using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using LibFopSLop.Protocol;
using SkiaSharp;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>One compressed mesh asset block and its offset inside the payload (the header is excluded).</summary>
    public readonly record struct SecondLifeMeshBlock(string Name, int Offset, int Size);

    /// <summary>The mesh asset's binary LLSD header and the block ranges it describes.</summary>
    public sealed record SecondLifeMeshLayout(
        int HeaderSize,
        int TotalSize,
        IReadOnlyDictionary<string, SecondLifeMeshBlock> Blocks);

    /// <summary>A mesh asset header plus the compressed blocks fetched for it, as stored in the block cache.</summary>
    public sealed record SecondLifeMeshBlockSet(byte[] Header, IReadOnlyDictionary<string, byte[]> Blocks);

    /// <summary>
    /// A mesh's physics data (LLModel::Decomposition): convex hulls from the <c>physics_convex</c> block, its base hull
    /// (BoundingVerts), and the <c>physics_mesh</c> triangles, all in the mesh's normalized domain.
    /// </summary>
    public sealed record SecondLifeMeshPhysics(
        IReadOnlyList<Vector3[]> Hulls,
        Vector3[] BaseHull,
        Vector3[]? PhysicsMeshPositions,
        uint[]? PhysicsMeshIndices);

    public static class SecondLifeAssetMeshDecoder
    {
        private const int MaximumDecodedBytes = 32 * 1024 * 1024;
        private const int MaximumVertices = 250_000;
        private static readonly string[] s_lodNames = ["lowest_lod", "low_lod", "medium_lod", "high_lod"];
        // llmeshrepository.cpp searches down to lower LODs before trying higher ones.
        private static readonly int[][] s_lodFallbackOrder = [[0, 1, 2, 3], [1, 0, 2, 3], [2, 1, 0, 3], [3, 2, 1, 0]];
        private static readonly string[][] s_lodCandidateNames = s_lodFallbackOrder
            .Select(order => order.Select(index => s_lodNames[index]).ToArray())
            .ToArray();

        /// <summary>Block names tried for a requested LOD, in the viewer's lower-before-higher order.</summary>
        public static IReadOnlyList<string> GetLodBlockNames(int requestedLod)
        {
            if (requestedLod < 0 || requestedLod >= s_lodNames.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(requestedLod));
            }

            return s_lodCandidateNames[requestedLod];
        }

        /// <summary>
        /// Parses only the binary LLSD header (the first 4096 bytes are enough for SL mesh assets) and
        /// reports every block's payload offset and size, so a mesh can be fetched with HTTP Range.
        /// </summary>
        public static bool TryReadLayout(ReadOnlySpan<byte> headerBytes, out SecondLifeMeshLayout? layout)
        {
            layout = null;
            try
            {
                var header = RequireMap(LlsdBinary.ReadPrefix(headerBytes, out var headerSize));
                var blocks = new Dictionary<string, SecondLifeMeshBlock>(StringComparer.Ordinal);
                var payloadEnd = 0;
                foreach (var entry in header.Entries)
                {
                    if (entry.Value is not LlsdXml.Map block
                        || block.Entries.ContainsKey("offset") == false
                        || block.Entries.ContainsKey("size") == false)
                    {
                        continue;
                    }

                    var offset = ReadInteger(block, "offset");
                    var size = ReadInteger(block, "size");
                    if (offset < 0 || size <= 0)
                    {
                        continue;
                    }

                    blocks[entry.Key] = new SecondLifeMeshBlock(entry.Key, offset, size);
                    payloadEnd = Math.Max(payloadEnd, offset + size);
                }

                if (headerSize <= 0 || blocks.Count == 0 || payloadEnd <= 0)
                {
                    return false;
                }

                layout = new SecondLifeMeshLayout(headerSize, checked(headerSize + payloadEnd), blocks);
                return true;
            }
            catch (Exception exception) when (exception is FormatException or ArgumentException
                or InvalidDataException or OverflowException)
            {
                return false;
            }
        }

        /// <summary>A block that lies whole within the asset's first bytes, or null.</summary>
        internal static byte[]? TakeBlock(ReadOnlySpan<byte> firstBytes, SecondLifeMeshLayout layout, string name) =>
            layout.Blocks.TryGetValue(name, out var block) && (long)layout.HeaderSize + block.Offset + block.Size <= firstBytes.Length
                ? firstBytes.Slice(layout.HeaderSize + block.Offset, block.Size).ToArray()
                : null;

        /// <summary>
        /// Decodes a mesh from its header plus the fetched block bytes. Missing skin data falls back to
        /// the full-asset path rather than silently decoding an unskinned rigged mesh.
        /// </summary>
        public static WorldObjectMesh DecodeMesh(
            SecondLifeMeshLayout layout,
            ReadOnlySpan<byte> headerBytes,
            IReadOnlyDictionary<string, byte[]> blocks,
            int requestedLod)
        {
            ArgumentNullException.ThrowIfNull(layout);
            ArgumentNullException.ThrowIfNull(blocks);
            if (requestedLod < 0 || requestedLod >= s_lodNames.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(requestedLod));
            }

            string? lodName = null;
            var lodBlock = default(SecondLifeMeshBlock);
            foreach (var name in s_lodCandidateNames[requestedLod])
            {
                if (layout.Blocks.TryGetValue(name, out var block) == true && blocks.ContainsKey(name) == true)
                {
                    lodName = name;
                    lodBlock = block;
                    break;
                }
            }

            if (lodName is null)
            {
                throw new FormatException("MeshLodMissingOrInvalid");
            }

            var hasSkin = layout.Blocks.TryGetValue("skin", out var skinBlock);
            if (hasSkin == true && blocks.ContainsKey("skin") == false)
            {
                throw new FormatException("MeshSkinMissing");
            }

            // The blocks are decoded where they are. The version before laid them out in a zeroed copy of the
            // asset up to the end of the block (the whole asset for the finest LOD, which is stored last) and
            // decoded that: a quarter of the large-object allocation of a walk through a city.
            var lodData = blocks[lodName];
            if (lodData.Length < lodBlock.Size)
            {
                throw new FormatException("MeshBlockTruncated");
            }

            WorldMeshSkin? skin = null;
            if (hasSkin == true)
            {
                var skinData = blocks["skin"];
                if (skinData.Length < skinBlock.Size)
                {
                    throw new FormatException("MeshBlockTruncated");
                }

                skin = skinBlock.Size > 0 ? DecodeSkin(skinData.AsSpan(0, skinBlock.Size)) : null;
            }

            return DecodeMeshFaces(lodData.AsSpan(0, lodBlock.Size), skin);
        }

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
            return DecodeMeshFaces(payload.Slice(block.Offset, block.Size), ReadSkin(header, payload));
        }

        /// <summary>Decodes one compressed LOD block (the face array) into a mesh carrying <paramref name="skin"/>.</summary>
        /// <summary>
        /// The lists one mesh decode fills before it copies out arrays of the exact size, kept for the next decode.
        /// <para>
        /// A decode used to start seven empty lists and let them grow by doubling, so every mesh allocated about
        /// twice what it kept, and the grown-out arrays of a mesh of any size are large objects. Together with the
        /// copy the LLSD reader made of every packed block, that was 30% of all large-object allocation while
        /// moving through a part of a city not yet seen (460 MB in 21 s), and large-object allocation is what
        /// starts every background collection there. <c>LIBFOPSLOP_MESH_DECODE_SCRATCH=0</c> restores it for a
        /// comparison.
        /// </para>
        /// </summary>
        internal sealed class FaceScratch
        {
            /// <summary>A list that grew past this many elements is let go after its decode.</summary>
            internal const int MaximumRetainedElements = 1 << 17;

            private static readonly Stack<FaceScratch> s_free = new();
            private static readonly int s_maximumFree = Math.Clamp(Environment.ProcessorCount, 1, 4);
            private static long s_rents;
            private static long s_reuses;

            public readonly List<Vector3> Positions = [];
            public readonly List<Vector3> Normals = [];
            public readonly List<Vector2> TextureCoordinates = [];
            public readonly List<int> MaterialSlots = [];
            public readonly List<uint> Indices = [];
            public readonly List<byte> JointIndices = [];
            public readonly List<Vector4> Weights = [];

            public static bool Enabled { get; set; } =
                Environment.GetEnvironmentVariable("LIBFOPSLOP_MESH_DECODE_SCRATCH") != "0";

            /// <summary>Decodes that asked for scratch lists, and those that got a set used before.</summary>
            public static (long Rents, long Reuses) Totals => (Interlocked.Read(ref s_rents), Interlocked.Read(ref s_reuses));

            public static FaceScratch Rent()
            {
                Interlocked.Increment(ref s_rents);
                if (Enabled == true)
                {
                    lock (s_free)
                    {
                        if (s_free.Count > 0)
                        {
                            Interlocked.Increment(ref s_reuses);
                            return s_free.Pop();
                        }
                    }
                }

                return new FaceScratch();
            }

            public static void Return(FaceScratch scratch)
            {
                if (Enabled == false)
                {
                    return;
                }

                Reset(scratch.Positions, MaximumRetainedElements);
                Reset(scratch.Normals, MaximumRetainedElements);
                Reset(scratch.TextureCoordinates, MaximumRetainedElements);
                Reset(scratch.MaterialSlots, MaximumRetainedElements);
                // Three indices a triangle, four joints a vertex.
                Reset(scratch.Indices, MaximumRetainedElements * 4);
                Reset(scratch.JointIndices, MaximumRetainedElements * 4);
                Reset(scratch.Weights, MaximumRetainedElements);
                lock (s_free)
                {
                    if (s_free.Count < s_maximumFree)
                    {
                        s_free.Push(scratch);
                    }
                }
            }

            private static void Reset<T>(List<T> list, int maximumRetained)
            {
                list.Clear();
                if (list.Capacity > maximumRetained)
                {
                    list.Capacity = 0;
                }
            }
        }

        private static WorldObjectMesh DecodeMeshFaces(ReadOnlySpan<byte> compressedLod, WorldMeshSkin? skin)
        {
            var decoded = DecompressPooled(compressedLod, out var decodedLength);
            var scratch = FaceScratch.Rent();
            try
            {
                // With the scratch on, the packed blocks are read in place from the rented buffer, which is held
                // until the faces are decoded; off, the reader copies each one out as it always did.
                var faces = RequireArray(FaceScratch.Enabled == true
                    ? LlsdBinary.ReadShared(decoded.AsMemory(0, decodedLength))
                    : LlsdBinary.Read(decoded.AsSpan(0, decodedLength)));
                return DecodeMeshFaces(faces, skin, scratch);
            }
            finally
            {
                FaceScratch.Return(scratch);
                ArrayPool<byte>.Shared.Return(decoded);
            }
        }

        private static WorldObjectMesh DecodeMeshFaces(LlsdXml.Array faces, WorldMeshSkin? skin, FaceScratch scratch)
        {
            var positions = scratch.Positions;
            var normals = scratch.Normals;
            var textureCoordinates = scratch.TextureCoordinates;
            var materialSlots = scratch.MaterialSlots;
            var indices = scratch.Indices;
            var jointIndices = scratch.JointIndices;
            var weights = scratch.Weights;
            var hasWeights = false;
            var materialSlot = 0;
            foreach (var faceValue in faces.Items)
            {
                // Every face consumes its material slot, even one that is skipped below.
                var currentMaterialSlot = materialSlot++;
                if (faceValue is not LlsdXml.Map face || face.Entries.ContainsKey("NoGeometry") == true)
                {
                    continue;
                }

                var packedWeights = TryReadBinary(face, "Weights");
                hasWeights |= packedWeights.Length > 0;
                WorldWorkBudget.Checkpoint();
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
                    currentMaterialSlot,
                    optimizeVertexCache: true);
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
        /// Decodes the sculpt texture to a bottom-up RGBA map without imposing a grid. The prim's own path/profile
        /// parameters determine the topology, matching the viewer's sculpt volume generation.
        /// </summary>
        public static WorldObjectMesh DecodeSculptMap(ReadOnlySpan<byte> texture, byte sculptType)
        {
            var bitmap = DecodeSculptImage(texture);
            if (bitmap.Width < 1 || bitmap.Height < 1)
            {
                throw new FormatException("SculptTextureTooSmall");
            }

            // Topology 0 (LL_SCULPT_TYPE_NONE, e.g. type 128 = none + mirror) is a valid sculpt: the official
            // viewer still maps the texture onto the prim's path/profile with clamped edges and the non-sculpt
            // normal rules (LLSculptParams::setSculptTexture accepts it; llvolume.cpp:3172-3240, 7308).
            var topology = (byte)(sculptType & 0x3F);
            if (topology > 4)
            {
                throw new FormatException("SculptTopologyUnsupported");
            }

            // LLImageRaw stores decoded images bottom-up, and sculptGenerateMapVertices indexes that raw
            // buffer: map row 0 is the bottom image row. Store the map the same way.
            var pixels = new byte[checked(bitmap.Width * bitmap.Height * 4)];
            for (var y = 0; y < bitmap.Height; y++)
            {
                var mapRow = bitmap.Height - 1 - y;
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var color = bitmap.GetPixel(x, y);
                    var offset = (mapRow * bitmap.Width + x) * 4;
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

        /// <summary>A decoded sculpt texture (top-down RGBA) with SKBitmap-style pixel access.</summary>
        private sealed class SculptImage(int width, int height, byte[] rgba)
        {
            public int Width { get; } = width;

            public int Height { get; } = height;

            public SKColor GetPixel(int x, int y)
            {
                var offset = ((y * Width) + x) * 4;
                return new SKColor(rgba[offset], rgba[offset + 1], rgba[offset + 2], rgba[offset + 3]);
            }
        }

        private static SculptImage DecodeSculptImage(ReadOnlySpan<byte> texture)
        {
            // Grid sculpt maps are always JPEG2000 codestreams; anything else is a local file (LT2b), decoded like a local
            // texture (PNG/JPEG/BMP/TGA, power-of-two scaled as LLLocalBitmap::decodeBitmap does).
            if (Services.LocalImageDecoder.IsJpeg2000(texture) == false)
            {
                var local = Services.LocalImageDecoder.Decode(texture.ToArray())
                    ?? throw new FormatException("SculptTextureDecodeFailed");
                return new SculptImage(local.Width, local.Height, local.Rgba);
            }

            try
            {
                var image = Jpeg2000.Jpeg2000Decoder.DecodeRgba(texture);
                return new SculptImage(image.Width, image.Height, image.Rgba);
            }
            catch (Jpeg2000.Jpeg2000Exception exception)
            {
                throw new FormatException("SculptTextureDecodeFailed", exception);
            }
        }

        public static WorldObjectMesh DecodeSculpt(ReadOnlySpan<byte> texture, byte sculptType)
        {
            var bitmap = DecodeSculptImage(texture);
            if (bitmap.Width < 2 || bitmap.Height < 2)
            {
                throw new FormatException("SculptTextureTooSmall");
            }

            // Topology 0 (LL_SCULPT_TYPE_NONE, e.g. type 128 = none + mirror) is a valid sculpt: the official
            // viewer still maps the texture onto the prim's path/profile with clamped edges and the non-sculpt
            // normal rules (LLSculptParams::setSculptTexture accepts it; llvolume.cpp:3172-3240, 7308).
            var topology = (byte)(sculptType & 0x3F);
            if (topology > 4)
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

        /// <summary>LLModel::Decomposition::fromLLSD (llmodel.cpp:1842-1940) for a compressed <c>physics_convex</c> block.</summary>
        public static (IReadOnlyList<Vector3[]> Hulls, Vector3[] BaseHull) DecodeDecomposition(byte[] compressedBlock)
        {
            var decomposition = RequireMap(LlsdBinary.Read(Decompress(compressedBlock)));
            var minimum = new Vector3(-0.5f);
            var maximum = new Vector3(0.5f);
            if (decomposition.Entries.ContainsKey("Min")
                && TryReadVector3(decomposition, "Min", out var min)
                && TryReadVector3(decomposition, "Max", out var max))
            {
                minimum = min;
                maximum = max;
            }

            var range = maximum - minimum;
            var hulls = new List<Vector3[]>();
            var hullList = TryReadBinary(decomposition, "HullList");
            var positions = TryReadBinary(decomposition, "Positions");
            var cursor = 0;
            foreach (var countByte in hullList)
            {
                var count = countByte == 0 ? 256 : countByte;
                if ((cursor + count) * 6 > positions.Length)
                {
                    break;
                }

                var hull = new Vector3[count];
                for (var point = 0; point < count; point++)
                {
                    hull[point] = DequantizePoint(positions, (cursor + point) * 6, minimum, range);
                }

                cursor += count;
                hulls.Add(hull);
            }

            var bounding = TryReadBinary(decomposition, "BoundingVerts");
            var baseHull = new Vector3[bounding.Length / 6];
            for (var point = 0; point < baseHull.Length; point++)
            {
                baseHull[point] = DequantizePoint(bounding, point * 6, minimum, range);
            }

            return (hulls, baseHull);
        }

        /// <summary>The <c>physics_mesh</c> block: the same face format as a LOD block; only positions and triangles are kept.</summary>
        public static (Vector3[] Positions, uint[] Indices) DecodePhysicsMesh(byte[] compressedBlock)
        {
            var faces = RequireArray(LlsdBinary.Read(Decompress(compressedBlock)));
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var textureCoordinates = new List<Vector2>();
            var materialSlots = new List<int>();
            var indices = new List<uint>();
            var jointIndices = new List<byte>();
            var weights = new List<Vector4>();
            var slot = 0;
            foreach (var faceValue in faces.Items)
            {
                var currentSlot = slot++;
                if (faceValue is not LlsdXml.Map face || face.Entries.ContainsKey("NoGeometry"))
                {
                    continue;
                }

                WorldWorkBudget.Checkpoint();
                DecodeMeshFace(face, positions, normals, textureCoordinates, materialSlots, indices, jointIndices, weights, default, currentSlot);
                if (positions.Count > MaximumVertices)
                {
                    throw new FormatException("MeshVertexLimitExceeded");
                }
            }

            return (positions.ToArray(), indices.ToArray());
        }

        private static Vector3 DequantizePoint(ReadOnlySpan<byte> bytes, int offset, Vector3 minimum, Vector3 range)
        {
            return new Vector3(
                (BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2)) / 65535f * range.X) + minimum.X,
                (BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset + 2, 2)) / 65535f * range.Y) + minimum.Y,
                (BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset + 4, 2)) / 65535f * range.Z) + minimum.Z);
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

        /// <summary>
        /// Appends one face, following <c>LLVolume::unpackVolumeFacesInternal</c>'s per-face tolerance:
        /// an empty or malformed face is skipped (its material slot is still consumed), an incomplete
        /// trailing triangle and any triangle with an out-of-range index are dropped, and only a face above
        /// 65,535 vertices (the U16 index limit) rejects the whole mesh.
        /// </summary>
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
            int materialSlot,
            bool optimizeVertexCache = false)
        {
            var packedPositions = TryReadBinary(face, "Position");
            var packedIndices = TryReadBinary(face, "TriangleList");
            var indexCount = packedIndices.Length / 2;
            indexCount -= indexCount % 3;
            var vertexCount = packedPositions.Length / 6;
            if (indexCount < 3 || vertexCount == 0)
            {
                // "Empty face present" / "Zero vertices": the face is skipped.
                return;
            }

            if (vertexCount > 65535)
            {
                throw new FormatException("MeshFaceVertexLimitExceeded");
            }

            if (face.Entries.TryGetValue("PositionDomain", out var positionDomainValue) == false
                || positionDomainValue is not LlsdXml.Map positionDomain
                || TryReadVector3(positionDomain, "Min", out var positionMinimum) == false
                || TryReadVector3(positionDomain, "Max", out var positionMaximum) == false)
            {
                return;
            }

            var textureMinimum = Vector2.Zero;
            var textureMaximum = Vector2.One;
            if (face.Entries.TryGetValue("TexCoord0Domain", out var textureDomainValue) == true
                && textureDomainValue is LlsdXml.Map textureDomain
                && TryReadVector2(textureDomain, "Min", out var parsedTextureMinimum) == true
                && TryReadVector2(textureDomain, "Max", out var parsedTextureMaximum) == true)
            {
                textureMinimum = parsedTextureMinimum;
                textureMaximum = parsedTextureMaximum;
            }

            var packedNormals = TryReadBinary(face, "Normal");
            var packedTextureCoordinates = TryReadBinary(face, "TexCoord0");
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

            var firstIndex = indices.Count;
            for (var index = 0; index < indexCount; index += 3)
            {
                var a = BinaryPrimitives.ReadUInt16LittleEndian(packedIndices.Slice(index * 2, 2));
                var b = BinaryPrimitives.ReadUInt16LittleEndian(packedIndices.Slice(index * 2 + 2, 2));
                var c = BinaryPrimitives.ReadUInt16LittleEndian(packedIndices.Slice(index * 2 + 4, 2));
                if (a >= vertexCount || b >= vertexCount || c >= vertexCount)
                {
                    // A bad triangle is dropped; the rest of the face still draws.
                    continue;
                }

                indices.Add(firstVertex + a);
                indices.Add(firstVertex + b);
                indices.Add(firstVertex + c);
            }

            if (optimizeVertexCache == true && WorldVertexCacheOptimizer.Enabled == true)
            {
                OptimizeFaceVertexCache(indices, firstIndex, firstVertex, vertexCount);
            }
        }

        /// <summary>
        /// Reorders the face's triangles for the GPU vertex cache, the <c>LLVolumeFace::cacheOptimize</c> step of
        /// <c>LLVolume::unpackVolumeFacesInternal</c> (llvolume.cpp:2846). Render faces only: the physics mesh is
        /// never drawn.
        /// </summary>
        private static void OptimizeFaceVertexCache(List<uint> indices, int firstIndex, uint firstVertex, int vertexCount)
        {
            var count = indices.Count - firstIndex;
            if (count < 6)
            {
                return;
            }

            var face = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(indices).Slice(firstIndex, count);
            var rented = System.Buffers.ArrayPool<int>.Shared.Rent(count * 2);
            try
            {
                var local = rented.AsSpan(0, count);
                var ordered = rented.AsSpan(count, count);
                for (var index = 0; index < count; index++)
                {
                    local[index] = (int)(face[index] - firstVertex);
                }

                WorldVertexCacheOptimizer.Optimize(local, ordered, vertexCount);
                for (var index = 0; index < count; index++)
                {
                    face[index] = firstVertex + (uint)ordered[index];
                }
            }
            finally
            {
                System.Buffers.ArrayPool<int>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// Applies the mesh asset's sculpt flags as <c>unpackVolumeFacesInternal</c> does: mirror negates
        /// the whole position and normal (not only X), invert negates the normal. Each flag reverses the
        /// triangle winding, so the caller flips winding when exactly one is set.
        /// </summary>
        public static void ApplyMeshSculptFlags(byte sculptType, ref Vector3 position, ref Vector3 normal)
        {
            if ((sculptType & 0x80) != 0)
            {
                position = -position;
                normal = -normal;
            }

            if ((sculptType & 0x40) != 0)
            {
                normal = -normal;
            }
        }

        /// <summary>True when the mesh asset's flags reverse triangle winding (mirror XOR invert).</summary>
        public static bool MeshSculptFlagsReverseWinding(byte sculptType)
        {
            return ((sculptType & 0x80) != 0) != ((sculptType & 0x40) != 0);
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

                return DecodeSkin(payload.Slice(offset, size));
            }
            catch (Exception exception) when (exception is FormatException or InvalidDataException or ArgumentException or IOException)
            {
                return null;
            }
        }

        /// <summary>The skin block's joints and bind matrices; null when it is unreadable or incomplete.</summary>
        private static WorldMeshSkin? DecodeSkin(ReadOnlySpan<byte> compressedSkin)
        {
            try
            {
                LlsdXml.Map skin;
                var decoded = DecompressPooled(compressedSkin, out var decodedLength);
                try
                {
                    skin = RequireMap(LlsdBinary.Read(decoded.AsSpan(0, decodedLength)));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(decoded);
                }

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

        /// <summary>
        /// Inflates a block into an array rented from the shared pool (return it there); the first
        /// <paramref name="length"/> bytes are the data. A block of a detailed mesh inflates to several hundred
        /// kilobytes, and a stream grown by doubling plus its exact copy put two to three times that on the
        /// large-object heap for every decode.
        /// </summary>
        private static byte[] DecompressPooled(ReadOnlySpan<byte> compressed, out int length)
        {
            length = 0;
            var source = ArrayPool<byte>.Shared.Rent(Math.Max(1, compressed.Length));
            var buffer = ArrayPool<byte>.Shared.Rent(Math.Clamp(compressed.Length * 4, 16 * 1024, MaximumDecodedBytes));
            try
            {
                compressed.CopyTo(source);
                using var input = new MemoryStream(source, 0, compressed.Length, writable: false);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                while (true)
                {
                    if (length == buffer.Length)
                    {
                        var larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                        buffer.AsSpan(0, length).CopyTo(larger);
                        ArrayPool<byte>.Shared.Return(buffer);
                        buffer = larger;
                    }

                    var read = zlib.Read(buffer, length, buffer.Length - length);
                    if (read == 0)
                    {
                        break;
                    }

                    length += read;
                    if (length > MaximumDecodedBytes)
                    {
                        throw new FormatException("MeshBlockTooLarge");
                    }
                }

                var result = buffer;
                buffer = null!;
                return result;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(source);
                if (buffer is not null)
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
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
            // Nearly every mesh carries all its normals: then nothing is generated, they are only normalized.
            var missing = false;
            for (var index = 0; index < normals.Count; index++)
            {
                if (normals[index].LengthSquared() < 0.000001f)
                {
                    missing = true;
                    break;
                }
            }

            Vector3[]? rented = null;
            try
            {
                Span<Vector3> generated = default;
                if (missing == true)
                {
                    rented = ArrayPool<Vector3>.Shared.Rent(Math.Max(1, positions.Count));
                    generated = rented.AsSpan(0, positions.Count);
                    generated.Clear();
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
                }

                for (var index = 0; index < normals.Count; index++)
                {
                    var normal = normals[index].LengthSquared() >= 0.000001f ? normals[index] : generated[index];
                    normals[index] = normal.LengthSquared() >= 0.000001f ? Vector3.Normalize(normal) : Vector3.UnitZ;
                }
            }
            finally
            {
                if (rented is not null)
                {
                    ArrayPool<Vector3>.Shared.Return(rented);
                }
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

        private static ReadOnlySpan<byte> TryReadBinary(LlsdXml.Map map, string name)
        {
            return map.Entries.TryGetValue(name, out var value) == true
                && value is LlsdXml.Scalar<ReadOnlyMemory<byte>> binary
                ? binary.Data.Span
                : ReadOnlySpan<byte>.Empty;
        }

        private static bool TryReadVector3(LlsdXml.Map map, string name, out Vector3 vector)
        {
            vector = default;
            try
            {
                vector = ReadVector3(map, name);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static bool TryReadVector2(LlsdXml.Map map, string name, out Vector2 vector)
        {
            vector = default;
            try
            {
                vector = ReadVector2(map, name);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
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
