using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] ObjectOwner(Guid agent, Guid session, uint localId, Guid ownerId, Guid groupId, bool bypassPermissions)
        {
            return ObjectOwner(agent, session, [localId], ownerId, groupId, bypassPermissions);
        }

        /// <summary>ObjectOwner packs one ObjectData row per selected root (llselectmgr.cpp:4783-4808).</summary>
        internal static byte[] ObjectOwner(Guid agent, Guid session, IReadOnlyList<uint> localIds, Guid ownerId, Guid groupId, bool bypassPermissions)
        {
            ArgumentNullException.ThrowIfNull(localIds);
            var count = CheckedRowCount(localIds, "ObjectOwner");
            const int HeaderDataSize = sizeof(byte) + 2 * GuidSize;
            var body = AgentBody(agent, session, HeaderDataSize + BlockCountSize + sizeof(uint) * count);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Bool(bypassPermissions); // HeaderData.Override, the viewer's god bit
            writer.Guid(ownerId);
            writer.Guid(groupId);
            writer.BlockCount(count);
            foreach (var localId in localIds)
            {
                writer.UInt32(localId);
            }

            return body;
        }

        internal static byte[] ObjectGroup(Guid agent, Guid session, Guid groupId, uint localId)
        {
            return ObjectGroup(agent, session, groupId, [localId]);
        }

        /// <summary>ObjectGroup packs one ObjectData row per selected root (llselectmgr.cpp:4804-4808).</summary>
        internal static byte[] ObjectGroup(Guid agent, Guid session, Guid groupId, IReadOnlyList<uint> localIds)
        {
            ArgumentNullException.ThrowIfNull(localIds);
            var count = CheckedRowCount(localIds, "ObjectGroup");
            var body = AgentBody(agent, session, GuidSize + BlockCountSize + sizeof(uint) * count);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(groupId); // AgentData.GroupID
            writer.BlockCount(count);
            foreach (var localId in localIds)
            {
                writer.UInt32(localId);
            }

            return body;
        }


        internal static byte[] ObjectIncludeInSearch(Guid agent, Guid session, uint localId, bool includeInSearch)
        {
            return ObjectIncludeInSearch(agent, session, [(localId, includeInSearch)]);
        }

        /// <summary>ObjectIncludeInSearch packs one row per selected root (llselectmgr.cpp:2922-2938).</summary>
        internal static byte[] ObjectIncludeInSearch(Guid agent, Guid session, IReadOnlyList<(uint LocalId, bool Include)> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            var count = CheckedRowCount(rows, "ObjectIncludeInSearch");
            var body = AgentBody(agent, session, BlockCountSize + count * (sizeof(uint) + sizeof(byte)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(count);
            foreach (var row in rows)
            {
                writer.UInt32(row.LocalId);
                writer.Bool(row.Include);
            }

            return body;
        }

        private static byte CheckedRowCount<T>(IReadOnlyList<T> rows, string message)
        {
            if (rows.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(rows), message + " requires 1-255 rows.");
            }

            return checked((byte)rows.Count);
        }

        internal static bool HasFlag(uint updateFlags, int bit)
        {
            return (updateFlags & (1u << bit)) != 0;
        }
    }
}
