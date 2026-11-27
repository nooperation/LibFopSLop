using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public enum SceneChange { Added, Moved, Updated, Removed }

    /// <param name="Position">Region-local for unparented entities, parent-relative otherwise. Null when not decoded.</param>
    public sealed record SceneEntity(Guid Id, ulong RegionHandle, uint LocalId, uint ParentLocalId, Vector3? Position);

    public abstract record SceneEntityChangedEvent(SceneChange Change, SceneEntity Entity, SceneEntity? Previous) : ClientEvent;

    public sealed record AvatarChangedEvent(SceneChange Change, SceneEntity Entity, SceneEntity? Previous) : SceneEntityChangedEvent(Change, Entity, Previous);

    public sealed record WorldObjectChangedEvent(SceneChange Change, SceneEntity Entity, SceneEntity? Previous) : SceneEntityChangedEvent(Change, Entity, Previous);

    public sealed record SceneTrackingLimitEvent(ulong RegionHandle, int Capacity) : ClientEvent;

    /// <summary>Every tracked entity was dropped because the agent changed region.</summary>
    public sealed record SceneClearedEvent(ulong RegionHandle) : ClientEvent;

    internal sealed class SceneTracker(Action<ClientEvent> publish)
    {
        private const int Capacity = 32768;
        private readonly Dictionary<uint, TrackedEntity> _entities = [];
        private readonly Dictionary<uint, uint> _killed = [];
        private bool _reportedLimit;

        /// <summary>Drops every tracked entity when the agent moves to another region.</summary>
        public void Reset(ulong region)
        {
            _entities.Clear();
            _killed.Clear();
            _reportedLimit = false;
            publish(new SceneClearedEvent(region));
        }
        public void Observe(Packet packet, ulong region)
        {
            switch (packet.Message)
            {
                case MessageId.ObjectUpdate or MessageId.ObjectUpdateCompressed:
                    if (SimMessages.TryReadSceneObjects(packet, region, out var objects))
                    {
                        foreach (var entry in objects)
                        {
                            ObserveFull(region, packet.Sequence, entry);
                        }
                    }

                    break;
                case MessageId.ImprovedTerseObjectUpdate:
                    if (SimMessages.TryReadSceneDeltas(packet.Body, region, out var deltas))
                    {
                        foreach (var (localId, avatar, position, ignoredRotation) in deltas)
                        {
                            if (_entities.TryGetValue(localId, out var prior) && prior.IsAvatar == avatar && IsNewer(packet.Sequence, prior.Sequence))
                            {
                                Apply(prior, prior.Entity with { Position = position }, avatar, packet.Sequence, full: false);
                            }
                        }
                    }

                    break;
                case MessageId.KillObject:
                    ObserveKills(packet);
                    break;
            }
        }

        private void ObserveFull(ulong region, uint sequence, SimSceneObject entry)
        {
            if (entry.Id == Guid.Empty || entry.LocalId == 0 || (_killed.TryGetValue(entry.LocalId, out var killed) && IsNewer(sequence, killed) == false))
            {
                return;
            }

            _entities.TryGetValue(entry.LocalId, out var previous);
            if (previous is not null && IsNewer(sequence, previous.Sequence) == false)
            {
                return;
            }

            if (previous is not null && previous.Entity.Id != entry.Id)
            {
                Publish(SceneChange.Removed, previous.Entity, null, previous.IsAvatar);
                previous = null;
            }

            if (previous is null && _entities.ContainsKey(entry.LocalId) == false && _entities.Count >= Capacity)
            {
                if (_reportedLimit == false)
                {
                    _reportedLimit = true;
                    publish(new SceneTrackingLimitEvent(region, Capacity));
                }

                return;
            }

            _killed.Remove(entry.LocalId);
            var position = entry.Position;
            if (position is null && previous?.Entity.ParentLocalId == entry.ParentId)
            {
                position = previous.Entity.Position;
            }

            Apply(previous, new SceneEntity(entry.Id, region, entry.LocalId, entry.ParentId, position), entry.IsAvatar, sequence, full: true);
        }

        private void Apply(TrackedEntity? previous, SceneEntity entity, bool avatar, uint sequence, bool full)
        {
            _entities[entity.LocalId] = new TrackedEntity(entity, avatar, sequence);
            if (previous is null)
            {
                Publish(SceneChange.Added, entity, null, avatar);
                return;
            }

            if (previous.Entity.Position != entity.Position || previous.Entity.ParentLocalId != entity.ParentLocalId)
            {
                Publish(SceneChange.Moved, entity, previous.Entity, avatar);
            }

            if (full)
            {
                Publish(SceneChange.Updated, entity, previous.Entity, avatar);
            }
        }

        private void ObserveKills(Packet packet)
        {
            var body = packet.Body.AsSpan();
            if (body.IsEmpty || body.Length != 1 + body[0] * sizeof(uint))
            {
                return;
            }

            for (var offset = 1; offset < body.Length; offset += sizeof(uint))
            {
                var localId = BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
                if (_entities.TryGetValue(localId, out var prior) && IsNewer(packet.Sequence, prior.Sequence) == false)
                {
                    continue;
                }

                if (_killed.TryGetValue(localId, out var previousKill) && IsNewer(packet.Sequence, previousKill) == false)
                {
                    continue;
                }

                if (_killed.Count >= Capacity && _killed.ContainsKey(localId) == false)
                {
                    _killed.Remove(_killed.Keys.First());
                }

                _killed[localId] = packet.Sequence;
                if (_entities.Remove(localId, out var removed))
                {
                    Publish(SceneChange.Removed, removed.Entity, null, removed.IsAvatar);
                }
            }
        }

        private void Publish(SceneChange change, SceneEntity entity, SceneEntity? previous, bool avatar)
        {
            publish(avatar ? new AvatarChangedEvent(change, entity, previous) : new WorldObjectChangedEvent(change, entity, previous));
        }

        private static bool IsNewer(uint current, uint previous)
        {
            return unchecked((int)(current - previous)) > 0;
        }

        private sealed record TrackedEntity(SceneEntity Entity, bool IsAvatar, uint Sequence);
    }
}
