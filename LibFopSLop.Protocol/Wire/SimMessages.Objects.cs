using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    internal sealed record SimPrimitiveShape
    {
        public byte PathCurve { get; init; } = 0x10;
        public byte ProfileCurve { get; init; } = 1;
        public ushort PathBegin { get; init; }
        public ushort PathEnd { get; init; }
        public byte PathScaleX { get; init; } = 100;
        public byte PathScaleY { get; init; } = 100;
        public byte PathShearX { get; init; }
        public byte PathShearY { get; init; }
        public sbyte PathTwist { get; init; }
        public sbyte PathTwistBegin { get; init; }
        public sbyte PathRadiusOffset { get; init; }
        public sbyte PathTaperX { get; init; }
        public sbyte PathTaperY { get; init; }
        public byte PathRevolutions { get; init; }
        public sbyte PathSkew { get; init; }
        public ushort ProfileBegin { get; init; }
        public ushort ProfileEnd { get; init; }
        public ushort ProfileHollow { get; init; }
    }

    /// <summary>One ObjectImage row: a local id, the object's media URL and a packed texture entry.</summary>
    internal sealed record SimObjectImage(uint LocalId, string MediaUrl, byte[] TextureEntry);

    internal sealed record SimObjectProperties(
        Guid Id,
        Guid CreatorId,
        Guid OwnerId,
        Guid GroupId,
        ulong CreationDate,
        uint BaseMask,
        uint OwnerMask,
        uint GroupMask,
        uint EveryoneMask,
        uint NextOwnerMask,
        byte SaleType,
        int SalePrice,
        uint Category,
        short InventorySerial,
        Guid ItemId,
        Guid FolderId,
        Guid FromTaskId,
        Guid LastOwnerId,
        string Name,
        string Description,
        string TouchName,
        string SitName)
    {
        public int OwnershipCost { get; init; }
        public byte AggregatePermissions { get; init; }
        public byte AggregateTexturePermissions { get; init; }
        public byte AggregateOwnerTexturePermissions { get; init; }
        public IReadOnlyList<Guid> TextureIds { get; init; } = Array.Empty<Guid>();
    }

    public static partial class SimMessages
    {
        internal static byte[] AddObject(
            Guid agent,
            Guid session,
            Guid group,
            Vector3 rayStart,
            Vector3 rayEnd,
            bool bypassRaycast,
            Vector3 scale,
            Quaternion rotation,
            byte material,
            SimPrimitiveShape shape,
            Guid rayTargetId)
        {
            const byte VolumePCode = 9;
            const uint CreateSelected = 1u << 1;
            const byte RayEndIsIntersection = 0;
            const byte DefaultState = 0;
            const int ObjectAddFieldsSize = 96;
            var body = AgentBody(agent, session, GuidSize + ObjectAddFieldsSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            writer.UInt8(VolumePCode);
            writer.UInt8(material);
            writer.UInt32(CreateSelected);
            WritePrimitiveShape(ref writer, shape);
            writer.Bool(bypassRaycast);
            writer.Vector(rayStart);
            writer.Vector(rayEnd);
            writer.Guid(rayTargetId);
            writer.UInt8(RayEndIsIntersection);
            writer.Vector(scale);
            writer.Quaternion(rotation);
            writer.UInt8(DefaultState);
            return body;
        }

        internal static byte[] ObjectIds(Guid agent, Guid session, IReadOnlyList<uint> localIds, bool delete = false, bool force = false)
        {
            var forceFieldSize = delete ? sizeof(byte) : 0;
            var body = AgentBody(agent, session, forceFieldSize + BlockCountSize + sizeof(uint) * localIds.Count);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            if (delete == true)
            {
                writer.Bool(force);
            }

            writer.BlockCount(checked((byte)localIds.Count));
            foreach (var localId in localIds)
            {
                writer.UInt32(localId);
            }

            return body;
        }

        internal static byte[] ObjectText(Guid agent, Guid session, uint localId, string text)
        {
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) + sizeof(byte) + StringPayloadSize(text, terminateEmpty: true));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1);
            writer.UInt32(localId);
            writer.String8(text, terminateEmpty: true);
            return body;
        }

        internal static byte[] ObjectPermissions(Guid agent, Guid session, uint localId, byte field, bool set, uint mask, bool overridePermissions = false)
        {
            return ObjectPermissions(agent, session, [(localId, field, set, mask)], overridePermissions);
        }

        /// <summary>
        /// ObjectPermissions packs one row per selected root. HeaderData.Override is the viewer's god bit and its
        /// PERM_BASE/PERM_OWNER paths use it (llviewermenu.cpp:4889-4916).
        /// </summary>
        internal static byte[] ObjectPermissions(Guid agent, Guid session, IReadOnlyList<(uint LocalId, byte Field, bool Set, uint Mask)> rows, bool overridePermissions = false)
        {
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(rows), "ObjectPermissions requires 1-255 rows.");
            }

            var body = AgentBody(agent, session, sizeof(byte) + BlockCountSize + rows.Count * (sizeof(uint) + 2 * sizeof(byte) + sizeof(uint)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(overridePermissions);
            writer.BlockCount(checked((byte)rows.Count));
            foreach (var row in rows)
            {
                writer.UInt32(row.LocalId);
                writer.UInt8(row.Field);
                writer.Bool(row.Set);
                writer.UInt32(row.Mask);
            }

            return body;
        }

        internal static byte[] ObjectShape(Guid agent, Guid session, uint localId, SimPrimitiveShape shape)
        {
            const int PrimitiveShapeSize = 23;
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) + PrimitiveShapeSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1);
            writer.UInt32(localId);
            WritePrimitiveShape(ref writer, shape);
            return body;
        }

        /// <summary>The 23 wire bytes for one primitive shape, used by tests and by ObjectAdd/ObjectShape.</summary>
        internal static byte[] PrimitiveShapeBytes(SimPrimitiveShape shape)
        {
            var bytes = new byte[23];
            var writer = new FieldWriter(bytes);
            WritePrimitiveShape(ref writer, shape);
            return bytes;
        }

        internal static bool TryReadPrimitiveShape(ReadOnlySpan<byte> bytes, bool packed, out SimPrimitiveShape? shape)
        {
            shape = null;
            var fields = new FieldReader(bytes);
            var profileCurve = (byte)0;
            if (fields.TryUInt8(out var pathCurve) == false
                || (packed == false && fields.TryUInt8(out profileCurve) == false)
                || fields.TryUInt16(out var pathBegin) == false
                || fields.TryUInt16(out var pathEnd) == false
                || fields.TryUInt8(out var pathScaleX) == false
                || fields.TryUInt8(out var pathScaleY) == false
                || fields.TryUInt8(out var pathShearX) == false
                || fields.TryUInt8(out var pathShearY) == false
                || fields.TryInt8(out var pathTwist) == false
                || fields.TryInt8(out var pathTwistBegin) == false
                || fields.TryInt8(out var pathRadiusOffset) == false
                || fields.TryInt8(out var pathTaperX) == false
                || fields.TryInt8(out var pathTaperY) == false
                || fields.TryUInt8(out var pathRevolutions) == false
                || fields.TryInt8(out var pathSkew) == false
                || (packed == true && fields.TryUInt8(out profileCurve) == false)
                || fields.TryUInt16(out var profileBegin) == false
                || fields.TryUInt16(out var profileEnd) == false
                || fields.TryUInt16(out var profileHollow) == false
                || fields.Remaining != 0)
            {
                return false;
            }

            shape = new SimPrimitiveShape
            {
                PathCurve = pathCurve,
                ProfileCurve = profileCurve,
                PathBegin = pathBegin,
                PathEnd = pathEnd,
                PathScaleX = pathScaleX,
                PathScaleY = pathScaleY,
                PathShearX = pathShearX,
                PathShearY = pathShearY,
                PathTwist = pathTwist,
                PathTwistBegin = pathTwistBegin,
                PathRadiusOffset = pathRadiusOffset,
                PathTaperX = pathTaperX,
                PathTaperY = pathTaperY,
                PathRevolutions = pathRevolutions,
                PathSkew = pathSkew,
                ProfileBegin = profileBegin,
                ProfileEnd = profileEnd,
                ProfileHollow = profileHollow,
            };
            return true;
        }

        internal static byte[] ObjectMaterial(Guid agent, Guid session, uint localId, byte material)
        {
            return ObjectByteProperty(agent, session, localId, material);
        }

        internal static byte[] ObjectClickAction(Guid agent, Guid session, uint localId, byte action)
        {
            return ObjectClickAction(agent, session, [(localId, action)]);
        }

        /// <summary>ObjectClickAction packs one row per selected node, including linked children (llselectmgr.cpp:2968-2988).</summary>
        internal static byte[] ObjectClickAction(Guid agent, Guid session, IReadOnlyList<(uint LocalId, byte Action)> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(rows), "ObjectClickAction requires 1-255 rows.");
            }

            var body = AgentBody(agent, session, BlockCountSize + rows.Count * (sizeof(uint) + sizeof(byte)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(checked((byte)rows.Count));
            foreach (var row in rows)
            {
                writer.UInt32(row.LocalId);
                writer.UInt8(row.Action);
            }

            return body;
        }

        private static byte[] ObjectByteProperty(Guid agent, Guid session, uint localId, byte value)
        {
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1);
            writer.UInt32(localId);
            writer.UInt8(value);
            return body;
        }

        internal static byte[] ObjectPhysics(
            Guid agent,
            Guid session,
            uint localId,
            bool physics,
            bool temporary,
            bool phantom,
            byte shapeType,
            float density,
            float friction,
            float restitution,
            float gravityMultiplier)
        {
            const byte ExtraPhysicsBlockCount = 1;
            const bool ObsoleteCastsShadows = false;
            var body = AgentBody(agent, session, sizeof(uint) + 4 * sizeof(byte) + BlockCountSize + sizeof(byte) + 4 * sizeof(float));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(localId);
            writer.Bool(physics);
            writer.Bool(temporary);
            writer.Bool(phantom);
            writer.Bool(ObsoleteCastsShadows);
            writer.BlockCount(ExtraPhysicsBlockCount);
            writer.UInt8(shapeType);
            writer.Float32(density);
            writer.Float32(friction);
            writer.Float32(restitution);
            writer.Float32(gravityMultiplier);
            return body;
        }

        internal static byte[] ObjectBehavior(Guid agent, Guid session, uint localId, bool physics, bool temporary, bool phantom)
        {
            const byte ExtraPhysicsBlockCount = 0;
            const bool ObsoleteCastsShadows = false;
            var body = AgentBody(agent, session, sizeof(uint) + 4 * sizeof(byte) + BlockCountSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(localId);
            writer.Bool(physics);
            writer.Bool(temporary);
            writer.Bool(phantom);
            writer.Bool(ObsoleteCastsShadows);
            writer.BlockCount(ExtraPhysicsBlockCount);
            return body;
        }

        internal static byte[] RequestObject(Guid agent, Guid session, uint localId)
        {
            const byte FullCacheMiss = 0;
            var body = AgentBody(agent, session, BlockCountSize + sizeof(byte) + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1);
            writer.UInt8(FullCacheMiss);
            writer.UInt32(localId);
            return body;
        }

        internal static byte[] ObjectDuplicate(Guid agent, Guid session, Guid groupId, Vector3 offset, uint flags, ReadOnlySpan<uint> localIds)
        {
            const int GroupAndOffsetSize = GuidSize + 3 * sizeof(float) + sizeof(uint);
            var body = AgentBody(agent, session, GroupAndOffsetSize + BlockCountSize + localIds.Length * sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId); // AgentData.GroupID, the viewer's active group
            writer.Vector(offset); // SharedData.Offset
            writer.UInt32(flags); // SharedData.DuplicateFlags
            writer.BlockCount(checked((byte)localIds.Length));
            foreach (var localId in localIds)
            {
                writer.UInt32(localId);
            }

            return body;
        }

        internal static byte[] ObjectDuplicateOnRay(Guid agent, Guid session, Guid groupId, Vector3 rayStart, Vector3 rayEnd,
            bool bypassRaycast, bool rayEndIsIntersection, bool copyCenters, bool copyRotates, Guid rayTargetId, uint flags,
            ReadOnlySpan<uint> localIds)
        {
            const int AgentDataSizeWithRay = GuidSize + 2 * 3 * sizeof(float) + 4 * sizeof(byte) + GuidSize + sizeof(uint);
            var body = AgentBody(agent, session, AgentDataSizeWithRay + BlockCountSize + localIds.Length * sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId);
            writer.Vector(rayStart);
            writer.Vector(rayEnd);
            writer.Bool(bypassRaycast);
            writer.Bool(rayEndIsIntersection);
            writer.Bool(copyCenters);
            writer.Bool(copyRotates);
            writer.Guid(rayTargetId);
            writer.UInt32(flags);
            writer.BlockCount(checked((byte)localIds.Length));
            foreach (var localId in localIds)
            {
                writer.UInt32(localId);
            }

            return body;
        }
        /// <summary>Undo/Redo: AgentData(agent, session, active group) plus one ObjectData UUID per object.</summary>
        internal static byte[] ObjectHistory(Guid agent, Guid session, Guid group, ReadOnlySpan<Guid> objectIds)
        {
            var body = AgentBody(agent, session, GuidSize + BlockCountSize + objectIds.Length * GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            writer.BlockCount(checked((byte)objectIds.Length));
            foreach (var objectId in objectIds)
            {
                writer.Guid(objectId);
            }

            return body;
        }

        internal static byte[] RequestObjects(Guid agent, Guid session, ReadOnlySpan<uint> localIds)
        {
            const byte FullCacheMiss = 0;
            var body = AgentBody(agent, session, BlockCountSize + localIds.Length * (sizeof(byte) + sizeof(uint)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(checked((byte)localIds.Length));
            foreach (var localId in localIds)
            {
                writer.UInt8(FullCacheMiss);
                writer.UInt32(localId);
            }

            return body;
        }

        internal static byte[] RequestObjects(Guid agent, Guid session, ReadOnlySpan<(uint LocalId, byte CacheMissType)> rows)
        {
            var body = AgentBody(agent, session, BlockCountSize + rows.Length * (sizeof(byte) + sizeof(uint)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                writer.UInt8(row.CacheMissType);
                writer.UInt32(row.LocalId);
            }

            return body;
        }

        /// <summary>One ObjectUpdateCached row: local id, CRC and the update flags to load on a cache hit.</summary>
        internal readonly record struct SimCachedObject(uint LocalId, uint Crc, uint UpdateFlags);

        internal static bool TryReadCachedObjects(ReadOnlySpan<byte> body, ulong region, out SimCachedObject[] objects)
        {
            objects = [];
            if (ReadObjectHeader(ref body, region, out var count) == false)
            {
                return false;
            }

            const int CachedRowSize = sizeof(uint) + sizeof(uint) + sizeof(uint);
            if (body.Length != count * CachedRowSize)
            {
                return false;
            }

            var rows = new SimCachedObject[count];
            for (var index = 0; index < count; index++)
            {
                var offset = index * CachedRowSize;
                rows[index] = new SimCachedObject(BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(body[(offset + sizeof(uint))..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(body[(offset + 2 * sizeof(uint))..]));
            }

            objects = rows;
            return true;
        }

        internal static bool TryReadCachedObjectIds(ReadOnlySpan<byte> body, ulong region, out uint[] localIds)
        {
            localIds = [];
            if (TryReadCachedObjects(body, region, out var objects) == false)
            {
                return false;
            }

            localIds = objects.Select(item => item.LocalId).ToArray();
            return true;
        }

        internal sealed record SimObjectTransformRow(uint LocalId, Vector3? Position, Quaternion? Rotation, Vector3? Scale, bool LinkedSet, bool UniformScale);

        internal static byte[] ObjectTransforms(Guid agent, Guid session, IReadOnlyList<SimObjectTransformRow> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count is 0 or > 254)
            {
                throw new ArgumentOutOfRangeException(nameof(rows));
            }

            const byte PositionFlag = 1;
            const byte RotationFlag = 2;
            const byte ScaleFlag = 4;
            const byte LinkedSetFlag = 8;
            const byte UniformScaleFlag = 16;
            var fields = new (byte Flags, int Size)[rows.Count];
            var dataSize = 0;
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index] ?? throw new ArgumentException("A transform row is null.", nameof(rows));
                var fieldCount = (row.Position.HasValue ? 1 : 0) + (row.Rotation.HasValue ? 1 : 0) + (row.Scale.HasValue ? 1 : 0);
                if (fieldCount == 0)
                {
                    throw new ArgumentException("Every transform row needs at least one field.", nameof(rows));
                }
                var flags = (byte)((row.Position.HasValue ? PositionFlag : 0) | (row.Rotation.HasValue ? RotationFlag : 0)
                    | (row.Scale.HasValue ? ScaleFlag : 0) | (row.LinkedSet ? LinkedSetFlag : 0)
                    | (row.UniformScale ? UniformScaleFlag : 0));
                fields[index] = (flags, fieldCount * VectorSize);
                dataSize += sizeof(uint) + 2 * sizeof(byte) + fieldCount * VectorSize;
            }

            var body = AgentBody(agent, session, BlockCountSize + dataSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(checked((byte)rows.Count));
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                writer.UInt32(row.LocalId);
                writer.UInt8(fields[index].Flags);
                writer.UInt8(checked((byte)fields[index].Size));
                if (row.Position is { } position)
                {
                    writer.Vector(position);
                }
                if (row.Rotation is { } rotation)
                {
                    writer.Quaternion(rotation);
                }
                if (row.Scale is { } scale)
                {
                    writer.Vector(scale);
                }
            }

            return body;
        }

        internal static byte[] ObjectTransform(Guid agent, Guid session, uint localId, Vector3? position, Quaternion? rotation, Vector3? scale, bool linkedSet, bool uniformScale)
        {
            const byte PositionFlag = 1;
            const byte RotationFlag = 2;
            const byte ScaleFlag = 4;
            const byte LinkedSetFlag = 8;
            const byte UniformScaleFlag = 16;
            var fieldCount = (position.HasValue ? 1 : 0) + (rotation.HasValue ? 1 : 0) + (scale.HasValue ? 1 : 0);
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) + 2 * sizeof(byte) + fieldCount * VectorSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            var flags = (byte)((position.HasValue ? PositionFlag : 0) | (rotation.HasValue ? RotationFlag : 0)
                | (scale.HasValue ? ScaleFlag : 0) | (linkedSet ? LinkedSetFlag : 0) | (uniformScale ? UniformScaleFlag : 0));
            writer.BlockCount(1);
            writer.UInt32(localId);
            writer.UInt8(flags);
            writer.UInt8(checked((byte)(fieldCount * VectorSize)));
            if (position is { } newPosition)
            {
                writer.Vector(newPosition);
            }
            if (rotation is { } newRotation)
            {
                writer.Quaternion(newRotation);
            }
            if (scale is { } newScale)
            {
                writer.Vector(newScale);
            }

            return body;
        }

        internal static byte[] ObjectSaleInfo(Guid agent, Guid session, uint localId, byte saleType, int salePrice)
        {
            return ObjectSaleInfo(agent, session, [(localId, saleType, salePrice)]);
        }

        /// <summary>ObjectSaleInfo packs one row per selected root (llselectmgr.cpp:5084-5092).</summary>
        internal static byte[] ObjectSaleInfo(Guid agent, Guid session, IReadOnlyList<(uint LocalId, byte SaleType, int SalePrice)> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            if (rows.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(rows), "ObjectSaleInfo requires 1-255 rows.");
            }

            var body = AgentBody(agent, session, BlockCountSize + rows.Count * (sizeof(uint) + sizeof(byte) + sizeof(int)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(checked((byte)rows.Count));
            foreach (var row in rows)
            {
                writer.UInt32(row.LocalId);
                writer.UInt8(row.SaleType);
                writer.Int32(row.SalePrice);
            }

            return body;
        }

        internal static byte[] ObjectImage(Guid agent, Guid session, uint localId, string mediaUrl, ReadOnlySpan<byte> textureEntry)
        {
            var mediaSize = mediaUrl.Length == 0 ? 0 : Encoding.UTF8.GetByteCount(mediaUrl) + 1;
            var body = AgentBody(agent, session, BlockCountSize + sizeof(uint) + sizeof(byte) + mediaSize + sizeof(ushort) + textureEntry.Length);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(1);
            writer.UInt32(localId);
            writer.String8(mediaUrl);
            writer.Binary16(textureEntry);
            return body;
        }

        /// <summary>
        /// Reads an ObjectImage body: AgentData (agent and session ids), the ObjectData row count, then one
        /// local id, String8 media URL and Binary16 texture entry per row. The texture entry is left packed;
        /// callers decode it per face.
        /// </summary>
        internal static bool TryReadObjectImage(ReadOnlySpan<byte> body, out SimObjectImage[] images)
        {
            images = [];
            var reader = new FieldReader(body);
            if (reader.TrySkip(AgentDataSize) == false || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new List<SimObjectImage>(count);
            for (var index = 0; index < count; index++)
            {
                if (reader.TryUInt32(out var localId) == false
                    || reader.TryString8(out var mediaUrl) == false
                    || reader.TryBytes16(out var textureEntry) == false)
                {
                    return false;
                }

                rows.Add(new SimObjectImage(localId, mediaUrl, textureEntry));
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            images = rows.ToArray();
            return true;
        }

        internal static bool TryReadObjectProperties(ReadOnlySpan<byte> body, out SimObjectProperties[] properties)
        {
            properties = [];
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new List<SimObjectProperties>(count);
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var id) == false
                    || reader.TryGuid(out var creator) == false
                    || reader.TryGuid(out var owner) == false
                    || reader.TryGuid(out var group) == false
                    || reader.TryUInt64(out var createdAt) == false
                    || reader.TryUInt32(out var baseMask) == false
                    || reader.TryUInt32(out var ownerMask) == false
                    || reader.TryUInt32(out var groupMask) == false
                    || reader.TryUInt32(out var everyoneMask) == false
                    || reader.TryUInt32(out var nextOwnerMask) == false
                    || reader.TryInt32(out var ownershipCost) == false
                    || reader.TryUInt8(out var saleType) == false
                    || reader.TryInt32(out var salePrice) == false
                    || reader.TryUInt8(out var aggregatePermissions) == false
                    || reader.TryUInt8(out var aggregateTexturePermissions) == false
                    || reader.TryUInt8(out var aggregateOwnerTexturePermissions) == false
                    || reader.TryUInt32(out var category) == false
                    || reader.TryInt16(out var inventorySerial) == false
                    || reader.TryGuid(out var item) == false
                    || reader.TryGuid(out var folder) == false
                    || reader.TryGuid(out var fromTask) == false
                    || reader.TryGuid(out var lastOwner) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryString8(out var description) == false
                    || reader.TryString8(out var touchName) == false
                    || reader.TryString8(out var sitName) == false
                    || reader.TryBinary8(out var textureData) == false
                    || textureData.Length % GuidSize != 0
                    || id == Guid.Empty)
                {
                    return false;
                }

                var textures = new Guid[textureData.Length / GuidSize];
                for (var textureIndex = 0; textureIndex < textures.Length; textureIndex++)
                {
                    textures[textureIndex] = ReadGuid(textureData[(textureIndex * GuidSize)..]);
                }

                rows.Add(new SimObjectProperties(
                    id,
                    creator,
                    owner,
                    group,
                    createdAt,
                    baseMask,
                    ownerMask,
                    groupMask,
                    everyoneMask,
                    nextOwnerMask,
                    saleType,
                    salePrice,
                    category,
                    inventorySerial,
                    item,
                    folder,
                    fromTask,
                    lastOwner,
                    name,
                    description,
                    touchName,
                    sitName)
                {
                    OwnershipCost = ownershipCost,
                    AggregatePermissions = aggregatePermissions,
                    AggregateTexturePermissions = aggregateTexturePermissions,
                    AggregateOwnerTexturePermissions = aggregateOwnerTexturePermissions,
                    TextureIds = Array.AsReadOnly(textures),
                });
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            properties = rows.ToArray();
            return true;
        }

        internal static bool TryReadKilledObjectIds(ReadOnlySpan<byte> body, out uint[] localIds)
        {
            localIds = [];
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var count) == false || reader.Remaining != count * sizeof(uint))
            {
                return false;
            }

            var rows = new uint[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryUInt32(out rows[index]) == false)
                {
                    return false;
                }
            }

            localIds = rows;
            return true;
        }

        private static void WritePrimitiveShape(ref FieldWriter writer, SimPrimitiveShape shape)
        {
            writer.UInt8(shape.PathCurve);
            writer.UInt8(shape.ProfileCurve);
            writer.UInt16(shape.PathBegin);
            writer.UInt16(shape.PathEnd);
            writer.UInt8(shape.PathScaleX);
            writer.UInt8(shape.PathScaleY);
            writer.UInt8(shape.PathShearX);
            writer.UInt8(shape.PathShearY);
            writer.UInt8(unchecked((byte)shape.PathTwist));
            writer.UInt8(unchecked((byte)shape.PathTwistBegin));
            writer.UInt8(unchecked((byte)shape.PathRadiusOffset));
            writer.UInt8(unchecked((byte)shape.PathTaperX));
            writer.UInt8(unchecked((byte)shape.PathTaperY));
            writer.UInt8(shape.PathRevolutions);
            writer.UInt8(unchecked((byte)shape.PathSkew));
            writer.UInt16(shape.ProfileBegin);
            writer.UInt16(shape.ProfileEnd);
            writer.UInt16(shape.ProfileHollow);
        }

        internal static Quaternion? ReadObjectRotation(ReadOnlySpan<byte> packed)
        {
            return ReadObjectRotation(ReadVector(packed));
        }

        private static Quaternion? ReadObjectRotation(Vector3 vector)
        {
            if (IsFinitePosition(vector) == false)
            {
                return null;
            }

            var lengthSquared = vector.LengthSquared();
            if (lengthSquared > 1.01f)
            {
                return null;
            }

            return Quaternion.Normalize(new Quaternion(vector, MathF.Sqrt(MathF.Max(0, 1 - lengthSquared))));
        }
    }
}
