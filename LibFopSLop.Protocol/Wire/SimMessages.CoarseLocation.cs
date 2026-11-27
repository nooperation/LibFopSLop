using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>
        /// Reads the coarse map-avatar rows, excluding the viewer and tracked-target indices like the viewer does. Rows without
        /// a matching agent ID are rejected because positions cannot be attributed to an avatar.
        /// </summary>
        internal static bool TryReadCoarseLocations(ReadOnlySpan<byte> body, int maximumAvatars, out CoarseLocations locations)
        {
            locations = new CoarseLocations(-1, -1, Array.Empty<CoarseAvatarLocation>());
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var locationCount) == false || locationCount == 0)
            {
                return false;
            }

            const int LocationRowSize = 3 * sizeof(byte);
            var rowBytes = locationCount * LocationRowSize;
            if (reader.TrySkip(rowBytes) == false)
            {
                return false;
            }

            var rows = body.Slice(1, rowBytes);
            if (reader.TryInt16(out var youIndex) == false
                || reader.TryInt16(out var preyIndex) == false
                || reader.TryBlockCount(out var agentCount) == false
                || agentCount != locationCount)
            {
                return false;
            }

            var agentIds = new Guid[agentCount];
            for (var index = 0; index < agentCount; index++)
            {
                if (reader.TryGuid(out var agentId) == false)
                {
                    return false;
                }

                agentIds[index] = agentId;
            }

            if (reader.Remaining != 0 || locationCount > maximumAvatars)
            {
                return false;
            }

            var avatars = new List<CoarseAvatarLocation>(locationCount);
            for (var index = 0; index < locationCount; index++)
            {
                if (index == youIndex || index == preyIndex)
                {
                    continue;
                }

                var row = rows.Slice(index * LocationRowSize, LocationRowSize);
                avatars.Add(new CoarseAvatarLocation(agentIds[index], row[0], row[1], row[2]));
            }

            locations = new CoarseLocations(youIndex, preyIndex, avatars.AsReadOnly());
            return true;
        }
    }
}