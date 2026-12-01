namespace LibFopSLop.Protocol.Wire
{
    /// <summary>LoadURL (Low 194): an object or its owner asks the viewer to open a URL.</summary>
    public sealed record SimLoadUrl(string ObjectName, Guid ObjectId, Guid OwnerId, bool OwnerIsGroup, string Message, string Url)
    {
        public override string ToString()
        {
            return nameof(SimLoadUrl);
        }
    }

    public static partial class SimMessages
    {
        /// <summary>LoadURL (Low 194): all six Data fields; the viewer only acts after a mute check and a safety check.</summary>
        internal static bool TryReadLoadUrl(ReadOnlySpan<byte> body, out SimLoadUrl request)
        {
            request = null!;
            var reader = new FieldReader(body);
            if (reader.TryString8(out var objectName) == false
                || reader.TryGuid(out var objectId) == false
                || reader.TryGuid(out var ownerId) == false
                || reader.TryBool(out var ownerIsGroup) == false
                || reader.TryString8(out var message) == false
                || reader.TryString8(out var url) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            request = new SimLoadUrl(objectName, objectId, ownerId, ownerIsGroup, message, url);
            return true;
        }

        /// <summary>InitiateDownload (Low 403): the target agent and the simulator/viewer file names.</summary>
        internal static bool TryReadInitiateDownload(ReadOnlySpan<byte> body, out Guid agentId, out string simFilename, out string viewerFilename)
        {
            agentId = default;
            simFilename = string.Empty;
            viewerFilename = string.Empty;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readAgent) == false
                || reader.TryString8(out var readSim) == false
                || reader.TryString8(out var readViewer) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            agentId = readAgent;
            simFilename = readSim;
            viewerFilename = readViewer;
            return true;
        }

        /// <summary>ImageNotInDatabase (Low 86): the missing image id.</summary>
        internal static bool TryReadImageNotInDatabase(ReadOnlySpan<byte> body, out Guid imageId)
        {
            imageId = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readId) == false || reader.AtEnd == false)
            {
                return false;
            }

            imageId = readId;
            return true;
        }
    }
}
