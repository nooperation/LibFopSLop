namespace LibFopSLop.Protocol.Wire
{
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

    /// <summary>One DirClassifiedReply row; <see cref="ClassifiedFlags"/> uses the viewer's U8 classified flags.</summary>
    public sealed record SimDirClassified(Guid ClassifiedId, string Name, byte ClassifiedFlags, uint CreationDate,
        uint ExpirationDate, int PriceForListing, uint Status)
    {
        public override string ToString()
        {
            return nameof(SimDirClassified);
        }
    }

    /// <summary>Classified flag bytes shared with the viewer's llclassifiedflags.h.</summary>
    public static class ClassifiedFlags
    {
        public const byte None = 1 << 0;
        public const byte Mature = 1 << 1;
        public const byte UpdateTime = 1 << 4;
        public const byte AutoRenew = 1 << 5;
        public const byte QueryIncludePg = 1 << 2;
        public const byte QueryIncludeMature = 1 << 3;
        public const byte QueryIncludeAdult = 1 << 6;
        public const byte QueryIncludeNewViewer = QueryIncludePg | QueryIncludeMature | QueryIncludeAdult;

        /// <summary>Mirrors <c>pack_classified_flags_request</c>: the mature bit doubles as a PG-only filter.</summary>
        public static byte PackQuery(bool includePg, bool includeMature, bool includeAdult, bool autoRenew)
        {
            byte value = 0;
            if (includePg == true)
            {
                value |= QueryIncludePg;
            }

            if (includeMature == true)
            {
                value |= QueryIncludeMature;
            }

            if (includePg == true && includeMature == false)
            {
                value |= Mature;
            }

            if (includeAdult == true)
            {
                value |= QueryIncludeAdult;
            }

            if (autoRenew == true)
            {
                value |= AutoRenew;
            }

            return value;
        }
    }
    /// <summary>DirFindQuery flags shared with the viewer's llqueryflags.h.</summary>
    public static class DirFindFlags
    {
        public const uint People = 1u << 0;
        public const uint Online = 1u << 1;
        public const uint Events = 1u << 3;
        public const uint Groups = 1u << 4;
        public const uint DateEvents = 1u << 5;
        public const uint AgentOwned = 1u << 6;
        public const uint ForSale = 1u << 7;
        public const uint GroupOwned = 1u << 8;
        public const uint SortAscending = 1u << 15;
        public const uint DwellSort = 1u << 10;
        public const uint PicturesOnly = 1u << 12;
        public const uint NameSort = 1u << 19;
        public const uint LimitByPrice = 1u << 20;
        public const uint FilterMature = 1u << 22;
        public const uint LimitByArea = 1u << 21;
        public const uint IncludePg = 1u << 24;
        public const uint IncludeMature = 1u << 25;
        public const uint IncludeAdult = 1u << 26;
        public const uint IncludeNewViewer = IncludePg | IncludeMature | IncludeAdult;
    }

    public static partial class SimMessages
    {
        /// <summary>
        /// DirClassifiedQuery: the viewer's classifieds search (Zerocoded, Low 39). QueryFlags is one byte packed by
        /// <see cref="ClassifiedFlags.PackQuery"/>; Category is a U32 where zero means any category.
        /// </summary>
        internal static byte[] DirClassifiedQuery(Guid agent, Guid session, Guid queryId, string queryText, uint queryFlags,
            uint category, int queryStart)
        {
            ArgumentNullException.ThrowIfNull(queryText);
            var textSize = StringPayloadSize(queryText);
            if (textSize > byte.MaxValue)
            {
                throw new ArgumentException("The classified query text must fit in one byte length prefix.", nameof(queryText));
            }

            var body = AgentBody(agent, session, GuidSize + 1 + textSize + sizeof(uint) + sizeof(uint) + sizeof(int));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(queryId);
            writer.String8(queryText);
            writer.UInt32(queryFlags);
            writer.UInt32(category);
            writer.Int32(queryStart);
            return body;
        }

        /// <summary>DirClassifiedReply: QueryReplies and StatusData are variable blocks; rows pair with statuses by index.</summary>
        internal static bool TryReadDirClassifiedReply(ReadOnlySpan<byte> body, out Guid agentId, out Guid queryId,
            out IReadOnlyList<SimDirClassified> classifieds, out IReadOnlyList<uint> statuses)
        {
            agentId = default;
            queryId = default;
            classifieds = Array.Empty<SimDirClassified>();
            statuses = Array.Empty<uint>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false || reader.TryGuid(out var readQuery) == false
                || reader.TryBlockCount(out var replyCount) == false)
            {
                return false;
            }

            var rows = new SimDirClassified[replyCount];
            for (var index = 0; index < replyCount; index++)
            {
                if (reader.TryGuid(out var classifiedId) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryUInt8(out var flags) == false
                    || reader.TryUInt32(out var creationDate) == false
                    || reader.TryUInt32(out var expirationDate) == false
                    || reader.TryInt32(out var priceForListing) == false)
                {
                    return false;
                }

                rows[index] = new SimDirClassified(classifiedId, name, flags, creationDate, expirationDate, priceForListing, 0);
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

            var paired = new SimDirClassified[rows.Length];
            for (var index = 0; index < rows.Length; index++)
            {
                paired[index] = rows[index] with { Status = index < readStatuses.Length ? readStatuses[index] : 0 };
            }

            agentId = readAgent;
            queryId = readQuery;
            statuses = Array.AsReadOnly(readStatuses);
            classifieds = Array.AsReadOnly(paired);
            return true;
        }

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
        internal static bool TryReadDirEventsReply(ReadOnlySpan<byte> body, out Guid agentId, out Guid queryId,
            out IReadOnlyList<SimDirEvent> events, out IReadOnlyList<uint> statuses)
        {
            agentId = default;
            queryId = default;
            events = Array.Empty<SimDirEvent>();
            statuses = Array.Empty<uint>();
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

            var paired = new SimDirEvent[rows.Length];
            for (var index = 0; index < rows.Length; index++)
            {
                paired[index] = rows[index] with { Status = index < readStatuses.Length ? readStatuses[index] : 0 };
            }

            agentId = readAgent;
            queryId = readQuery;
            events = Array.AsReadOnly(paired);
            statuses = Array.AsReadOnly(readStatuses);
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
