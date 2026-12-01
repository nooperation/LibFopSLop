using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectTouchRequestedEvent(Guid ObjectId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task RequestObjectTouchAsync(Guid objectId, CancellationToken token)
        {
            return RequestObjectTouchAsync(objectId, TouchSurfaceInfo.Unknown, token);
        }

        /// <summary>
        /// Grabs and releases the object with the caller's pick SurfaceInfo. Scripts read these values through
        /// llDetectedTouch*; a headless client has no renderer pick, so the caller supplies the face, UV/ST and
        /// region-space vectors it computed.
        /// </summary>
        public Task RequestObjectTouchAsync(Guid objectId, TouchSurfaceInfo surface, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "Touch", async ct =>
            {
                var state = await Objects.GetStateAsync(objectId, ct).ConfigureAwait(false);
                var login = _login!;
                await QueueObjectPacketToRegionAsync(
                    objectId,
                    MessageId.ObjectGrab,
                    SimMessages.ObjectGrab(login.Agent, login.Session, state.LocalId, surface: surface),
                    ct,
                    reliable: false).ConfigureAwait(false);
                await QueueObjectPacketToRegionAsync(
                    objectId,
                    MessageId.ObjectDeGrab,
                    SimMessages.ObjectDeGrab(login.Agent, login.Session, state.LocalId, surface),
                    ct,
                    reliable: false).ConfigureAwait(false);
                _events.TryWrite(new ObjectTouchRequestedEvent(objectId));
                return true;
            }, token);
        }
    }
}
