namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>GenericMessage request used by the viewer for avatarclassifiedsrequest and pickinforequest.</summary>
        internal static byte[] GenericMessage(Guid agent, Guid session, string method, IReadOnlyList<string> parameters, Guid invoice = default)
        {
            ArgumentNullException.ThrowIfNull(method);
            ArgumentNullException.ThrowIfNull(parameters);
            var methodBytes = StringPayloadSize(method);
            var parameterBytes = 0;
            foreach (var parameter in parameters)
            {
                parameterBytes += StringPayloadSize(parameter) + sizeof(byte);
            }

            if (parameters.Count == 0)
            {
                // The viewer emits one ParamList block containing a null parameter when the list is empty.
                parameterBytes = sizeof(byte);
            }

            var rowCount = parameters.Count == 0 ? (byte)1 : checked((byte)parameters.Count);
            var body = AgentBody(agent, session, 2 * GuidSize + sizeof(byte) + methodBytes + sizeof(byte) + parameterBytes);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(Guid.Empty); // TransactionID, unused by the viewer sender
            writer.String8(method);
            writer.Guid(invoice);
            writer.BlockCount(rowCount);
            if (parameters.Count == 0)
            {
                writer.String8(string.Empty);
            }
            else
            {
                foreach (var parameter in parameters)
                {
                    writer.String8(parameter);
                }
            }

            return body;
        }

        internal static byte[] ClassifiedInfoRequest(Guid agent, Guid session, Guid classifiedId)
        {
            var body = AgentBody(agent, session, GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(classifiedId);
            return body;
        }

        /// <summary>
        /// ClassifiedInfoUpdate packs the viewer's classified fields; the simulator fills ParcelID/EstateID when they are
        /// null and the dataserver charges the L$50 listing fee for a new classified (message_template.msg;
        /// llavatarpropertiesprocessor.cpp:620-669).
        /// </summary>
        internal static byte[] ClassifiedInfoUpdate(
            Guid agent,
            Guid session,
            Guid classifiedId,
            uint category,
            string name,
            string description,
            Guid parcelId,
            Guid snapshotId,
            double positionX,
            double positionY,
            double positionZ,
            byte flags,
            int priceForListing)
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(description);
            var nameBytes = StringPayloadSize(name, terminateEmpty: true);
            var descriptionBytes = StringPayloadSize(description, terminateEmpty: true);
            if (nameBytes > byte.MaxValue || descriptionBytes > ushort.MaxValue)
            {
                throw new ArgumentException("The classified text exceeds the wire field limits.", nameof(description));
            }

            const int Fixed = GuidSize + sizeof(uint) + sizeof(byte) + sizeof(ushort) + GuidSize + sizeof(uint)
                + GuidSize + Vector3dSize + sizeof(byte) + sizeof(int);
            var body = AgentBody(agent, session, Fixed + nameBytes + descriptionBytes);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(classifiedId);
            writer.UInt32(category);
            writer.String8(name, terminateEmpty: true);
            writer.String16(description, terminateEmpty: true);
            writer.Guid(parcelId);
            writer.UInt32(0); // ParentEstate: the simulator replaces it
            writer.Guid(snapshotId);
            writer.Vector3d(positionX, positionY, positionZ);
            writer.UInt8(flags);
            writer.Int32(priceForListing);
            return body;
        }

        internal static byte[] ClassifiedDelete(Guid agent, Guid session, Guid classifiedId)
        {
            var body = AgentBody(agent, session, GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(classifiedId);
            return body;
        }

        internal static byte[] PickInfoUpdate(
            Guid agent,
            Guid session,
            Guid pickId,
            Guid creatorId,
            Guid parcelId,
            string name,
            string description,
            Guid snapshotId,
            double positionX,
            double positionY,
            double positionZ,
            int sortOrder,
            bool enabled)
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(description);
            var body = AgentBody(
                agent,
                session,
                3 * GuidSize + sizeof(byte) + GuidSize + StringPayloadSize(name)
                + sizeof(ushort) + StringPayloadSize(description) + GuidSize + Vector3dSize + sizeof(int) + sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(pickId);
            writer.Guid(creatorId);
            // TopPick is a legacy god-only flag that the viewer always sends as false.
            writer.Bool(false);
            writer.Guid(parcelId);
            writer.String8(name);
            writer.String16(description);
            writer.Guid(snapshotId);
            writer.Vector3d(positionX, positionY, positionZ);
            writer.Int32(sortOrder);
            writer.Bool(enabled);
            return body;
        }

        internal static byte[] PickDelete(Guid agent, Guid session, Guid pickId)
        {
            var body = AgentBody(agent, session, GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(pickId);
            return body;
        }

        internal static bool TryReadAvatarClassifiedReply(ReadOnlySpan<byte> body, out Guid agentId, out Guid targetId, out IReadOnlyList<SimAvatarClassified> classifieds)
        {
            agentId = default;
            targetId = default;
            classifieds = Array.Empty<SimAvatarClassified>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryGuid(out var readTarget) == false
                || reader.TryBlockCount(out var rowCount) == false)
            {
                return false;
            }

            var rows = new SimAvatarClassified[rowCount];
            for (var index = 0; index < rowCount; index++)
            {
                if (reader.TryGuid(out var classifiedId) == false || reader.TryString8(out var name) == false)
                {
                    return false;
                }

                rows[index] = new SimAvatarClassified(classifiedId, name);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            targetId = readTarget;
            classifieds = Array.AsReadOnly(rows);
            return true;
        }

        internal static bool TryReadPickInfoReply(ReadOnlySpan<byte> body, out SimAvatarPickInfo pick)
        {
            pick = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var pickId) == false
                || reader.TryGuid(out var creatorId) == false
                || reader.TryBool(out var topPick) == false
                || reader.TryGuid(out var parcelId) == false
                || reader.TryString8(out var name) == false
                || reader.TryString16(out var description) == false
                || reader.TryGuid(out var snapshotId) == false
                || reader.TryString8(out var user) == false
                || reader.TryString8(out var originalName) == false
                || reader.TryString8(out var simName) == false
                || reader.TryVector3d(out var positionX, out var positionY, out var positionZ) == false
                || reader.TryInt32(out var sortOrder) == false
                || reader.TryBool(out var enabled) == false)
            {
                return false;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            pick = new SimAvatarPickInfo(
                agentId,
                pickId,
                creatorId,
                topPick,
                parcelId,
                name,
                description,
                snapshotId,
                user,
                originalName,
                simName,
                positionX,
                positionY,
                positionZ,
                sortOrder,
                enabled);
            return true;
        }

        internal static bool TryReadClassifiedInfoReply(ReadOnlySpan<byte> body, out SimAvatarClassifiedInfo classified)
        {
            classified = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var classifiedId) == false
                || reader.TryGuid(out var creatorId) == false
                || reader.TryUInt32(out var creationDate) == false
                || reader.TryUInt32(out var expirationDate) == false
                || reader.TryUInt32(out var category) == false
                || reader.TryString8(out var name) == false
                || reader.TryString16(out var description) == false
                || reader.TryGuid(out var parcelId) == false
                || reader.TryUInt32(out var parentEstate) == false
                || reader.TryGuid(out var snapshotId) == false
                || reader.TryString8(out var simName) == false
                || reader.TryVector3d(out var positionX, out var positionY, out var positionZ) == false
                || reader.TryString8(out var parcelName) == false
                || reader.TryUInt8(out var flags) == false
                || reader.TryInt32(out var priceForListing) == false)
            {
                return false;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            classified = new SimAvatarClassifiedInfo(
                agentId,
                classifiedId,
                creatorId,
                creationDate,
                expirationDate,
                category,
                name,
                description,
                parcelId,
                parentEstate,
                snapshotId,
                simName,
                positionX,
                positionY,
                positionZ,
                parcelName,
                flags,
                priceForListing);
            return true;
        }
    }

    internal readonly record struct SimAvatarClassified(Guid ClassifiedId, string Name);

    internal readonly record struct SimAvatarPickInfo(
        Guid AgentId,
        Guid PickId,
        Guid CreatorId,
        bool TopPick,
        Guid ParcelId,
        string Name,
        string Description,
        Guid SnapshotId,
        string User,
        string OriginalName,
        string SimName,
        double PositionX,
        double PositionY,
        double PositionZ,
        int SortOrder,
        bool Enabled);

    internal readonly record struct SimAvatarClassifiedInfo(
        Guid AgentId,
        Guid ClassifiedId,
        Guid CreatorId,
        uint CreationDate,
        uint ExpirationDate,
        uint Category,
        string Name,
        string Description,
        Guid ParcelId,
        uint ParentEstate,
        Guid SnapshotId,
        string SimName,
        double PositionX,
        double PositionY,
        double PositionZ,
        string ParcelName,
        byte Flags,
        int PriceForListing);
}
