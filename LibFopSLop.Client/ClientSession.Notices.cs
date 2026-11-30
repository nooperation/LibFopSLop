using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Published when an object (or its owner) asks the viewer to open a URL through LoadURL. The client never opens,
    /// fetches or validates the URL; the viewer's mute check is left to the caller.
    /// </summary>
    public sealed record LoadUrlRequestedEvent(string ObjectName, Guid ObjectId, Guid OwnerId, bool OwnerIsGroup, string Message, string Url) : ClientEvent;

    /// <summary>Published when the simulator asks this agent to download a file (InitiateDownload); no file is written.</summary>
    public sealed record FileDownloadRequestedEvent(string SimFilename, string ViewerFilename) : ClientEvent;

    /// <summary>Published when the asset service reports that an image is missing (ImageNotInDatabase).</summary>
    public sealed record ImageNotFoundEvent(Guid ImageId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private void ObserveLoadUrl(Packet packet)
        {
            if (SimMessages.TryReadLoadUrl(packet.Body, out var request) == false)
            {
                return;
            }
            if (IsMuted(request.ObjectId, request.ObjectName) == true || IsMuted(request.OwnerId) == true)
            {
                return;
            }

            _events.TryWrite(new LoadUrlRequestedEvent(request.ObjectName, request.ObjectId, request.OwnerId,
                request.OwnerIsGroup, request.Message, request.Url));
        }

        private void ObserveInitiateDownload(Packet packet)
        {
            if (SimMessages.TryReadInitiateDownload(packet.Body, out var agentId, out var simFilename, out var viewerFilename) == false
                || agentId != AgentId)
            {
                return;
            }

            _events.TryWrite(new FileDownloadRequestedEvent(simFilename, viewerFilename));
        }

        private void ObserveImageNotInDatabase(Packet packet)
        {
            if (SimMessages.TryReadImageNotInDatabase(packet.Body, out var imageId) == false)
            {
                return;
            }

            _events.TryWrite(new ImageNotFoundEvent(imageId));
        }
    }
}