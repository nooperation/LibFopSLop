using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The objects of one region as <see cref="ObjectDiskCache"/> keeps them. In a file: magic, region, CacheID, the numbers of
    /// rows and overrides, these, and a CRC of it all. A row is a set of flags for the fields it has, and those fields as they
    /// are in memory.
    /// <para>
    /// A region of 25,000 objects has some 450 shapes, 9,000 texture entries and 6,000 sets of extra parameters. Each is written where
    /// it first occurs and named by its number after that; the objects of a file that is read share them in memory too.
    /// </para>
    /// </summary>
    internal sealed class ObjectCacheFile
    {
        // Goes up with any change to what follows; a file of another version is not read
        private static ReadOnlySpan<byte> Magic => "LFOBJ003"u8;

        private const int SmallestRowBytes = 30;

        // Only for the JSON files from before
        public int Version { get; set; }
        public ulong RegionHandle { get; set; }
        public Guid CacheId { get; set; }
        public List<Row> Objects { get; set; } = [];
        public List<Override>? MaterialOverrides { get; set; }

        internal sealed class Row
        {
            public uint LocalId { get; set; }
            public uint Crc { get; set; }

            /// <summary>Day number, or 0 in files from before it was recorded.</summary>
            public int Seen { get; set; }
            public WorldObjectSnapshot? Snapshot { get; set; }
        }

        internal sealed class Override
        {
            public uint LocalId { get; set; }
            public byte[]? Message { get; set; }
        }

        [Flags]
        private enum Has : uint
        {
            Position = 1 << 0,
            Rotation = 1 << 1,
            Scale = 1 << 2,
            Properties = 1 << 3,
            Material = 1 << 4,
            MaterialFlags = 1 << 5,
            Text = 1 << 6,
            MediaUrl = 1 << 7,
            Sound = 1 << 8,
            Pcode = 1 << 9,
            GenericData = 1 << 10,
            LinksetPrimCount = 1 << 11,
            TextColor = 1 << 12,
            Velocity = 1 << 13,
            Acceleration = 1 << 14,
            AngularVelocity = 1 << 15,
            ClickAction = 1 << 16,
            Kind = 1 << 17,
            AttachmentState = 1 << 18,
            Owner = 1 << 19,
            AttachmentItem = 1 << 20,
            NameValues = 1 << 21,
            ReadOnlyNameValues = 1 << 22,
            TextureEntry = 1 << 23,
            TextureAnimation = 1 << 24,
            Shape = 1 << 25,
            ExtraParams = 1 << 26,
            ParticleSystem = 1 << 27,
        }

        [Flags]
        private enum HasExtra : byte
        {
            Light = 1 << 0,
            Flexible = 1 << 1,
            Sculpt = 1 << 2,
            LightImage = 1 << 3,
            ExtendedMesh = 1 << 4,
            ReflectionProbe = 1 << 5,
            RenderMaterial = 1 << 6,
        }

        /// <summary>Writes the file's bytes to <paramref name="target"/>.</summary>
        public void Write(Stream target)
        {
            using var writer = new Writer();
            writer.Bytes(Magic);
            writer.Value(RegionHandle);
            writer.Value(CacheId);
            writer.Count(Objects.Count);
            writer.Count(MaterialOverrides?.Count ?? 0);
            using var part = new Writer();
            var shapes = new SharedParts();
            var textures = new SharedParts();
            var extras = new SharedParts();
            var owners = new SharedParts();
            foreach (var row in Objects)
            {
                WriteRow(writer, row, part, shapes, textures, extras, owners);
            }

            foreach (var entry in MaterialOverrides ?? [])
            {
                writer.Value(entry.LocalId);
                writer.Blob(entry.Message ?? []);
            }

            writer.Value(PackStore.Crc(writer.Written));
            target.Write(writer.Written);
        }

        /// <summary>The file with these bytes, or null when they are not a whole one of this version.</summary>
        public static ObjectCacheFile? Read(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < Magic.Length + sizeof(uint)
                || bytes.StartsWith(Magic) == false
                || BinaryPrimitives.ReadUInt32LittleEndian(bytes[^sizeof(uint)..]) != PackStore.Crc(bytes[..^sizeof(uint)]))
            {
                return null;
            }

            var reader = new Reader(bytes[Magic.Length..^sizeof(uint)]);
            var file = new ObjectCacheFile { RegionHandle = reader.Value<ulong>(), CacheId = reader.Value<Guid>() };
            var rows = reader.Count(SmallestRowBytes);
            var overrides = reader.Count(sizeof(uint) + 1);
            file.Objects.EnsureCapacity(rows);
            var shapes = new List<ObjectShapeParameters>();
            var textures = new List<byte[]>();
            var extras = new List<SimExtraParams>();
            var owners = new List<Guid>();
            for (var index = 0; index < rows; index++)
            {
                file.Objects.Add(ReadRow(ref reader, file.RegionHandle, shapes, textures, extras, owners));
            }

            for (var index = 0; index < overrides; index++)
            {
                (file.MaterialOverrides ??= new List<Override>(overrides)).Add(new Override { LocalId = reader.Value<uint>(), Message = reader.Blob() });
            }

            return file;
        }

        private static void WriteRow(
            Writer writer, Row row, Writer part, SharedParts shapes, SharedParts textures, SharedParts extras, SharedParts owners)
        {
            var item = row.Snapshot!;
            var hasSound = item.AttachedSoundId != Guid.Empty || item.AttachedSoundOwnerId != Guid.Empty
                || item.AttachedSoundGain != 0f || item.AttachedSoundFlags != 0 || item.AttachedSoundRadius != 0f;
            var has = (item.Position is null ? 0 : Has.Position)
                | (item.Rotation is null ? 0 : Has.Rotation)
                | (item.Scale is null ? 0 : Has.Scale)
                | (item.Properties is null ? 0 : Has.Properties)
                | (item.Material is null ? 0 : Has.Material)
                | (item.MaterialFlags is null ? 0 : Has.MaterialFlags)
                | (item.Text is null ? 0 : Has.Text)
                | (item.MediaUrl is null ? 0 : Has.MediaUrl)
                | (hasSound ? Has.Sound : 0)
                | (item.Pcode is null ? 0 : Has.Pcode)
                | (item.GenericData.IsEmpty ? 0 : Has.GenericData)
                | (item.LinksetPrimCount is null ? 0 : Has.LinksetPrimCount)
                | (item.TextColor is null ? 0 : Has.TextColor)
                | (item.Velocity is null ? 0 : Has.Velocity)
                | (item.Acceleration is null ? 0 : Has.Acceleration)
                | (item.AngularVelocity is null ? 0 : Has.AngularVelocity)
                | (item.ClickAction is null ? 0 : Has.ClickAction)
                | (item.Kind is null ? 0 : Has.Kind)
                | (item.AttachmentState is null ? 0 : Has.AttachmentState)
                | (item.OwnerId == Guid.Empty ? 0 : Has.Owner)
                | (item.AttachmentItemId == Guid.Empty ? 0 : Has.AttachmentItem)
                | (item.NameValues is null ? 0 : Has.NameValues)
                | (item.ReadOnlyNameValues is null ? 0 : Has.ReadOnlyNameValues)
                | (item.TextureEntry is null ? 0 : Has.TextureEntry)
                | (item.TextureAnimation is null ? 0 : Has.TextureAnimation)
                | (item.Shape is null ? 0 : Has.Shape)
                | (item.ExtraParams is null ? 0 : Has.ExtraParams)
                | (item.ParticleSystem is null ? 0 : Has.ParticleSystem);
            writer.Value(row.LocalId);
            writer.Value(row.Crc);
            writer.Count(row.Seen);
            writer.Value((uint)has);
            writer.Value(item.Id);
            writer.Count(unchecked((int)item.ParentLocalId));
            writer.Value((uint)item.Flags);
            writer.Optional(item.Position);
            writer.Optional(item.Rotation);
            writer.Optional(item.Scale);
            writer.Optional((byte?)item.Material);
            writer.Optional(item.MaterialFlags);
            writer.Optional(item.Pcode);
            writer.Optional(item.LinksetPrimCount);
            writer.Optional(item.Velocity);
            writer.Optional(item.Acceleration);
            writer.Optional(item.AngularVelocity);
            writer.Optional((byte?)item.ClickAction);
            writer.Optional((int?)item.Kind);
            writer.Optional(item.AttachmentState);
            if (hasSound)
            {
                writer.Value(item.AttachedSoundId);
                writer.Value(item.AttachedSoundOwnerId);
                writer.Value(item.AttachedSoundGain);
                writer.Value(item.AttachedSoundFlags);
                writer.Value(item.AttachedSoundRadius);
            }

            if ((has & Has.Owner) != 0)
            {
                part.Clear();
                part.Value(item.OwnerId);
                owners.Write(writer, part.Written);
            }

            if ((has & Has.AttachmentItem) != 0)
            {
                writer.Value(item.AttachmentItemId);
            }

            if (item.Text is { } text)
            {
                writer.Text(text);
            }

            if (item.MediaUrl is { } mediaUrl)
            {
                writer.Text(mediaUrl);
            }

            if ((has & Has.GenericData) != 0)
            {
                writer.Blob(item.GenericData.Span);
            }

            if (item.TextColor is { } textColor)
            {
                writer.Blob(textColor);
            }

            if (item.TextureAnimation is { } animation)
            {
                writer.Blob(animation);
            }

            if (item.NameValues is { } nameValues)
            {
                writer.Count(nameValues.Count);
                foreach (var (name, value) in nameValues)
                {
                    writer.Text(name);
                    writer.Text(value);
                }
            }

            if (item.ReadOnlyNameValues is { } readOnlyNames)
            {
                writer.Count(readOnlyNames.Count);
                foreach (var name in readOnlyNames)
                {
                    writer.Text(name);
                }
            }

            if (item.TextureEntry is { } textureEntry)
            {
                textures.Write(writer, textureEntry);
            }

            if (item.Shape is { } shape)
            {
                part.Clear();
                WriteShape(part, shape);
                shapes.Write(writer, part.Written);
            }

            if (item.ExtraParams is { } extra)
            {
                part.Clear();
                WriteExtraParams(part, extra);
                extras.Write(writer, part.Written);
            }

            if (item.ParticleSystem is { } particles)
            {
                WriteParticles(writer, particles);
            }

            if (item.Properties is { } properties)
            {
                WriteProperties(writer, properties);
            }
        }

        private static Row ReadRow(
            ref Reader reader, ulong regionHandle, List<ObjectShapeParameters> shapes, List<byte[]> textures, List<SimExtraParams> extras, List<Guid> owners)
        {
            var localId = reader.Value<uint>();
            var crc = reader.Value<uint>();
            var seen = reader.Count();
            var has = (Has)reader.Value<uint>();
            var id = reader.Value<Guid>();
            var parent = unchecked((uint)reader.Number());
            var flags = (ObjectFlags)reader.Value<uint>();
            var position = reader.Optional<Vector3>((has & Has.Position) != 0);
            var rotation = reader.Optional<Quaternion>((has & Has.Rotation) != 0);
            var scale = reader.Optional<Vector3>((has & Has.Scale) != 0);
            var material = reader.Optional<byte>((has & Has.Material) != 0);
            var materialFlags = reader.Optional<byte>((has & Has.MaterialFlags) != 0);
            var pcode = reader.Optional<byte>((has & Has.Pcode) != 0);
            var linksetPrimCount = reader.Optional<int>((has & Has.LinksetPrimCount) != 0);
            var velocity = reader.Optional<Vector3>((has & Has.Velocity) != 0);
            var acceleration = reader.Optional<Vector3>((has & Has.Acceleration) != 0);
            var angularVelocity = reader.Optional<Vector3>((has & Has.AngularVelocity) != 0);
            var clickAction = reader.Optional<byte>((has & Has.ClickAction) != 0);
            var kind = reader.Optional<int>((has & Has.Kind) != 0);
            var attachmentState = reader.Optional<byte>((has & Has.AttachmentState) != 0);
            var hasSound = (has & Has.Sound) != 0;
            // An initializer is evaluated in the order it is written, which is the order of the fields in the file
            var snapshot = new WorldObjectSnapshot(id, regionHandle, localId, parent, position, rotation, scale, flags, null)
            {
                Material = (ObjectMaterial?)material,
                MaterialFlags = materialFlags,
                Pcode = pcode,
                LinksetPrimCount = linksetPrimCount,
                Velocity = velocity,
                Acceleration = acceleration,
                AngularVelocity = angularVelocity,
                ClickAction = (ObjectClickAction?)clickAction,
                Kind = (PrimitiveKind?)kind,
                AttachmentState = attachmentState,
                AttachedSoundId = hasSound ? reader.Value<Guid>() : Guid.Empty,
                AttachedSoundOwnerId = hasSound ? reader.Value<Guid>() : Guid.Empty,
                AttachedSoundGain = hasSound ? reader.Value<float>() : 0f,
                AttachedSoundFlags = hasSound ? reader.Value<byte>() : (byte)0,
                AttachedSoundRadius = hasSound ? reader.Value<float>() : 0f,
                OwnerId = (has & Has.Owner) != 0 ? ReadShared(ref reader, owners, static (ref Reader part) => part.Value<Guid>()) : Guid.Empty,
                AttachmentItemId = (has & Has.AttachmentItem) != 0 ? reader.Value<Guid>() : Guid.Empty,
                Text = (has & Has.Text) != 0 ? reader.Text() : null,
                MediaUrl = (has & Has.MediaUrl) != 0 ? reader.Text() : null,
                GenericData = (has & Has.GenericData) != 0 ? reader.Blob() : default(ReadOnlyMemory<byte>),
                TextColor = (has & Has.TextColor) != 0 ? reader.Blob() : null,
                TextureAnimation = (has & Has.TextureAnimation) != 0 ? reader.Blob() : null,
                NameValues = (has & Has.NameValues) != 0 ? ReadNameValues(ref reader) : null,
                ReadOnlyNameValues = (has & Has.ReadOnlyNameValues) != 0 ? ReadNames(ref reader) : null,
                TextureEntry = (has & Has.TextureEntry) != 0 ? ReadShared(ref reader, textures, static (ref Reader part) => part.Rest()) : null,
                Shape = (has & Has.Shape) != 0 ? ReadShared(ref reader, shapes, ReadShape) : null,
                ExtraParams = (has & Has.ExtraParams) != 0 ? ReadShared(ref reader, extras, ReadExtraParams) : null,
                ParticleSystem = (has & Has.ParticleSystem) != 0 ? ReadParticles(ref reader) : null,
            };
            if ((has & Has.Properties) != 0)
            {
                snapshot = snapshot with { Properties = ReadProperties(ref reader) };
            }

            return new Row { LocalId = localId, Crc = crc, Seen = seen, Snapshot = snapshot };
        }

        private static Dictionary<string, string> ReadNameValues(ref Reader reader)
        {
            var count = reader.Count(2);
            var values = new Dictionary<string, string>(count);
            for (var index = 0; index < count; index++)
            {
                var name = reader.Text();
                values[name] = reader.Text();
            }

            return values;
        }

        private static string[] ReadNames(ref Reader reader)
        {
            var names = new string[reader.Count(1)];
            for (var index = 0; index < names.Length; index++)
            {
                names[index] = reader.Text();
            }

            return names;
        }

        private static void WriteShape(Writer writer, ObjectShapeParameters shape)
        {
            writer.Value(shape.PathCurve);
            writer.Value(shape.ProfileCurve);
            writer.Value(shape.PathBegin);
            writer.Value(shape.PathEnd);
            writer.Value(shape.PathScaleX);
            writer.Value(shape.PathScaleY);
            writer.Value(shape.PathShearX);
            writer.Value(shape.PathShearY);
            writer.Value(shape.PathTwist);
            writer.Value(shape.PathTwistBegin);
            writer.Value(shape.PathRadiusOffset);
            writer.Value(shape.PathTaperX);
            writer.Value(shape.PathTaperY);
            writer.Value(shape.PathRevolutions);
            writer.Value(shape.PathSkew);
            writer.Value(shape.ProfileBegin);
            writer.Value(shape.ProfileEnd);
            writer.Value(shape.ProfileHollow);
        }

        private static ObjectShapeParameters ReadShape(ref Reader reader)
        {
            return new ObjectShapeParameters
            {
                PathCurve = reader.Value<byte>(),
                ProfileCurve = reader.Value<byte>(),
                PathBegin = reader.Value<ushort>(),
                PathEnd = reader.Value<ushort>(),
                PathScaleX = reader.Value<byte>(),
                PathScaleY = reader.Value<byte>(),
                PathShearX = reader.Value<byte>(),
                PathShearY = reader.Value<byte>(),
                PathTwist = reader.Value<sbyte>(),
                PathTwistBegin = reader.Value<sbyte>(),
                PathRadiusOffset = reader.Value<sbyte>(),
                PathTaperX = reader.Value<sbyte>(),
                PathTaperY = reader.Value<sbyte>(),
                PathRevolutions = reader.Value<byte>(),
                PathSkew = reader.Value<sbyte>(),
                ProfileBegin = reader.Value<ushort>(),
                ProfileEnd = reader.Value<ushort>(),
                ProfileHollow = reader.Value<ushort>(),
            };
        }

        private static void WriteExtraParams(Writer writer, SimExtraParams extra)
        {
            writer.Value((byte)((extra.Light is null ? 0 : HasExtra.Light)
                | (extra.Flexible is null ? 0 : HasExtra.Flexible)
                | (extra.Sculpt is null ? 0 : HasExtra.Sculpt)
                | (extra.LightImage is null ? 0 : HasExtra.LightImage)
                | (extra.ExtendedMesh is null ? 0 : HasExtra.ExtendedMesh)
                | (extra.ReflectionProbe is null ? 0 : HasExtra.ReflectionProbe)
                | (extra.RenderMaterial is null ? 0 : HasExtra.RenderMaterial)));
            if (extra.Light is { } light)
            {
                writer.Value(light.Red);
                writer.Value(light.Green);
                writer.Value(light.Blue);
                writer.Value(light.Alpha);
                writer.Value(light.Radius);
                writer.Value(light.Cutoff);
                writer.Value(light.Falloff);
            }

            if (extra.Flexible is { } flexible)
            {
                writer.Value(flexible.SimulateLod);
                writer.Value(flexible.Tension);
                writer.Value(flexible.AirFriction);
                writer.Value(flexible.Gravity);
                writer.Value(flexible.WindSensitivity);
                writer.Value(flexible.UserForce);
            }

            if (extra.Sculpt is { } sculpt)
            {
                writer.Value(sculpt.TextureId);
                writer.Value(sculpt.SculptType);
            }

            if (extra.LightImage is { } lightImage)
            {
                writer.Value(lightImage.TextureId);
                writer.Value(lightImage.Direction);
            }

            if (extra.ExtendedMesh is { } extendedMesh)
            {
                writer.Value(extendedMesh.Flags);
            }

            if (extra.ReflectionProbe is { } probe)
            {
                writer.Value(probe.Ambiance);
                writer.Value(probe.ClipDistance);
                writer.Value(probe.Flags);
            }

            if (extra.RenderMaterial is { } renderMaterial)
            {
                writer.Count(renderMaterial.Entries.Count);
                foreach (var entry in renderMaterial.Entries)
                {
                    writer.Value(entry.Face);
                    writer.Value(entry.MaterialId);
                }
            }
        }

        private static SimExtraParams ReadExtraParams(ref Reader reader)
        {
            var has = (HasExtra)reader.Value<byte>();
            return new SimExtraParams
            {
                Light = (has & HasExtra.Light) != 0
                    ? new SimLightParams(
                        reader.Value<byte>(), reader.Value<byte>(), reader.Value<byte>(), reader.Value<byte>(),
                        reader.Value<float>(), reader.Value<float>(), reader.Value<float>())
                    : null,
                Flexible = (has & HasExtra.Flexible) != 0
                    ? new SimFlexibleParams(
                        reader.Value<int>(), reader.Value<float>(), reader.Value<float>(), reader.Value<float>(), reader.Value<float>(), reader.Value<Vector3>())
                    : null,
                Sculpt = (has & HasExtra.Sculpt) != 0 ? new SimSculptParams(reader.Value<Guid>(), reader.Value<byte>()) : null,
                LightImage = (has & HasExtra.LightImage) != 0 ? new SimLightImageParams(reader.Value<Guid>(), reader.Value<Vector3>()) : null,
                ExtendedMesh = (has & HasExtra.ExtendedMesh) != 0 ? new SimExtendedMeshParams(reader.Value<uint>()) : null,
                ReflectionProbe = (has & HasExtra.ReflectionProbe) != 0
                    ? new SimReflectionProbeParams(reader.Value<float>(), reader.Value<float>(), reader.Value<byte>())
                    : null,
                RenderMaterial = (has & HasExtra.RenderMaterial) != 0 ? new SimRenderMaterialParams(ReadRenderMaterials(ref reader)) : null,
            };
        }

        private static SimRenderMaterialEntry[] ReadRenderMaterials(ref Reader reader)
        {
            var entries = new SimRenderMaterialEntry[reader.Count(17)];
            for (var index = 0; index < entries.Length; index++)
            {
                entries[index] = new SimRenderMaterialEntry(reader.Value<byte>(), reader.Value<Guid>());
            }

            return entries;
        }

        private static void WriteParticles(Writer writer, SimParticleSystem system)
        {
            writer.Value(system.Crc);
            writer.Value(system.SourceFlags);
            writer.Value(system.Pattern);
            writer.Value(system.MaxAge);
            writer.Value(system.StartAge);
            writer.Value(system.InnerAngle);
            writer.Value(system.OuterAngle);
            writer.Value(system.BurstRate);
            writer.Value(system.BurstRadius);
            writer.Value(system.BurstSpeedMinimum);
            writer.Value(system.BurstSpeedMaximum);
            writer.Value(system.BurstPartCount);
            writer.Value(system.AngularVelocity);
            writer.Value(system.Acceleration);
            writer.Value(system.TextureId);
            writer.Value(system.TargetId);
            var particle = system.Particle;
            writer.Value(particle.Flags);
            writer.Value(particle.MaxAge);
            writer.Value(particle.StartColor);
            writer.Value(particle.EndColor);
            writer.Value(particle.StartScale);
            writer.Value(particle.EndScale);
            writer.Value(particle.StartGlow);
            writer.Value(particle.EndGlow);
            writer.Value(particle.BlendSource);
            writer.Value(particle.BlendDest);
        }

        private static SimParticleSystem ReadParticles(ref Reader reader)
        {
            return new SimParticleSystem
            {
                Crc = reader.Value<uint>(),
                SourceFlags = reader.Value<uint>(),
                Pattern = reader.Value<byte>(),
                MaxAge = reader.Value<float>(),
                StartAge = reader.Value<float>(),
                InnerAngle = reader.Value<float>(),
                OuterAngle = reader.Value<float>(),
                BurstRate = reader.Value<float>(),
                BurstRadius = reader.Value<float>(),
                BurstSpeedMinimum = reader.Value<float>(),
                BurstSpeedMaximum = reader.Value<float>(),
                BurstPartCount = reader.Value<byte>(),
                AngularVelocity = reader.Value<Vector3>(),
                Acceleration = reader.Value<Vector3>(),
                TextureId = reader.Value<Guid>(),
                TargetId = reader.Value<Guid>(),
                Particle = new SimParticleData
                {
                    Flags = reader.Value<uint>(),
                    MaxAge = reader.Value<float>(),
                    StartColor = reader.Value<Vector4>(),
                    EndColor = reader.Value<Vector4>(),
                    StartScale = reader.Value<Vector2>(),
                    EndScale = reader.Value<Vector2>(),
                    StartGlow = reader.Value<float>(),
                    EndGlow = reader.Value<float>(),
                    BlendSource = reader.Value<byte>(),
                    BlendDest = reader.Value<byte>(),
                },
            };
        }

        private static void WriteProperties(Writer writer, ObjectProperties item)
        {
            writer.Value(item.Id);
            writer.Value(item.CreatorId);
            writer.Value(item.OwnerId);
            writer.Value(item.GroupId);
            writer.Value(item.CreationDate);
            writer.Value(item.BaseMask);
            writer.Value(item.OwnerMask);
            writer.Value(item.GroupMask);
            writer.Value(item.EveryoneMask);
            writer.Value(item.NextOwnerMask);
            writer.Value(item.SaleType);
            writer.Value(item.SalePrice);
            writer.Value(item.Category);
            writer.Value(item.InventorySerial);
            writer.Value(item.ItemId);
            writer.Value(item.FolderId);
            writer.Value(item.FromTaskId);
            writer.Value(item.LastOwnerId);
            writer.Text(item.Name);
            writer.Text(item.Description);
            writer.Text(item.TouchName);
            writer.Text(item.SitName);
            writer.Value(item.OwnershipCost);
            writer.Value(item.AggregatePermissions);
            writer.Value(item.AggregateTexturePermissions);
            writer.Value(item.AggregateOwnerTexturePermissions);
            writer.Count(item.TextureIds.Count);
            foreach (var texture in item.TextureIds)
            {
                writer.Value(texture);
            }
        }

        private static ObjectProperties ReadProperties(ref Reader reader)
        {
            var properties = new ObjectProperties(
                reader.Value<Guid>(), reader.Value<Guid>(), reader.Value<Guid>(), reader.Value<Guid>(), reader.Value<ulong>(),
                reader.Value<uint>(), reader.Value<uint>(), reader.Value<uint>(), reader.Value<uint>(), reader.Value<uint>(),
                reader.Value<byte>(), reader.Value<int>(), reader.Value<uint>(), reader.Value<short>(),
                reader.Value<Guid>(), reader.Value<Guid>(), reader.Value<Guid>(), reader.Value<Guid>(),
                reader.Text(), reader.Text(), reader.Text(), reader.Text())
            {
                OwnershipCost = reader.Value<int>(),
                AggregatePermissions = reader.Value<byte>(),
                AggregateTexturePermissions = reader.Value<byte>(),
                AggregateOwnerTexturePermissions = reader.Value<byte>(),
            };
            var textures = new Guid[reader.Count(16)];
            for (var index = 0; index < textures.Length; index++)
            {
                textures[index] = reader.Value<Guid>();
            }

            return properties with { TextureIds = textures };
        }

        private delegate T PartReader<T>(ref Reader reader);

        private static T ReadShared<T>(ref Reader reader, List<T> known, PartReader<T> read)
        {
            var number = reader.Count();
            if (number > known.Count)
            {
                throw new InvalidDataException("A cached object names a part that has not occurred yet.");
            }

            if (number == known.Count)
            {
                var part = new Reader(reader.BlobSpan());
                known.Add(read(ref part));
            }

            return known[number];
        }

        /// <summary>Gives equal parts one number; a new one is written after its number.</summary>
        private sealed class SharedParts : IEqualityComparer<byte[]>, IAlternateEqualityComparer<ReadOnlySpan<byte>, byte[]>
        {
            private readonly Dictionary<byte[], int> _numbers;
            private readonly Dictionary<byte[], int>.AlternateLookup<ReadOnlySpan<byte>> _bySpan;

            public SharedParts()
            {
                _numbers = new Dictionary<byte[], int>(this);
                _bySpan = _numbers.GetAlternateLookup<ReadOnlySpan<byte>>();
            }

            public void Write(Writer writer, ReadOnlySpan<byte> part)
            {
                if (_bySpan.TryGetValue(part, out var number))
                {
                    writer.Count(number);
                    return;
                }

                writer.Count(_numbers.Count);
                writer.Blob(part);
                _bySpan[part] = _numbers.Count;
            }

            public bool Equals(byte[]? left, byte[]? right) => left.AsSpan().SequenceEqual(right);

            public int GetHashCode(byte[] part) => GetHashCode(part.AsSpan());

            public bool Equals(ReadOnlySpan<byte> alternate, byte[] other) => alternate.SequenceEqual(other);

            public int GetHashCode(ReadOnlySpan<byte> alternate)
            {
                var hash = new HashCode();
                hash.AddBytes(alternate);
                return hash.ToHashCode();
            }

            public byte[] Create(ReadOnlySpan<byte> alternate) => alternate.ToArray();
        }

        /// <summary>Little-endian on every machine .NET runs the viewer on, so values are copied as they are.</summary>
        private sealed class Writer : IDisposable
        {
            private byte[] _buffer = ArrayPool<byte>.Shared.Rent(4096);
            private int _length;

            public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, _length);

            public void Clear() => _length = 0;

            public void Value<T>(T value) where T : unmanaged
            {
                MemoryMarshal.Write(Next(System.Runtime.CompilerServices.Unsafe.SizeOf<T>()), in value);
            }

            public void Optional<T>(T? value) where T : unmanaged
            {
                if (value is { } known)
                {
                    Value(known);
                }
            }

            /// <summary>Seven bits a byte: small numbers are short.</summary>
            public void Count(int value)
            {
                var rest = unchecked((uint)value);
                while (rest >= 0x80)
                {
                    Value((byte)(rest | 0x80));
                    rest >>= 7;
                }

                Value((byte)rest);
            }

            public void Bytes(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Next(bytes.Length));

            public void Blob(ReadOnlySpan<byte> bytes)
            {
                Count(bytes.Length);
                Bytes(bytes);
            }

            public void Text(string text)
            {
                var length = Encoding.UTF8.GetByteCount(text);
                Count(length);
                Encoding.UTF8.GetBytes(text, Next(length));
            }

            private Span<byte> Next(int length)
            {
                var end = checked(_length + length);
                if (end > _buffer.Length)
                {
                    var larger = ArrayPool<byte>.Shared.Rent(Math.Max(end, _buffer.Length * 2));
                    Written.CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(_buffer);
                    _buffer = larger;
                }

                var next = _buffer.AsSpan(_length, length);
                _length = end;
                return next;
            }

            public void Dispose()
            {
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = [];
                _length = 0;
            }
        }

        private ref struct Reader(ReadOnlySpan<byte> bytes)
        {
            private ReadOnlySpan<byte> _bytes = bytes;

            public T Value<T>() where T : unmanaged => MemoryMarshal.Read<T>(Next(System.Runtime.CompilerServices.Unsafe.SizeOf<T>()));

            public T? Optional<T>(bool isThere) where T : unmanaged => isThere ? Value<T>() : null;

            public int Number()
            {
                var value = 0u;
                for (var shift = 0; shift < 35; shift += 7)
                {
                    var next = Value<byte>();
                    value |= (uint)(next & 0x7F) << shift;
                    if (next < 0x80)
                    {
                        return unchecked((int)value);
                    }
                }

                throw new InvalidDataException("A number in an object cache file is too long.");
            }

            /// <summary>A number of things that take at least so many bytes each; more than fit are a damaged file.</summary>
            public int Count(int smallest = 0)
            {
                var count = Number();
                if (count < 0 || (long)count * smallest > _bytes.Length)
                {
                    throw new InvalidDataException("An object cache file is shorter than it says.");
                }

                return count;
            }

            public ReadOnlySpan<byte> BlobSpan() => Next(Count(1));

            public byte[] Blob() => BlobSpan().ToArray();

            public string Text() => Encoding.UTF8.GetString(BlobSpan());

            public byte[] Rest() => Next(_bytes.Length).ToArray();

            private ReadOnlySpan<byte> Next(int length)
            {
                if (length > _bytes.Length)
                {
                    throw new InvalidDataException("An object cache file ends too early.");
                }

                var next = _bytes[..length];
                _bytes = _bytes[length..];
                return next;
            }
        }
    }
}
