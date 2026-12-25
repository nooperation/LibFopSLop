using System.Collections.Concurrent;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>A request older than this has failed, or its object arrived unseen.</summary>
        private static readonly TimeSpan s_attachmentUnderWay = TimeSpan.FromMinutes(2);

        /// <summary>
        /// The objects asked for from the inventory that are not on the avatar yet, and whether they were taken off since. The
        /// region ignores a detach for an object it has not attached yet, so that one is sent when it arrives. Several quick changes of
        /// outfit left things on otherwise.
        /// </summary>
        private readonly ConcurrentDictionary<Guid, (TimeSpan RequestedAt, bool Unwanted)> _attachmentsUnderWay = [];

        private void NoteAttachmentRequested(Guid itemId)
        {
            foreach (var (id, request) in _attachmentsUnderWay)
            {
                if (Now - request.RequestedAt > s_attachmentUnderWay)
                {
                    _attachmentsUnderWay.TryRemove(id, out _);
                }
            }

            _attachmentsUnderWay[itemId] = (Now, false);
        }

        private void NoteAttachmentUnwanted(Guid itemId)
        {
            if (_attachmentsUnderWay.TryGetValue(itemId, out var request))
            {
                _attachmentsUnderWay[itemId] = (request.RequestedAt, true);
            }
        }

        /// <summary>Takes an object off again that arrives although it was taken off meanwhile.</summary>
        private void OnOwnAttachmentArrived(SimSceneObject arrived, LoginData login)
        {
            if (_attachmentsUnderWay.TryRemove(arrived.ItemId, out var request) == false || request.Unwanted == false || Now - request.RequestedAt > s_attachmentUnderWay)
            {
                return;
            }

            _circuit.Send(MessageId.ObjectDetach, SimMessages.DetachObject(login.Agent, login.Session, arrived.LocalId), true, false, Now);
        }
    }
}
