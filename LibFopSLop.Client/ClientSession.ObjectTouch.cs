using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectTouchRequestedEvent(Guid ObjectId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task RequestObjectTouchAsync(Guid objectId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "Touch", async ct =>
            {
                var state = await Objects.GetStateAsync(objectId, ct).ConfigureAwait(false);
                var login = _login!;
                await QueueObjectPacketsAsync(
                    [
                        new ObjectPacket(MessageId.ObjectGrab, SimMessages.ObjectGrab(login.Agent, login.Session, state.LocalId), false),
                        new ObjectPacket(MessageId.ObjectDeGrab, SimMessages.ObjectDeGrab(login.Agent, login.Session, state.LocalId), false),
                    ], ct).ConfigureAwait(false);
                _events.TryWrite(new ObjectTouchRequestedEvent(objectId));
                return true;
            }, token);
        }
    }
}
