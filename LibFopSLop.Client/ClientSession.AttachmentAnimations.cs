using System.Buffers.Binary;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int MaxTrackedObjects = 4096;
        private readonly Dictionary<uint, (SimSceneObject Object, uint Sequence)> _attachmentObjects = [];
        private readonly Dictionary<Guid, HashSet<Guid>> _attachmentAnimationSources = [];
        private Dictionary<Guid, int> _attachmentAnimationSequences = [];

        private void ObserveAttachmentAnimationSources(SimAnimation[] animations, Guid[] sources)
        {
            var seen = new Dictionary<Guid, int>();
            foreach (var animation in animations)
            {
                seen[animation.Id] = animation.Sequence;
            }

            foreach (var (source, active) in _attachmentAnimationSources.ToArray())
            {
                active.RemoveWhere(animation => seen.TryGetValue(animation, out var sequence) == false || _attachmentAnimationSequences.GetValueOrDefault(animation) != sequence);
                if (active.Count == 0)
                {
                    _attachmentAnimationSources.Remove(source);
                }
            }

            _attachmentAnimationSequences = seen;
            for (var i = 0; i < sources.Length; i++)
            {
                var source = sources[i];
                if (source == Guid.Empty)
                {
                    continue;
                }

                if (_attachmentAnimationSources.TryGetValue(source, out var active) == false)
                {
                    if (_attachmentAnimationSources.Count >= MaxTrackedObjects)
                    {
                        continue;
                    }

                    active = [];
                    _attachmentAnimationSources.Add(source, active);
                }

                active.Add(animations[i].Id);
            }
        }

        private uint? FindAttachedLocalId(Guid item)
        {
            if (_avatarLocalId == 0)
            {
                return null;
            }

            foreach (var tracked in _attachmentObjects.Values)
            {
                if (tracked.Object.ParentId == _avatarLocalId && tracked.Object.ItemId == item)
                {
                    return tracked.Object.LocalId;
                }
            }

            return null;
        }

        private void ObserveAttachmentObjects(Packet packet, LoginData login, ObjectUpdateRows rows = default)
        {
            if (rows.TryGetObjects(packet, login.RegionHandle, out var objects) == false)
            {
                return;
            }

            foreach (var entry in objects)
            {
                if (entry.IsAvatar)
                {
                    continue;
                }

                var updated = entry;
                if (_attachmentObjects.TryGetValue(entry.LocalId, out var previous))
                {
                    if (IsNewerObjectSequence(packet.Sequence, previous.Sequence) == false)
                    {
                        continue;
                    }

                    var stillAttached = _avatarLocalId != 0 && (entry.ParentId == _avatarLocalId || HasObjectAncestor(entry.ParentId, _avatarLocalId));
                    if (previous.Object.Id != entry.Id || (previous.Object.ParentId != entry.ParentId && stillAttached == false))
                    {
                        ForgetAttachmentObject(entry.LocalId, login);
                    }
                    else if (entry.ItemId == Guid.Empty)
                    {
                        updated = entry with { ItemId = previous.Object.ItemId };
                    }
                }

                if (updated.LocalId != 0 && updated.ParentId != 0 && (_attachmentObjects.Count < MaxTrackedObjects || _attachmentObjects.ContainsKey(updated.LocalId)))
                {
                    _attachmentObjects[updated.LocalId] = (updated, packet.Sequence);
                    if (updated.ItemId != Guid.Empty && updated.ParentId == _avatarLocalId)
                    {
                        OnOwnAttachmentArrived(updated, login);
                    }
                }
            }
        }

        private void ObserveKilledAttachmentObjects(Packet packet, LoginData login)
        {
            var body = packet.Body.AsSpan();
            if (body.IsEmpty || body.Length != 1 + body[0] * sizeof(uint))
            {
                return;
            }

            for (var offset = 1; offset < body.Length; offset += sizeof(uint))
            {
                var localId = BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
                if (_attachmentObjects.TryGetValue(localId, out var tracked) && IsNewerObjectSequence(packet.Sequence, tracked.Sequence))
                {
                    ForgetAttachmentObject(localId, login);
                }
            }
        }

        private void ForgetAttachmentObject(uint localId, LoginData login)
        {
            var attached = _avatarLocalId != 0 && HasObjectAncestor(localId, _avatarLocalId);
            var removed = _attachmentObjects.Values.Select(tracked => tracked.Object)
                .Where(entry => entry.LocalId == localId || HasObjectAncestor(entry.LocalId, localId)).ToArray();
            var sources = new HashSet<Guid>();
            foreach (var entry in removed)
            {
                _attachmentObjects.Remove(entry.LocalId);
                sources.Add(entry.Id);
                if (entry.ItemId != Guid.Empty)
                {
                    sources.Add(entry.ItemId);
                }
            }

            if (attached == false || _closing)
            {
                return;
            }

            var stopped = new HashSet<Guid>();
            foreach (var source in sources)
            {
                if (_attachmentAnimationSources.Remove(source, out var animations))
                {
                    stopped.UnionWith(animations);
                }
            }

            foreach (var animation in stopped)
            {
                if (_attachmentAnimationSources.Values.Any(active => active.Contains(animation)) == false)
                {
                    _circuit.Send(MessageId.AgentAnimation, SimMessages.StopAnimation(login.Agent, login.Session, animation), true, false, Now);
                }
            }
        }

        private bool HasObjectAncestor(uint localId, uint ancestor)
        {
            // A linkset normally has one parent edge per prim; bound malformed cycles.
            for (var depth = 0; depth < 32 && _attachmentObjects.TryGetValue(localId, out var tracked); depth++)
            {
                localId = tracked.Object.ParentId;
                if (localId == ancestor)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsNewerObjectSequence(uint sequence, uint previous)
        {
            return unchecked((int)(sequence - previous)) > 0;
        }
    }
}
