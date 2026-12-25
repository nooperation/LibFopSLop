using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LibFopSLop.Client.Blueprints
{
    /// <summary>One face's Blinn-Phong material.</summary>
    public sealed record BlueprintFaceMaterial(int Face, LegacyMaterial Material);

    /// <summary>One face's PBR material. Changes made on top of the material are not kept.</summary>
    public sealed record BlueprintFacePbr(int Face, Guid MaterialId);

    /// <summary>
    /// One prim. The first part of an object is its root: its position counts from the bottom centre of everything in the
    /// file, its rotation is the one in the region. Both are relative to the root for the others.
    /// </summary>
    public sealed record BlueprintPart
    {
        public string Name { get; init; } = "Object";
        public string Description { get; init; } = string.Empty;
        public Vector3 Position { get; init; }
        public Quaternion Rotation { get; init; } = Quaternion.Identity;
        public Vector3 Scale { get; init; } = new(0.5f);
        public ObjectMaterial Material { get; init; } = ObjectMaterial.Wood;
        public ObjectClickAction ClickAction { get; init; }
        public ObjectShapeParameters Shape { get; init; } = new();
        public ObjectSculpt? Sculpt { get; init; }
        public ObjectFlexible? Flexible { get; init; }
        public ObjectLight? Light { get; init; }
        public ObjectLightImage? LightImage { get; init; }
        public ObjectReflectionProbe? ReflectionProbe { get; init; }

        /// <summary>Every face of the prim, in order; without them the prim keeps the grid's plywood.</summary>
        public IReadOnlyList<ObjectSurfaceFace> Faces { get; init; } = [];
        public IReadOnlyList<BlueprintFaceMaterial> Materials { get; init; } = [];
        public IReadOnlyList<BlueprintFacePbr> PbrMaterials { get; init; } = [];

        /// <summary>Null when the grid did not say, or for the grid's own values.</summary>
        public ObjectPhysicsChange? Physics { get; init; }

        /// <summary>What the next owner may do, of copy, modify and transfer.</summary>
        public ObjectPermissionBits NextOwner { get; init; } = ObjectPermissionBits.Transfer;
    }

    /// <summary>A linkset, or a single prim.</summary>
    public sealed record BlueprintObject
    {
        public bool Phantom { get; init; }
        public IReadOnlyList<BlueprintPart> Parts { get; init; } = [];
    }

    public sealed class BlueprintException(string message, Exception? cause = null) : Exception(message, cause);

    /// <summary>
    /// Objects as this library writes them to a file: shape, place, surface and settings of each prim. It says nothing about
    /// who made them or where they stood, and holds no contents, pictures or sounds, only the ids of textures.
    /// </summary>
    public sealed record ObjectBlueprint
    {
        public const string FileFormat = "LibFopSLop objects";
        public const int CurrentVersion = 1;
        public const int LargestFile = 16 * 1024 * 1024;
        public const int MostObjects = 100;
        public const int MostParts = 1000;
        public const int MostPartsPerObject = 256;
        private const float SmallestSide = 0.01f;
        private const float LargestSide = 64;
        private const float Farthest = 256;

        private static readonly JsonSerializerOptions s_json = new()
        {
            WriteIndented = true,
            IgnoreReadOnlyProperties = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            MaxDepth = 16,
            Converters = { new VectorConverter(), new QuaternionConverter(), new JsonStringEnumConverter() },
        };

        public string Format { get; init; } = FileFormat;
        public int Version { get; init; } = CurrentVersion;
        public IReadOnlyList<BlueprintObject> Objects { get; init; } = [];

        [JsonIgnore]
        public int PartCount => Objects.Sum(static item => item.Parts.Count);

        /// <summary>The box around everything, from the point the positions count from.</summary>
        public UprightBox Bounds()
        {
            UprightBox? box = null;
            foreach (var item in Objects)
            {
                foreach (var part in item.Parts)
                {
                    var (position, rotation) = Place(item.Parts[0], part);
                    var around = UprightBox.Around(position, rotation, part.Scale);
                    box = box?.Union(around) ?? around;
                }
            }

            return box ?? default;
        }

        /// <summary>Where a part is and how it is turned, without its root.</summary>
        public static (Vector3 Position, Quaternion Rotation) Place(BlueprintPart root, BlueprintPart part)
        {
            return ReferenceEquals(root, part)
                ? (root.Position, root.Rotation)
                : (root.Position + Vector3.Transform(part.Position, root.Rotation), Quaternion.Normalize(root.Rotation * part.Rotation));
        }

        public string Write() => JsonSerializer.Serialize(this, s_json);

        /// <summary>Reads a file and refuses what cannot be built, before anything is built.</summary>
        public static ObjectBlueprint Read(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            ObjectBlueprint? blueprint;
            try
            {
                blueprint = JsonSerializer.Deserialize<ObjectBlueprint>(text, s_json);
            }
            catch (JsonException exception)
            {
                throw new BlueprintException("This is not a file with saved objects, or it is damaged.", exception);
            }

            if (blueprint is null || blueprint.Format != FileFormat)
            {
                throw new BlueprintException("This is not a file with saved objects.");
            }

            if (blueprint.Version > CurrentVersion)
            {
                throw new BlueprintException("A newer version wrote this file.");
            }

            blueprint.Check();
            return blueprint;
        }

        private void Check()
        {
            if (Objects is null || Objects.Any(static item => item?.Parts is null || item.Parts.Count == 0 || item.Parts.Any(static part => part is null)))
            {
                throw new BlueprintException("The file has an object without parts.");
            }

            if (Objects.Count is 0 or > MostObjects || PartCount > MostParts || Objects.Any(static item => item.Parts.Count > MostPartsPerObject))
            {
                throw new BlueprintException($"The file must have 1 to {MostObjects} objects of up to {MostPartsPerObject} parts, and no more than {MostParts} parts in all.");
            }

            foreach (var part in Objects.SelectMany(static item => item.Parts))
            {
                if (IsGood(part) == false)
                {
                    throw new BlueprintException($"The file has a part that cannot be built: {part.Name}");
                }
            }
        }

        private static bool IsGood(BlueprintPart part)
        {
            var turned = part.Rotation.LengthSquared();
            return part.Name is not null
                && part.Description is not null
                && part.Shape is not null
                && part.Faces is { Count: <= ObjectSurfaceCodec.MaximumFaceCount }
                && part.Faces.All(static face => face is not null && float.IsFinite(face.ScaleS) && float.IsFinite(face.ScaleT))
                && part.Materials?.All(row => row?.Material is not null && row.Face >= 0 && row.Face < part.Faces.Count) == true
                && part.PbrMaterials?.All(row => row is not null && row.MaterialId != Guid.Empty && row.Face >= 0 && row.Face < part.Faces.Count) == true
                && Enum.IsDefined(part.Material)
                && Enum.IsDefined(part.ClickAction)
                && (part.Sculpt is null || IsMesh(part.Sculpt.SculptType) == false)
                && turned is > 0.5f and < 1.5f
                && Vector3.Abs(part.Position) is { X: <= Farthest, Y: <= Farthest, Z: <= 4 * Farthest }
                && part.Scale is { X: >= SmallestSide and <= LargestSide, Y: >= SmallestSide and <= LargestSide, Z: >= SmallestSide and <= LargestSide };
        }

        /// <summary>LL_SCULPT_TYPE_MESH and LL_SCULPT_TYPE_GLTF: shapes only an upload can make.</summary>
        public static bool IsMesh(byte sculptType) => (sculptType & ObjectSculpt.TypeMask) >= 5;

        private sealed class VectorConverter : JsonConverter<Vector3>
        {
            public override Vector3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                return new Vector3(ReadNumbers(ref reader, 3));
            }

            public override void Write(Utf8JsonWriter writer, Vector3 value, JsonSerializerOptions options) => WriteNumbers(writer, [value.X, value.Y, value.Z]);
        }

        private sealed class QuaternionConverter : JsonConverter<Quaternion>
        {
            public override Quaternion Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                var numbers = ReadNumbers(ref reader, 4);
                return new Quaternion(numbers[0], numbers[1], numbers[2], numbers[3]);
            }

            public override void Write(Utf8JsonWriter writer, Quaternion value, JsonSerializerOptions options) => WriteNumbers(writer, [value.X, value.Y, value.Z, value.W]);
        }

        private static float[] ReadNumbers(ref Utf8JsonReader reader, int count)
        {
            var numbers = new float[count];
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                throw new JsonException();
            }

            for (var index = 0; index < count; index++)
            {
                if (reader.Read() == false || reader.TokenType != JsonTokenType.Number)
                {
                    throw new JsonException();
                }

                numbers[index] = reader.GetSingle();
            }

            if (reader.Read() == false || reader.TokenType != JsonTokenType.EndArray)
            {
                throw new JsonException();
            }

            return numbers;
        }

        private static void WriteNumbers(Utf8JsonWriter writer, ReadOnlySpan<float> numbers)
        {
            writer.WriteStartArray();
            foreach (var number in numbers)
            {
                writer.WriteNumberValue(number);
            }

            writer.WriteEndArray();
        }
    }
}
