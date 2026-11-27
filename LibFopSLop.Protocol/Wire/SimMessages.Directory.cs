namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One DirLandReply row.</summary>
    public sealed record SimDirLand(Guid ParcelId, string Name, bool Auction, bool ForSale, int SalePrice, int ActualArea)
    {
        public override string ToString()
        {
            return nameof(SimDirLand);
        }
    }

    /// <summary>One DirEventsReply row, paired with its DirEventsReply status by index.</summary>
    public sealed record SimDirEvent(Guid OwnerId, string Name, uint EventId, string Date, uint UnixTime, uint EventFlags, uint Status)
    {
        public override string ToString()
        {
            return nameof(SimDirEvent);
        }
    }

    /// <summary>One DirPeopleReply row.</summary>
    public sealed record SimDirPerson(Guid AgentId, string FirstName, string LastName, string Group, bool Online, int Reputation)
    {
        public override string ToString()
        {
            return nameof(SimDirPerson);
        }
    }

    /// <summary>One DirPlacesReply row, paired with its DirPlacesReply status by index.</summary>
    public sealed record SimDirPlace(Guid ParcelId, string Name, bool ForSale, bool Auction, float Dwell, uint Status)
    {
        public override string ToString()
        {
            return nameof(SimDirPlace);
        }
    }

    /// <summary>One DirGroupsReply row.</summary>
    public sealed record SimDirGroup(Guid GroupId, string Name, int Members, float SearchOrder)
    {
        public override string ToString()
        {
            return nameof(SimDirGroup);
        }
    }

    /// <summary>Land search types shared with the viewer's llqueryflags.h sell-type flags.</summary>
    public static class DirLandSearchType
    {
        public const uint Auction = 1u << 1;
        public const uint Newbie = 1u << 2;
        public const uint Mainland = 1u << 3;
        public const uint Estate = 1u << 4;
        public const uint All = uint.MaxValue;
    }

    /// <summary>DirFindQuery flags shared with the viewer's llqueryflags.h.</summary>
    public static class DirFindFlags
    {
        public const uint People = 1u << 0;
        public const uint Online = 1u << 1;
        public const uint Events = 1u << 3;
        public const uint Groups = 1u << 4;
        public const uint DateEvents = 1u << 5;
        public const uint SortAscending = 1u << 15;
        public const uint DwellSort = 1u << 10;
        public const uint PicturesOnly = 1u << 12;
        public const uint NameSort = 1u << 19;
        public const uint LimitByPrice = 1u << 20;
        public const uint LimitByArea = 1u << 21;
        public const uint IncludePg = 1u << 24;
        public const uint IncludeMature = 1u << 25;
        public const uint IncludeAdult = 1u << 26;
        public const uint IncludeNewViewer = IncludePg | IncludeMature | IncludeAdult;
    }

    public static partial class SimMessages
    {
        /// <summary>
        /// DirFindQuery: the viewer's directory query (Zerocoded, Low 31). QueryStart supports paging; QueryFlags uses the
        /// <see cref="DirFindFlags"/> masks.
        /// </summary>
        internal static byte[] DirFindQuery(Guid agent, Guid session, Guid queryId, string queryText, uint queryFlags, int queryStart)
        {
            ArgumentNullException.ThrowIfNull(queryText);
            var textSize = StringPayloadSize(queryText);
            if (textSize > byte.MaxValue)
            {
                throw new ArgumentException("The directory query text must fit in one byte length prefix.", nameof(queryText));
            }

            var body = AgentBody(agent, session, GuidSize + 1 + textSize + sizeof(uint) + sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(queryId);
            writer.String8(queryText);
            writer.UInt32(queryFlags);
            writer.Int32(queryStart);
            return body;
        }

        internal static bool TryReadDirPeopleReply(ReadOnlySpan<byte> body, out Guid agentId, out Guid queryId,
            out IReadOnlyList<SimDirPerson> people)
        {
            agentId = default;
            queryId = default;
            people = Array.Empty<SimDirPerson>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryGuid(out var readQuery) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimDirPerson[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var personId) == false
                    || reader.TryString8(out var firstName) == false
                    || reader.TryString8(out var lastName) == false
                    || reader.TryString8(out var group) == false
                    || reader.TryBool(out var online) == false
                    || reader.TryInt32(out var reputation) == false)
                {
                    return false;
                }

                rows[index] = new SimDirPerson(personId, firstName, lastName, group, online, reputation);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            queryId = readQuery;
            people = Array.AsReadOnly(rows);
            return true;
        }

        /// <summary>
        /// DirPlacesQuery: the viewer's place search (Zerocoded, Low 33) with a category byte and an unused SimName field; the
        /// viewer documents that region-name filtering is no longer supported and always sends an empty name.
        /// </summary>
        internal static byte[] DirPlacesQuery(Guid agent, Guid session, Guid queryId, string queryText, uint queryFlags,
            sbyte category, string simName, int queryStart)
        {
            ArgumentNullException.ThrowIfNull(queryText);
            ArgumentNullException.ThrowIfNull(simName);
            var textSize = StringPayloadSize(queryText);
            var simSize = StringPayloadSize(simName);
            if (textSize > byte.MaxValue || simSize > byte.MaxValue)
            {
                throw new ArgumentException("The place query text and region name must each fit in one byte length prefix.");
            }

            var body = AgentBody(agent, session,
                GuidSize + 1 + textSize + sizeof(uint) + sizeof(sbyte) + 1 + simSize + sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(queryId);
            writer.String8(queryText);
            writer.UInt32(queryFlags);
            writer.UInt8(unchecked((byte)category));
            writer.String8(simName);
            writer.Int32(queryStart);
            return body;
        }

        /// <summary>
        /// DirPlacesReply: QueryData, QueryReplies and StatusData are all variable blocks, so rows pair with statuses by index.
        /// </summary>
        /// <summary>
        /// DirLandQuery: the land-for-sale search (Zerocoded, Low 48) with sell-type flags, optional price/area limits and
        /// QueryStart paging. The reply is marked UDPDeprecated in the template, so a timeout is reported as such.
        /// </summary>
        internal static byte[] DirLandQuery(Guid agent, Guid session, Guid queryId, uint queryFlags, uint searchType,
            int price, int area, int queryStart)
        {
            var body = AgentBody(agent, session, GuidSize + sizeof(uint) * 2 + sizeof(int) * 3);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(queryId);
            writer.UInt32(queryFlags);
            writer.UInt32(searchType);
            writer.Int32(price);
            writer.Int32(area);
            writer.Int32(queryStart);
            return body;
        }

        internal static bool TryReadDirEventsReply(ReadOnlySpan<byte> body, out Guid agentId, out Guid queryId,
            out IReadOnlyList<SimDirEvent> events)
        {
            agentId = default;
            queryId = default;
            events = Array.Empty<SimDirEvent>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryGuid(out var readQuery) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimDirEvent[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var ownerId) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryUInt32(out var eventId) == false
                    || reader.TryString8(out var date) == false
                    || reader.TryUInt32(out var unixTime) == false
                    || reader.TryUInt32(out var eventFlags) == false)
                {
                    return false;
                }

                rows[index] = new SimDirEvent(ownerId, name, eventId, date, unixTime, eventFlags, 0);
            }

            if (reader.TryBlockCount(out var statusCount) == false)
            {
                return false;
            }

            var statuses = new uint[statusCount];
            for (var index = 0; index < statusCount; index++)
            {
                if (reader.TryUInt32(out var status) == false)
                {
                    return false;
                }

                statuses[index] = status;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            var paired = new SimDirEvent[rows.Length];
            for (var index = 0; index < rows.Length; index++)
            {
                paired[index] = rows[index] with { Status = index < statuses.Length ? statuses[index] : 0 };
            }

            agentId = readAgent;
            queryId = readQuery;
            events = Array.AsReadOnly(paired);
            return true;
        }

        internal static bool TryReadDirLandReply(ReadOnlySpan<byte> body, out Guid agentId, out Guid queryId,
            out IReadOnlyList<SimDirLand> land)
        {
            agentId = default;
            queryId = default;
            land = Array.Empty<SimDirLand>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryGuid(out var readQuery) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimDirLand[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var parcelId) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryBool(out var auction) == false
                    || reader.TryBool(out var forSale) == false
                    || reader.TryInt32(out var salePrice) == false
                    || reader.TryInt32(out var actualArea) == false)
                {
                    return false;
                }

                rows[index] = new SimDirLand(parcelId, name, auction, forSale, salePrice, actualArea);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            queryId = readQuery;
            land = Array.AsReadOnly(rows);
            return true;
        }

        internal static bool TryReadDirPlacesReply(ReadOnlySpan<byte> body, out Guid agentId, out Guid queryId,
            out IReadOnlyList<SimDirPlace> places, out IReadOnlyList<uint> statuses)
        {
            agentId = default;
            queryId = default;
            places = Array.Empty<SimDirPlace>();
            statuses = Array.Empty<uint>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false || reader.TryBlockCount(out var queryCount) == false || queryCount == 0)
            {
                return false;
            }

            Guid? readQuery = null;
            for (var index = 0; index < queryCount; index++)
            {
                if (reader.TryGuid(out var value) == false)
                {
                    return false;
                }

                readQuery ??= value;
            }

            if (reader.TryBlockCount(out var replyCount) == false)
            {
                return false;
            }

            var rows = new SimDirPlace[replyCount];
            for (var index = 0; index < replyCount; index++)
            {
                if (reader.TryGuid(out var parcelId) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryBool(out var forSale) == false
                    || reader.TryBool(out var auction) == false
                    || reader.TryFloat32(out var dwell) == false)
                {
                    return false;
                }

                rows[index] = new SimDirPlace(parcelId, name, forSale, auction, dwell, 0);
            }

            if (reader.TryBlockCount(out var statusCount) == false)
            {
                return false;
            }

            var readStatuses = new uint[statusCount];
            for (var index = 0; index < statusCount; index++)
            {
                if (reader.TryUInt32(out var status) == false)
                {
                    return false;
                }

                readStatuses[index] = status;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            queryId = readQuery!.Value;
            statuses = Array.AsReadOnly(readStatuses);
            var paired = new SimDirPlace[rows.Length];
            for (var index = 0; index < rows.Length; index++)
            {
                paired[index] = rows[index] with { Status = index < readStatuses.Length ? readStatuses[index] : 0 };
            }

            places = Array.AsReadOnly(paired);
            return true;
        }

        internal static bool TryReadDirGroupsReply(ReadOnlySpan<byte> body, out Guid agentId, out Guid queryId,
            out IReadOnlyList<SimDirGroup> groups)
        {
            agentId = default;
            queryId = default;
            groups = Array.Empty<SimDirGroup>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryGuid(out var readQuery) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimDirGroup[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var groupId) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryInt32(out var members) == false
                    || reader.TryFloat32(out var searchOrder) == false)
                {
                    return false;
                }

                rows[index] = new SimDirGroup(groupId, name, members, searchOrder);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            queryId = readQuery;
            groups = Array.AsReadOnly(rows);
            return true;
        }
    }
}
