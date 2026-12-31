using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public enum SceneChange { Added, Moved, Updated, Removed }

    /// <param name="Position">Region-local for unparented entities, parent-relative otherwise. Null when not decoded.</param>
    public sealed record SceneEntity(Guid Id, ulong RegionHandle, uint LocalId, uint ParentLocalId, Vector3? Position)
    {
        /// <summary>Region-local for unparented entities, parent-relative otherwise; null when not decoded.</summary>
        public Quaternion? Rotation { get; init; }

        /// <summary>Region-frame velocity in metres per second from the last update that carried it; renderers dead-reckon with it.</summary>
        public Vector3? Velocity { get; init; }

        /// <summary>Region-frame acceleration from the last update that carried it.</summary>
        public Vector3? Acceleration { get; init; }

        /// <summary>
        /// Angular velocity (rad/s) from the last update that carried it; for avatars this is what
        /// LLVOAvatar::getCharacterAngularVelocity feeds the fly banking motion.
        /// </summary>
        public Vector3? AngularVelocity { get; init; }

        /// <summary>
        /// An avatar's last CollisionPlane (normal xyz, distance w, region frame; all zero when the simulator reports no
        /// contact): the surface LLWorld::resolveStepHeightGlobal grounds the standing feet against.
        /// </summary>
        public Vector4? FootPlane { get; init; }

        /// <summary>Script name-value pairs from NameValuePair or a full ObjectUpdate; avatars use the same store.</summary>
        public IReadOnlyDictionary<string, string>? NameValues { get; init; }
        public IReadOnlyCollection<string>? ReadOnlyNameValues { get; init; }
    }

    public abstract record SceneEntityChangedEvent(SceneChange Change, SceneEntity Entity, SceneEntity? Previous) : ClientEvent;

    public sealed record AvatarChangedEvent(SceneChange Change, SceneEntity Entity, SceneEntity? Previous) : SceneEntityChangedEvent(Change, Entity, Previous);

    public sealed record WorldObjectChangedEvent(SceneChange Change, SceneEntity Entity, SceneEntity? Previous) : SceneEntityChangedEvent(Change, Entity, Previous);

    public sealed record SceneTrackingLimitEvent(ulong RegionHandle, int Capacity) : ClientEvent;

    /// <summary>
    /// The agent changed region (<see cref="RegionHandle"/> is the new one). A teleport drops every tracked entity; a
    /// walking crossing drops only those of regions that are no longer the agent region or one of its neighbours.
    /// </summary>
    public sealed record SceneClearedEvent(ulong RegionHandle) : ClientEvent;

    internal sealed class SceneTracker(Func<Guid> getSelfAgent, Action<ClientEvent> publish)
    {
        private const int Capacity = 32768;
        // Local ids are unique only within one simulator, so each tracked row is keyed with its region handle.
        private readonly Dictionary<(ulong Region, uint LocalId), TrackedEntity> _entities = [];
        private readonly Dictionary<(ulong Region, uint LocalId), uint> _killed = [];
        // Child local ids by (region, parent local id), so KillEntity visits a linkset instead of every entity.
        private readonly Dictionary<(ulong Region, uint ParentLocalId), HashSet<uint>> _children = [];
        // The rows of avatars again, by agent id: other threads read them while packets arrive
        private readonly ConcurrentDictionary<Guid, SceneEntity> _avatars = [];
        private bool _reportedLimit;

        /// <summary>Drops every tracked entity when the agent moves to another region.</summary>
        public void Reset(ulong region)
        {
            _entities.Clear();
            _children.Clear();
            _killed.Clear();
            _avatars.Clear();
            _reportedLimit = false;
            publish(new SceneClearedEvent(region));
        }

        /// <summary>
        /// Drops the tracked entities of regions <paramref name="keep"/> rejects. A walking crossing keeps the destination
        /// and the regions still next to it: their simulators do not resend entities a circuit already received.
        /// </summary>
        public void RetainRegions(ulong region, Func<ulong, bool> keep)
        {
            ForgetRegions(keep);
            publish(new SceneClearedEvent(region));
        }

        /// <summary>The same without a change of region: the circuits of those regions were closed.</summary>
        public void ForgetRegions(Func<ulong, bool> keep)
        {
            RemoveWhere(_entities, keep);
            RemoveWhere(_killed, keep);
            RemoveWhere(_children, keep);
            foreach (var avatar in _avatars)
            {
                if (keep(avatar.Value.RegionHandle) == false)
                {
                    _avatars.TryRemove(avatar);
                }
            }

            _reportedLimit = false;

            static void RemoveWhere<TValue>(Dictionary<(ulong Region, uint LocalId), TValue> table, Func<ulong, bool> keep)
            {
                List<(ulong, uint)>? dropped = null;
                foreach (var key in table.Keys)
                {
                    if (keep(key.Region) == false)
                    {
                        (dropped ??= []).Add(key);
                    }
                }

                if (dropped is not null)
                {
                    foreach (var key in dropped)
                    {
                        table.Remove(key);
                    }
                }
            }
        }
        public void Observe(Packet packet, ulong region, ObjectUpdateRows rows = default)
        {
            switch (packet.Message)
            {
                case MessageId.ObjectUpdate or MessageId.ObjectUpdateCompressed:
                    if (rows.TryGetObjects(packet, region, out var objects))
                    {
                        foreach (var entry in objects)
                        {
                            ObserveFull(region, packet.Sequence, entry);
                        }
                    }

                    break;
                case MessageId.ImprovedTerseObjectUpdate:
                    if (rows.TryGetDeltas(packet, region, out var deltas))
                    {
                        foreach (var delta in deltas)
                        {
                            if (_entities.TryGetValue((region, delta.Id), out var prior) && prior.IsAvatar == delta.IsAvatar
                                && IsNewer(packet.Sequence, prior.Sequence))
                            {
                                Apply(prior, prior.Entity with
                                {
                                    Position = delta.Position,
                                    Rotation = delta.Rotation ?? prior.Entity.Rotation,
                                    Velocity = delta.Velocity ?? prior.Entity.Velocity,
                                    Acceleration = delta.Acceleration ?? prior.Entity.Acceleration,
                                    AngularVelocity = delta.AngularVelocity ?? prior.Entity.AngularVelocity,
                                    FootPlane = delta.FootPlane ?? prior.Entity.FootPlane,
                                }, delta.IsAvatar, packet.Sequence, full: false);
                            }
                        }
                    }

                    break;
                case MessageId.KillObject:
                    ObserveKills(packet, region);
                    break;
            }
        }

        private void ObserveFull(ulong region, uint sequence, SimSceneObject entry)
        {
            var key = (region, entry.LocalId);
            if (entry.Id == Guid.Empty || entry.LocalId == 0)
            {
                return;
            }

            _entities.TryGetValue(key, out var previous);

            if (previous is not null && previous.Entity.Id != entry.Id)
            {
                ForgetAvatar(previous.Entity);
                Publish(SceneChange.Removed, previous.Entity, null, previous.IsAvatar);
                previous = null;
            }

            if (previous is null && _entities.ContainsKey(key) == false && _entities.Count >= Capacity)
            {
                if (_reportedLimit == false)
                {
                    _reportedLimit = true;
                    publish(new SceneTrackingLimitEvent(region, Capacity));
                }

                return;
            }

            _killed.Remove(key);
            var position = entry.Position;
            if (position is null && previous?.Entity.ParentLocalId == entry.ParentId)
            {
                position = previous.Entity.Position;
            }

            var rotation = entry.Rotation ?? previous?.Entity.Rotation;
            if (entry.IsAvatar == true && ClientTraceSwitches.AvatarNameValues)
            {
                // Agent probe: show whether a full avatar update carried FirstName/LastName/Title.
                Console.Error.WriteLine($"[avatar-nv] {entry.Id} {(entry.NameValues is null ? "null" : string.Join('|', entry.NameValues.Select(pair => $"{pair.Key}={pair.Value}")))}");
            }

            // A full ObjectUpdate's NameValue block carries FirstName/LastName/Title for avatars and
            // script name values for objects. An omitted/empty block leaves the tracked pairs intact,
            // matching LLViewerObject::setNameValueList (only called when the field has bytes).
            Apply(previous, new SceneEntity(entry.Id, region, entry.LocalId, entry.ParentId, position)
            {
                Rotation = rotation,
                Velocity = entry.Velocity ?? previous?.Entity.Velocity,
                Acceleration = entry.Acceleration ?? previous?.Entity.Acceleration,
                AngularVelocity = entry.AngularVelocity ?? previous?.Entity.AngularVelocity,
                FootPlane = entry.FootPlane ?? previous?.Entity.FootPlane,
                NameValues = entry.NameValues ?? previous?.Entity.NameValues,
                ReadOnlyNameValues = entry.ReadOnlyNameValues ?? previous?.Entity.ReadOnlyNameValues,
            }, entry.IsAvatar, sequence, full: true);
        }

        private void Apply(TrackedEntity? previous, SceneEntity entity, bool avatar, uint sequence, bool full)
        {
            var key = (entity.RegionHandle, entity.LocalId);
            if (_entities.TryGetValue(key, out var existing) == false || existing.Entity.ParentLocalId != entity.ParentLocalId)
            {
                if (existing is not null)
                {
                    UnindexChild(existing.Entity);
                }

                if (entity.ParentLocalId != 0)
                {
                    var parentKey = (entity.RegionHandle, entity.ParentLocalId);
                    if (_children.TryGetValue(parentKey, out var siblings) == false)
                    {
                        siblings = [];
                        _children[parentKey] = siblings;
                    }

                    siblings.Add(entity.LocalId);
                }
            }

            _entities[key] = new TrackedEntity(entity, avatar, sequence);
            if (avatar == true && entity.Id != Guid.Empty)
            {
                _avatars[entity.Id] = entity;
            }
            else
            {
                ForgetAvatar(entity);
            }

            if (previous is null)
            {
                Publish(SceneChange.Added, entity, null, avatar);
                return;
            }

            if (previous.Entity.Position != entity.Position
                || previous.Entity.Rotation != entity.Rotation
                || previous.Entity.Velocity != entity.Velocity
                || previous.Entity.ParentLocalId != entity.ParentLocalId)
            {
                Publish(SceneChange.Moved, entity, previous.Entity, avatar);
            }

            if (full)
            {
                Publish(SceneChange.Updated, entity, previous.Entity, avatar);
            }
        }

        private void ObserveKills(Packet packet, ulong region)
        {
            var body = packet.Body.AsSpan();
            if (body.IsEmpty || body.Length != 1 + body[0] * sizeof(uint))
            {
                return;
            }

            for (var offset = 1; offset < body.Length; offset += sizeof(uint))
            {
                var localId = BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
                var key = (region, localId);
                if (_entities.TryGetValue(key, out var self) && self.IsAvatar == true
                    && self.Entity.Id == getSelfAgent() && self.Entity.Id != Guid.Empty)
                {
                    // LLViewerObjectList::killObject ignores the agent's own avatar row.
                    continue;
                }

                if (_killed.Count >= Capacity && _killed.ContainsKey(key) == false)
                {
                    _killed.Remove(_killed.Keys.First());
                }

                KillEntity(region, localId, packet.Sequence);
            }
        }

        /// <summary>
        /// Mirrors LLViewerObject::markDead: child prims die recursively, while seated avatars are unparented and
        /// stay in the scene. KillObject is applied in arrival order with no sequence filter.
        /// </summary>
        private void KillEntity(ulong region, uint localId, uint sequence)
        {
            var children = Array.Empty<TrackedEntity>();
            if (_children.TryGetValue((region, localId), out var childIds) == true && childIds.Count > 0)
            {
                children = new TrackedEntity[childIds.Count];
                var count = 0;
                foreach (var childId in childIds)
                {
                    if (_entities.TryGetValue((region, childId), out var tracked) == true)
                    {
                        children[count++] = tracked;
                    }
                }

                Array.Resize(ref children, count);
            }

            foreach (var child in children)
            {
                if (child.IsAvatar == true)
                {
                    Apply(child, child.Entity with { ParentLocalId = 0 }, avatar: true, sequence, full: true);
                }
                else
                {
                    KillEntity(region, child.Entity.LocalId, sequence);
                }
            }

            var key = (region, localId);
            _killed[key] = sequence;
            if (_entities.Remove(key, out var removed) == true)
            {
                UnindexChild(removed.Entity);
                ForgetAvatar(removed.Entity);
                Publish(SceneChange.Removed, removed.Entity, null, removed.IsAvatar);
            }
        }

        /// <summary>
        /// Applies NameValuePair/RemoveNameValuePair to a tracked avatar entity. ObjectController skips avatars,
        /// while the viewer applies name-values to every viewer object (llviewermessage.cpp:4402-4426).
        /// </summary>
        /// <summary>The tracked avatar's name-value pairs; the viewer reads FirstName/LastName from them for callers.</summary>
        internal bool TryGetAvatarNameValues(Guid id, out IReadOnlyDictionary<string, string>? nameValues)
        {
            nameValues = _avatars.TryGetValue(id, out var entity) ? entity.NameValues : null;
            return nameValues is not null;
        }

        internal bool ApplyNameValues(Guid id, IReadOnlyList<string> pairs, bool remove)
        {
            if (_avatars.TryGetValue(id, out var avatar) == false || _entities.TryGetValue((avatar.RegionHandle, avatar.LocalId), out var tracked) == false)
            {
                return false;
            }

            var values = tracked.Entity.NameValues is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(tracked.Entity.NameValues, StringComparer.Ordinal);
            var readOnly = tracked.Entity.ReadOnlyNameValues is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(tracked.Entity.ReadOnlyNameValues, StringComparer.Ordinal);
            var changed = false;
            foreach (var pair in pairs)
            {
                if (remove == true)
                {
                    var name = pair.TrimEnd('\0');
                    if (values.Remove(name) == true)
                    {
                        readOnly.Remove(name);
                        changed = true;
                    }

                    continue;
                }

                if (SimMessages.TryParseNameValuePair(pair, out var name2, out var value, out var isReadOnly) == false
                    || (values.ContainsKey(name2) == true && readOnly.Contains(name2) == true))
                {
                    continue;
                }

                values[name2] = value;
                if (isReadOnly == true)
                {
                    readOnly.Add(name2);
                }
                else
                {
                    readOnly.Remove(name2);
                }

                changed = true;
            }

            if (changed == false)
            {
                return false;
            }

            var entity = tracked.Entity with
            {
                NameValues = values,
                ReadOnlyNameValues = readOnly.Count > 0 ? readOnly : null,
            };
            Apply(tracked, entity, avatar: true, tracked.Sequence, full: true);
            return true;
        }

        /// <summary>True when the scene tracker has observed an avatar row for this agent id.</summary>
        public bool IsKnownAvatar(Guid id)
        {
            return id != Guid.Empty && _avatars.ContainsKey(id);
        }

        /// <summary>Returns a tracked avatar row, which carries its region handle and region-local position.</summary>
        internal bool TryGetAvatar(Guid id, out SceneEntity entity)
        {
            return _avatars.TryGetValue(id, out entity!);
        }

        /// <summary>The avatar with a local id of a region: the wearer of what is parented to it.</summary>
        internal SceneEntity? FindAvatarByLocalId(ulong region, uint localId)
        {
            foreach (var avatar in _avatars)
            {
                if (localId != 0 && avatar.Value.LocalId == localId && avatar.Value.RegionHandle == region)
                {
                    return avatar.Value;
                }
            }

            return null;
        }

        /// <summary>Every tracked avatar, the agent's own included.</summary>
        internal IReadOnlyList<SceneEntity> GetAvatars()
        {
            return [.. _avatars.Values];
        }

        /// <summary>An avatar that is known somewhere else already keeps that row.</summary>
        private void ForgetAvatar(SceneEntity entity)
        {
            if (_avatars.TryGetValue(entity.Id, out var known) && known.RegionHandle == entity.RegionHandle && known.LocalId == entity.LocalId)
            {
                _avatars.TryRemove(entity.Id, out _);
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

        private void UnindexChild(SceneEntity entity)
        {
            if (entity.ParentLocalId == 0)
            {
                return;
            }

            var parentKey = (entity.RegionHandle, entity.ParentLocalId);
            if (_children.TryGetValue(parentKey, out var siblings) == true && siblings.Remove(entity.LocalId) == true && siblings.Count == 0)
            {
                _children.Remove(parentKey);
            }
        }

        private sealed record TrackedEntity(SceneEntity Entity, bool IsAvatar, uint Sequence);
    }
}
