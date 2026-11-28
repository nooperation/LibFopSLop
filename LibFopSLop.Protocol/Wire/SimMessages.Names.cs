namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One UUIDNameReply row: the legacy first/last name pair the viewer's name cache stores.</summary>
    public sealed record SimAgentName(Guid Id, string FirstName, string LastName)
    {
        /// <summary>
        /// The viewer's normalization from <c>LLCacheName::Impl::processUUIDReply</c>: an empty last name becomes
        /// "Resident", and a first name that already contains " Resident" is cut there so the suffix never repeats.
        /// </summary>
        public (string FirstName, string LastName) Normalized
        {
            get
            {
                if (LastName.Length != 0)
                {
                    return (FirstName, LastName);
                }

                var cut = FirstName.IndexOf(" Resident", StringComparison.Ordinal);
                return (cut < 0 ? FirstName : FirstName[..cut], "Resident");
            }
        }

        /// <summary><c>LLCacheName::buildFullName</c>: "First Last", or just the first name when there is no last name.</summary>
        public string FullName
        {
            get
            {
                var (first, last) = Normalized;
                return last.Length == 0 ? first : first + " " + last;
            }
        }

        public override string ToString()
        {
            return nameof(SimAgentName);
        }
    }

    /// <summary>One UUIDGroupNameReply row.</summary>
    public sealed record SimGroupName(Guid Id, string Name)
    {
        public override string ToString()
        {
            return nameof(SimGroupName);
        }
    }

    public static partial class SimMessages
    {
        internal const int MaximumNameBlockIds = 64;

        /// <summary>UUIDNameRequest (Low 235): a variable UUIDNameBlock list with no agent header.</summary>
        internal static byte[] UUIDNameRequest(IReadOnlyList<Guid> ids)
        {
            return NameRequest(ids);
        }

        /// <summary>UUIDGroupNameRequest (Low 237): same UUIDNameBlock shape as the agent request.</summary>
        internal static byte[] UUIDGroupNameRequest(IReadOnlyList<Guid> ids)
        {
            return NameRequest(ids);
        }

        private static byte[] NameRequest(IReadOnlyList<Guid> ids)
        {
            ArgumentNullException.ThrowIfNull(ids);
            if (ids.Count == 0)
            {
                throw new ArgumentException("At least one id is required.", nameof(ids));
            }

            if (ids.Count > MaximumNameBlockIds)
            {
                throw new ArgumentException($"At most {MaximumNameBlockIds} ids fit in one request.", nameof(ids));
            }

            var body = new byte[1 + ids.Count * GuidSize];
            body[0] = checked((byte)ids.Count);
            for (var index = 0; index < ids.Count; index++)
            {
                ids[index].TryWriteBytes(body.AsSpan(1 + index * GuidSize), bigEndian: true, out _);
            }

            return body;
        }

        internal static bool TryReadUUIDNameReply(ReadOnlySpan<byte> body, out IReadOnlyList<SimAgentName> names)
        {
            names = Array.Empty<SimAgentName>();
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimAgentName[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var id) == false
                    || reader.TryString8(out var firstName) == false
                    || reader.TryString8(out var lastName) == false)
                {
                    return false;
                }

                rows[index] = new SimAgentName(id, firstName, lastName);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            names = Array.AsReadOnly(rows);
            return true;
        }

        internal static bool TryReadUUIDGroupNameReply(ReadOnlySpan<byte> body, out IReadOnlyList<SimGroupName> names)
        {
            names = Array.Empty<SimGroupName>();
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimGroupName[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var id) == false || reader.TryString8(out var name) == false)
                {
                    return false;
                }

                rows[index] = new SimGroupName(id, name);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            names = Array.AsReadOnly(rows);
            return true;
        }
    }
}
