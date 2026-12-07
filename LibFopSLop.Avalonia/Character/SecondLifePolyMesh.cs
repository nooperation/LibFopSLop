using System.Numerics;
using System.Text;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>A delta applied by one named morph target in a Linden Binary Mesh.</summary>
    public sealed class SecondLifeMorphTarget
    {
        internal SecondLifeMorphTarget(
            string name,
            int[] vertexIndexes,
            Vector3[] positionDeltas,
            Vector3[] normalDeltas,
            Vector3[] binormalDeltas,
            Vector2[] textureCoordinateDeltas)
        {
            Name = name;
            VertexIndexes = vertexIndexes;
            PositionDeltas = positionDeltas;
            NormalDeltas = normalDeltas;
            BinormalDeltas = binormalDeltas;
            TextureCoordinateDeltas = textureCoordinateDeltas;
        }

        public string Name { get; }

        public int[] VertexIndexes { get; }

        public Vector3[] PositionDeltas { get; }

        public Vector3[] NormalDeltas { get; }

        public Vector3[] BinormalDeltas { get; }

        public Vector2[] TextureCoordinateDeltas { get; }
    }

    /// <summary>
    /// Reader for the viewer's Linden Binary Mesh 1.0 (`.llm`) format. LOD meshes reference a base mesh for
    /// vertex data and replace only the triangle list.
    /// </summary>
    public sealed class SecondLifePolyMesh
    {
        private const string BinaryHeader = "Linden Binary Mesh 1.0";
        private const int HeaderSize = 24;
        private const int JointNameSize = 64;

        private SecondLifePolyMesh(
            string fileName,
            Vector3 position,
            Vector3 rotationDegrees,
            Vector3 scale,
            bool hasWeights,
            bool hasDetailTextureCoordinates,
            Vector3[] basePositions,
            Vector3[] baseNormals,
            Vector3[] baseBinormals,
            Vector2[] textureCoordinates,
            Vector2[] detailTextureCoordinates,
            float[] weights,
            uint[] indices,
            IReadOnlyList<string> jointNames,
            IReadOnlyDictionary<string, SecondLifeMorphTarget> morphs,
            SecondLifePolyMesh? reference)
        {
            FileName = fileName;
            Position = position;
            RotationDegrees = rotationDegrees;
            Scale = scale;
            HasWeights = hasWeights;
            HasDetailTextureCoordinates = hasDetailTextureCoordinates;
            BasePositions = basePositions;
            BaseNormals = baseNormals;
            BaseBinormals = baseBinormals;
            TextureCoordinates = textureCoordinates;
            DetailTextureCoordinates = detailTextureCoordinates;
            Weights = weights;
            Indices = indices;
            JointNames = jointNames;
            Morphs = morphs;
            Reference = reference;
        }

        public string FileName { get; }

        public Vector3 Position { get; }

        public Vector3 RotationDegrees { get; }

        public Vector3 Scale { get; }

        public bool HasWeights { get; }

        public bool HasDetailTextureCoordinates { get; }

        public Vector3[] BasePositions { get; }

        public Vector3[] BaseNormals { get; }

        public Vector3[] BaseBinormals { get; }

        public Vector2[] TextureCoordinates { get; }

        public Vector2[] DetailTextureCoordinates { get; }

        /// <summary>Per-vertex skin index with a fractional blend to the next palette entry, or empty without weights.</summary>
        public float[] Weights { get; }

        public uint[] Indices { get; }

        public IReadOnlyList<string> JointNames { get; }

        public IReadOnlyDictionary<string, SecondLifeMorphTarget> Morphs { get; }

        public SecondLifePolyMesh? Reference { get; }

        public int VertexCount => BasePositions.Length;

        public int TriangleCount => Indices.Length / 3;

        public static SecondLifePolyMesh Load(string fileName, byte[] data, SecondLifePolyMesh? reference = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            ArgumentNullException.ThrowIfNull(data);
            using var stream = new MemoryStream(data, writable: false);
            return Load(fileName, stream, reference);
        }

        public static SecondLifePolyMesh Load(string fileName, Stream stream, SecondLifePolyMesh? reference = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            ArgumentNullException.ThrowIfNull(stream);

            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            var header = reader.ReadBytes(HeaderSize);
            if (header.Length != HeaderSize)
            {
                throw new InvalidDataException($"The mesh '{fileName}' is shorter than its header.");
            }

            var headerText = Encoding.ASCII.GetString(header, 0, BinaryHeader.Length);
            if (string.Equals(headerText, BinaryHeader, StringComparison.Ordinal) == false)
            {
                throw new InvalidDataException($"The mesh '{fileName}' does not have a Linden Binary Mesh 1.0 header.");
            }

            var hasWeightsFlag = reader.ReadByte() > 0;
            var hasDetailTextureCoordinatesFlag = reader.ReadByte() > 0;
            var position = ReadVector3(reader);
            var rotationDegrees = ReadVector3(reader);
            _ = reader.ReadByte(); // Rotation order is forced to XYZ by the viewer.
            var scale = ReadVector3(reader);

            var isLod = reference is not null;
            var hasWeights = isLod == true ? reference!.HasWeights : hasWeightsFlag;
            var hasDetailTextureCoordinates = isLod == true ? reference!.HasDetailTextureCoordinates : hasDetailTextureCoordinatesFlag;

            Vector3[] basePositions;
            Vector3[] baseNormals;
            Vector3[] baseBinormals;
            Vector2[] textureCoordinates;
            Vector2[] detailTextureCoordinates;
            float[] weights;
            var declaredVertexCount = 0;

            if (isLod == true)
            {
                basePositions = reference!.BasePositions;
                baseNormals = reference.BaseNormals;
                baseBinormals = reference.BaseBinormals;
                textureCoordinates = reference.TextureCoordinates;
                detailTextureCoordinates = reference.DetailTextureCoordinates;
                weights = reference.Weights;
            }
            else
            {
                declaredVertexCount = reader.ReadUInt16();
                basePositions = new Vector3[declaredVertexCount];
                baseNormals = new Vector3[declaredVertexCount];
                baseBinormals = new Vector3[declaredVertexCount];
                for (var index = 0; index < declaredVertexCount; index++)
                {
                    basePositions[index] = ReadVector3(reader);
                }
                for (var index = 0; index < declaredVertexCount; index++)
                {
                    baseNormals[index] = ReadVector3(reader);
                }
                for (var index = 0; index < declaredVertexCount; index++)
                {
                    baseBinormals[index] = ReadVector3(reader);
                }

                textureCoordinates = new Vector2[declaredVertexCount];
                for (var index = 0; index < declaredVertexCount; index++)
                {
                    textureCoordinates[index] = ReadVector2(reader);
                }

                detailTextureCoordinates = [];
                if (hasDetailTextureCoordinates == true)
                {
                    detailTextureCoordinates = new Vector2[declaredVertexCount];
                    for (var index = 0; index < declaredVertexCount; index++)
                    {
                        detailTextureCoordinates[index] = ReadVector2(reader);
                    }
                }

                weights = [];
                if (hasWeights == true)
                {
                    weights = new float[declaredVertexCount];
                    for (var index = 0; index < declaredVertexCount; index++)
                    {
                        weights[index] = reader.ReadSingle();
                    }
                }
            }

            var faceCount = reader.ReadUInt16();
            var indices = new uint[checked(faceCount * 3)];
            for (var face = 0; face < faceCount; face++)
            {
                for (var corner = 0; corner < 3; corner++)
                {
                    indices[face * 3 + corner] = reader.ReadUInt16();
                }
            }

            if (isLod == true)
            {
                var referenceVertexCount = reference!.VertexCount;
                for (var index = 0; index < indices.Length; index++)
                {
                    if (indices[index] >= referenceVertexCount)
                    {
                        throw new InvalidDataException($"The LOD mesh '{fileName}' indexes vertex {indices[index]} outside its reference mesh.");
                    }
                }

                return new SecondLifePolyMesh(
                    fileName,
                    position,
                    rotationDegrees,
                    scale,
                    hasWeights,
                    hasDetailTextureCoordinates,
                    basePositions,
                    baseNormals,
                    baseBinormals,
                    textureCoordinates,
                    detailTextureCoordinates,
                    weights,
                    indices,
                    reference.JointNames,
                    new Dictionary<string, SecondLifeMorphTarget>(StringComparer.Ordinal),
                    reference);
            }

            for (var index = 0; index < indices.Length; index++)
            {
                if (indices[index] >= declaredVertexCount)
                {
                    throw new InvalidDataException($"The mesh '{fileName}' indexes vertex {indices[index]} outside its declared vertex count.");
                }
            }

            var jointNames = new List<string>();
            if (hasWeights == true)
            {
                var jointCount = reader.ReadUInt16();
                for (var joint = 0; joint < jointCount; joint++)
                {
                    var jointNameBytes = reader.ReadBytes(JointNameSize);
                    if (jointNameBytes.Length != JointNameSize)
                    {
                        throw new InvalidDataException($"The mesh '{fileName}' ended while reading joint names.");
                    }

                    jointNames.Add(ReadNullTerminatedString(jointNameBytes));
                }
            }
            else if (weights.Length > 0)
            {
                throw new InvalidDataException($"The mesh '{fileName}' declares per-vertex weights without a joint list.");
            }

            var morphs = new Dictionary<string, SecondLifeMorphTarget>(StringComparer.Ordinal);
            while (true)
            {
                if (TryReadMorphName(reader, out var morphName) == false)
                {
                    break;
                }

                if (string.Equals(morphName, "End Morphs", StringComparison.Ordinal) == true)
                {
                    break;
                }

                var morph = ReadMorphTarget(reader, morphName, declaredVertexCount, fileName);
                morphs.TryAdd(morphName, morph);
                AddPhysicsClones(morphs, morphName, morph);
            }

            SkipVertexRemaps(reader);

            return new SecondLifePolyMesh(
                fileName,
                position,
                rotationDegrees,
                scale,
                hasWeights,
                hasDetailTextureCoordinates,
                basePositions,
                baseNormals,
                baseBinormals,
                textureCoordinates,
                detailTextureCoordinates,
                weights,
                indices,
                jointNames.AsReadOnly(),
                morphs,
                reference: null);
        }

        /// <summary>
        /// Synthesizes the hidden physics morphs the viewer clones while loading a mesh (llpolymesh.cpp).
        /// Each physics proxy parameter is driven at runtime and the clone gives it a stable morph target.
        /// </summary>
        private static void AddPhysicsClones(
            Dictionary<string, SecondLifeMorphTarget> morphs,
            string sourceName,
            SecondLifeMorphTarget source)
        {
            switch (sourceName)
            {
                case "Breast_Female_Cleavage":
                    morphs.TryAdd(
                        "Breast_Physics_LeftRight_Driven",
                        CloneCleavage(source, "Breast_Physics_LeftRight_Driven", 0.75f));
                    morphs.TryAdd(
                        "Breast_Physics_InOut_Driven",
                        CloneDuplicate(source, "Breast_Physics_InOut_Driven"));
                    break;
                case "Breast_Gravity":
                    morphs.TryAdd(
                        "Breast_Physics_UpDown_Driven",
                        CloneDuplicate(source, "Breast_Physics_UpDown_Driven"));
                    break;
                case "Big_Belly_Torso":
                    morphs.TryAdd(
                        "Belly_Physics_Torso_UpDown_Driven",
                        CloneDirection(source, "Belly_Physics_Torso_UpDown_Driven", new Vector3(0, 0, 0.05f)));
                    break;
                case "Big_Belly_Legs":
                    morphs.TryAdd(
                        "Belly_Physics_Legs_UpDown_Driven",
                        CloneDirection(source, "Belly_Physics_Legs_UpDown_Driven", new Vector3(0, 0, 0.05f)));
                    break;
                case "skirt_belly":
                    morphs.TryAdd(
                        "Belly_Physics_Skirt_UpDown_Driven",
                        CloneDirection(source, "Belly_Physics_Skirt_UpDown_Driven", new Vector3(0, 0, 0.05f)));
                    break;
                case "Small_Butt":
                    morphs.TryAdd(
                        "Butt_Physics_UpDown_Driven",
                        CloneDirection(source, "Butt_Physics_UpDown_Driven", new Vector3(0, 0, 0.05f)));
                    morphs.TryAdd(
                        "Butt_Physics_LeftRight_Driven",
                        CloneDirection(source, "Butt_Physics_LeftRight_Driven", new Vector3(0, 0.03f, 0)));
                    break;
            }
        }

        private static SecondLifeMorphTarget CloneDuplicate(SecondLifeMorphTarget source, string name)
        {
            return new SecondLifeMorphTarget(
                name,
                source.VertexIndexes,
                source.PositionDeltas,
                source.NormalDeltas,
                source.BinormalDeltas,
                source.TextureCoordinateDeltas);
        }

        private static SecondLifeMorphTarget CloneDirection(SecondLifeMorphTarget source, string name, Vector3 direction)
        {
            var positions = new Vector3[source.PositionDeltas.Length];
            Array.Fill(positions, direction);
            return new SecondLifeMorphTarget(
                name,
                source.VertexIndexes,
                positions,
                new Vector3[source.NormalDeltas.Length],
                new Vector3[source.BinormalDeltas.Length],
                source.TextureCoordinateDeltas);
        }

        private static SecondLifeMorphTarget CloneCleavage(SecondLifeMorphTarget source, string name, float scale)
        {
            var positions = new Vector3[source.PositionDeltas.Length];
            var normals = new Vector3[source.NormalDeltas.Length];
            var binormals = new Vector3[source.BinormalDeltas.Length];
            var flipped = new Vector3(scale, -scale, scale);
            var normal = new Vector3(scale, scale, scale);
            for (var index = 0; index < positions.Length; index++)
            {
                var factor = source.PositionDeltas[index].Y < 0 ? flipped : normal;
                positions[index] = source.PositionDeltas[index] * factor;
                normals[index] = source.NormalDeltas[index] * factor;
                binormals[index] = source.BinormalDeltas[index] * factor;
            }

            return new SecondLifeMorphTarget(
                name,
                source.VertexIndexes,
                positions,
                normals,
                binormals,
                source.TextureCoordinateDeltas);
        }

        private static SecondLifeMorphTarget ReadMorphTarget(BinaryReader reader, string name, int vertexCount, string fileName)
        {
            var count = reader.ReadInt32();
            if (count < 0 || count > vertexCount)
            {
                throw new InvalidDataException($"The morph '{name}' in '{fileName}' has an invalid vertex count of {count}.");
            }

            var vertexIndexes = new int[count];
            var positions = new Vector3[count];
            var normals = new Vector3[count];
            var binormals = new Vector3[count];
            var textureCoordinates = new Vector2[count];
            for (var index = 0; index < count; index++)
            {
                var vertexIndex = reader.ReadUInt32();
                if (vertexIndex >= (uint)vertexCount)
                {
                    throw new InvalidDataException($"The morph '{name}' in '{fileName}' indexes vertex {vertexIndex} outside the mesh.");
                }

                vertexIndexes[index] = (int)vertexIndex;
                positions[index] = ReadVector3(reader);
                normals[index] = ReadVector3(reader);
                binormals[index] = ReadVector3(reader);
                textureCoordinates[index] = ReadVector2(reader);
            }

            return new SecondLifeMorphTarget(name, vertexIndexes, positions, normals, binormals, textureCoordinates);
        }

        private static bool TryReadMorphName(BinaryReader reader, out string name)
        {
            // A reader at EOF would return an empty array; a partial name is truncated data and also ends the section.
            var bytes = reader.ReadBytes(JointNameSize);
            if (bytes.Length != JointNameSize)
            {
                name = string.Empty;
                return false;
            }

            name = ReadNullTerminatedString(bytes);
            return name.Length > 0;
        }

        private static void SkipVertexRemaps(BinaryReader reader)
        {
            if (reader.BaseStream.Position + sizeof(int) > reader.BaseStream.Length)
            {
                return;
            }

            var remapCount = reader.ReadInt32();
            if (remapCount <= 0 || remapCount > 1024 * 1024)
            {
                return;
            }

            var remainingBytes = reader.BaseStream.Length - reader.BaseStream.Position;
            var availableRemaps = (int)Math.Min(remapCount, remainingBytes / (2 * sizeof(int)));
            for (var index = 0; index < availableRemaps; index++)
            {
                _ = reader.ReadInt32();
                _ = reader.ReadInt32();
            }
        }

        private static string ReadNullTerminatedString(byte[] bytes)
        {
            var length = Array.IndexOf(bytes, (byte)0);
            if (length < 0)
            {
                length = bytes.Length;
            }

            return Encoding.UTF8.GetString(bytes, 0, length);
        }

        private static Vector2 ReadVector2(BinaryReader reader)
        {
            return new Vector2(reader.ReadSingle(), reader.ReadSingle());
        }

        private static Vector3 ReadVector3(BinaryReader reader)
        {
            return new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        }
    }
}
