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
            if (reader.TryBlockCount(out var locationCount) == false)
            {
                return false;
            }

            // An empty Location block is valid: the viewer clears the region's map avatars when everyone leaves.
            const int LocationRowSize = 3 * sizeof(byte);
            var rowBytes = locationCount * LocationRowSize;
            if (reader.TrySkip(rowBytes) == false)
            {
                return false;
            }

            var rows = body.Slice(1, rowBytes);
            if (reader.TryInt16(out var youIndex) == false
                || reader.TryInt16(out var preyIndex) == false)
            {
                return false;
            }

            // The legacy form omits AgentData entirely; the viewer applies its positions without ids.
            var agentIds = new Guid[locationCount];
            if (reader.Remaining > 0)
            {
                if (reader.TryBlockCount(out var agentCount) == false || agentCount != locationCount)
                {
                    return false;
                }

                for (var index = 0; index < agentCount; index++)
                {
                    if (reader.TryGuid(out var agentId) == false)
                    {
                        return false;
                    }

                    agentIds[index] = agentId;
                }
            }

            if (reader.Remaining != 0 || locationCount > maximumAvatars)
            {
                return false;
            }

            var avatars = new List<CoarseAvatarLocation>(locationCount);
            CoarseAvatarLocation? prey = null;
            for (var index = 0; index < locationCount; index++)
            {
                var row = rows.Slice(index * LocationRowSize, LocationRowSize);
                var location = new CoarseAvatarLocation(agentIds[index], row[0], row[1], row[2]);
                if (index == preyIndex)
                {
                    prey = location;
                }

                if (index != youIndex)
                {
                    avatars.Add(location);
                }
            }

            locations = new CoarseLocations(youIndex, preyIndex, avatars.AsReadOnly()) { Prey = prey };
            return true;
        }
    }
}
