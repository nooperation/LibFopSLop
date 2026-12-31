using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ObjectController(
        Func<LoginData> login,
        Func<Guid> activeGroup,
        CancellationToken sessionToken,
        TimeProvider time,
        Func<MessageId, byte[], CancellationToken, Task> send,
        Func<ulong, MessageId, byte[], bool, CancellationToken, Task> sendToRegion,
        Action<ClientEvent> publish,
        Func<Guid, CancellationToken, Task<ObjectPhysicsSnapshot?>>? readPhysics = null,
        Func<Guid>? trash = null,
        Func<Guid, ulong>? groupPowers = null,
        Action<Guid>? objectRemoved = null,
        IObjectCacheStore? objectCache = null,
        Func<uint>? avatarLocalId = null)
    {
        private readonly Func<uint>? _avatarLocalId = avatarLocalId;
        /// <summary>lltoolplacer.cpp:255-291 sets a 90-degree Y rotation for sphere, torus, tube and ring presets.</summary>
        private static Quaternion DefaultCreationRotation(PrimitiveKind kind)
        {
            return kind is PrimitiveKind.Sphere or PrimitiveKind.Torus or PrimitiveKind.Tube or PrimitiveKind.Ring
                ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)
                : Quaternion.Identity;
        }

        private readonly Func<Guid>? _trash = trash;
        private readonly Func<Guid, ulong>? _groupPowers = groupPowers;
        private readonly Action<Guid>? _objectRemoved = objectRemoved;
        private const ulong GroupPowerObjectManipulate = 1UL << 38;
        private const byte MaterialTypeMask = 0x0F;
        private const byte MaterialFlagsMask = 0xF0;
        private const int MaximumCachedRequests = 4096;
        private const int MaximumCachedRequestBatch = 255;
        private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(20);
        private static readonly Dictionary<PrimitiveKind, SimPrimitiveShape> s_shapes = new()
        {
            [PrimitiveKind.Cube] = new SimPrimitiveShape(),
            [PrimitiveKind.Cylinder] = new SimPrimitiveShape { ProfileCurve = 0 },
            [PrimitiveKind.Sphere] = new SimPrimitiveShape { PathCurve = 0x20, ProfileCurve = 5 },
            [PrimitiveKind.Torus] = new SimPrimitiveShape { PathCurve = 0x20, ProfileCurve = 0, PathScaleY = 175 },
            // The remaining presets mirror the create tool's LL_PCODE_* cases (lltoolplacer.cpp:250-400) and the
            // object panel's Tube/Ring profiles (llpanelobject.cpp:1296-1318). PathEnd/ProfileEnd use the same
            // zero encoding as the four basic presets above; the viewer decodes it back to a full cut.
            // The viewer's S cut is the profile cut and T is the path cut (llvolume.h:633-636); cut quanta are
            // 0.00002 with end encoded as 50000 - cut, so 0.25..0.75 is begin 12500 and end 12500.
            [PrimitiveKind.Prism] = new SimPrimitiveShape { PathScaleX = 200, PathShearX = unchecked((byte)(sbyte)-50) },
            [PrimitiveKind.Pyramid] = new SimPrimitiveShape { PathScaleX = 200, PathScaleY = 200 },
            [PrimitiveKind.Tetrahedron] = new SimPrimitiveShape { ProfileCurve = 3, PathScaleX = 200, PathScaleY = 200 },
            [PrimitiveKind.CylinderHemi] = new SimPrimitiveShape { ProfileCurve = 0, ProfileBegin = 12500, ProfileEnd = 12500 },
            [PrimitiveKind.Cone] = new SimPrimitiveShape { ProfileCurve = 0, PathScaleX = 200, PathScaleY = 200 },
            [PrimitiveKind.ConeHemi] = new SimPrimitiveShape { ProfileCurve = 0, ProfileBegin = 12500, ProfileEnd = 12500, PathScaleX = 200, PathScaleY = 200 },
            [PrimitiveKind.SphereHemi] = new SimPrimitiveShape { PathCurve = 0x20, ProfileCurve = 5, PathEnd = 25000 },
            [PrimitiveKind.Tube] = new SimPrimitiveShape { PathCurve = 0x20, ProfileCurve = 1, PathScaleY = 175 },
            [PrimitiveKind.Ring] = new SimPrimitiveShape { PathCurve = 0x20, ProfileCurve = 3, PathScaleY = 175 },
        };
        private readonly Lock _gate = new();
        private readonly SemaphoreSlim _mutations = new(1, 1);
        private readonly LinkOrder _linkOrder = new();
        private readonly Dictionary<Guid, WorldObjectSnapshot> _objects = [];
        // Local ids are unique only within one simulator, exactly as the viewer's per-region object list treats them.
        private readonly Dictionary<(ulong Region, uint LocalId), Guid> _localIds = [];
        // Children by (region, parent local id), kept in step with _objects by SetObject/Remove so removing
        // a linkset touches only its prims instead of scanning every object in every region.
        private readonly Dictionary<(ulong Region, uint ParentLocalId), HashSet<Guid>> _childIds = [];
        private readonly Dictionary<(ulong Region, uint LocalId), uint> _terseSequences = [];
        private readonly Dictionary<Guid, TaskCompletionSource<WorldObjectSnapshot>> _states = [];
        private readonly Dictionary<Guid, TaskCompletionSource<ObjectProperties>> _reads = [];
        private readonly Dictionary<Guid, TaskCompletionSource> _deletes = [];
        private readonly HashSet<Guid> _selection = [];
        private readonly Dictionary<Guid, uint> _propertySequences = [];
        private readonly Dictionary<(ulong Region, uint LocalId), uint> _crcs = [];
        private readonly Dictionary<Guid, byte[]> _textureEntries = [];
        private readonly Dictionary<Guid, string> _mediaUrls = [];
        // Outstanding ObjectUpdateCached misses with their miss type and the TimeProvider timestamp of the last request.
        // A row still unanswered after s_cachedRequestRetry is requested again; when the table is full the oldest
        // entries are evicted instead of abandoning the rest of the probe packet.
        private readonly Dictionary<(ulong Region, uint LocalId), (byte MissType, long Requested)> _cachedRequests = [];
        private static readonly TimeSpan s_cachedRequestRetry = TimeSpan.FromSeconds(5);
        // Writers that publish (Observe, ApplyNameValues) take _publishOrder first, change state and collect their
        // events under _gate, then release _gate and deliver the events while still holding _publishOrder. Events
        // therefore leave in exactly the order the state changes were applied, but subscribers are never notified
        // while _gate (which the UI and render threads take to query objects) is held. Lock order: _publishOrder → _gate.
        private readonly Lock _publishOrder = new();
        // Notifications collected under _gate; only DeliverPending (holding _publishOrder) swaps and drains it.
        private List<PendingNotification> _pending = [];
        private List<PendingNotification>? _spareNotifications;
        private TaskCompletionSource<WorldObjectSnapshot>? _created;
        private Vector3 _creationRayStart;
        private Vector3 _creationRayEnd;
        private ulong _creationRegion;
        private bool _creationRequireSelected = true;
        private long _objectCacheHits;
        private long _objectCacheMisses;
        private long _cachedRowsReceived;
        private long _objectMaterialReceived;
        private long _objectShapeReceived;

        internal long ObjectCacheHits => Interlocked.Read(ref _objectCacheHits);

        /// <summary>
        /// Called with the region and local id of an object restored from the persistent cache, before
        /// its Added event is queued, so per-object extras stored with the row (GLTF material overrides,
        /// LLViewerRegion::applyCacheMiscExtras) are in place when consumers see the object.
        /// </summary>
        internal Action<ulong, uint>? CachedObjectRestored { get; set; }

        private const int MostStrangersAsked = 500;
        private static readonly TimeSpan s_rightsDelay = TimeSpan.FromSeconds(2);

        // Owners who changed whether the agent may edit their objects, with the objects asked for again since
        private readonly Dictionary<Guid, HashSet<Guid>> _changedOwners = [];

        /// <summary>
        /// A resident gave or took the right to edit their objects. What an object says about it comes only with a full update,
        /// so each of theirs is asked for again: those whose owner is known and, as it may be theirs, the nearest objects whose owner
        /// is not known; the others when their properties come
        /// (<c>LLViewerObject::markObjectsForUpdate</c>, llselectmgr.cpp processObjectProperties).
        /// </summary>
        internal async Task RefreshObjectsOfAsync(Guid ownerId)
        {
            try
            {
                // Asked at once, the simulator still answers with what was allowed before
                await Task.Delay(s_rightsDelay, time, sessionToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            (ulong Region, uint LocalId, byte CacheMissType)[] known;
            lock (_gate)
            {
                var asked = new HashSet<Guid>();
                _changedOwners[ownerId] = asked;
                var here = _objects.GetValueOrDefault(login().Agent);
                if (here is { ParentLocalId: not 0 } && _localIds.TryGetValue((here.RegionHandle, here.ParentLocalId), out var seat))
                {
                    here = _objects.GetValueOrDefault(seat);
                }

                const byte Prim = 9;
                var strangers = _objects.Values
                    .Where(item => item.Properties is null && item.ParentLocalId == 0 && item.Pcode == Prim
                        && (item.Flags & ObjectFlags.OwnedByYou) == 0 && (here is null || item.RegionHandle == here.RegionHandle))
                    .OrderBy(item => Vector3.DistanceSquared(item.Position ?? default, here?.Position ?? default))
                    .Take(MostStrangersAsked);
                known = [.. _objects.Values
                    .Where(item => item.Properties?.OwnerId == ownerId)
                    .Concat(strangers)
                    .Where(item => asked.Add(item.Id))
                    .Select(static item => (item.RegionHandle, item.LocalId, (byte)0))];
            }

            foreach (var region in known.GroupBy(static item => item.Region))
            {
                _ = RequestCachedObjectsAsync(region.Key, [.. region.Select(static item => (item.LocalId, item.CacheMissType))]);
            }
        }

        /// <summary>A root attachment of the agent's own avatar left the object store (detached, dropped, or its region went).</summary>
        internal Action<WorldObjectSnapshot>? OwnAttachmentRemoved { get; set; }

        internal long ObjectCacheMisses => Interlocked.Read(ref _objectCacheMisses);

        /// <summary>ObjectUpdateCached rows the simulator probed, including rows for objects already in memory.</summary>
        internal long CachedRowsReceived => Interlocked.Read(ref _cachedRowsReceived);

        /// <summary>Object-property messages the simulator sent that this client does not apply yet.</summary>
        internal UnhandledObjectMessages UnhandledMessages => new(
            Interlocked.Read(ref _objectMaterialReceived),
            Interlocked.Read(ref _objectShapeReceived));

        internal void CountUnhandled(MessageId message)
        {
            switch (message)
            {
                case MessageId.ObjectMaterial:
                    Interlocked.Increment(ref _objectMaterialReceived);
                    break;
                case MessageId.ObjectShape:
                    Interlocked.Increment(ref _objectShapeReceived);
                    break;
            }
        }

        /// <summary>
        /// An adjacent crossing: objects, local ids, CRCs and texture entries stay valid (all keyed by region), but the
        /// new circuits restart packet sequences and pending cache requests went to the closed circuits.
        /// </summary>
        internal void ResetCircuitScopedState()
        {
            lock (_gate)
            {
                _terseSequences.Clear();
                _propertySequences.Clear();
                _cachedRequests.Clear();
                _selection.Clear();
            }

            // Requests in flight went out on the closed circuits.
            foreach (var state in _states.Values)
            {
                state.TrySetException(new ObjectException("RegionChanged"));
            }

            _states.Clear();
            _reads.Clear();
            _deletes.Clear();
        }

        /// <summary>
        /// Forgets the objects of regions that are no longer near, whose circuits are closed. Without it each region walked
        /// through stayed in memory. What the agent wears stays: it comes along. The packet numbers go too: a circuit opened
        /// to the region later starts over, and its updates would pass for older ones. Returns what was forgotten.
        /// </summary>
        internal (ulong Region, uint LocalId)[] RetainRegions(Func<ulong, bool> keep)
        {
            lock (_gate)
            {
                var agent = login().Agent;
                WorldObjectSnapshot[] dropped = [.. _objects.Values.Where(state => keep(state.RegionHandle) == false && IsWornByAgent(RootOf(state)) == false)];
                foreach (var state in dropped)
                {
                    var key = (state.RegionHandle, state.LocalId);
                    UnindexChild(state.Id, state);
                    _objects.Remove(state.Id);
                    _localIds.Remove(key);
                    _crcs.Remove(key);
                    _terseSequences.Remove(key);
                    _propertySequences.Remove(state.Id);
                    _textureEntries.Remove(state.Id);
                    _mediaUrls.Remove(state.Id);
                    _objectRemoved?.Invoke(state.Id);
                }

                // Asked for on the closed circuits: no answer comes
                foreach (var key in _cachedRequests.Keys.Where(key => keep(key.Region) == false).ToArray())
                {
                    _cachedRequests.Remove(key);
                }

                return [.. dropped.Select(static state => (state.RegionHandle, state.LocalId))];

                bool IsWornByAgent(WorldObjectSnapshot root) => root.Id == agent || IsOwnRootAttachment(root);
            }
        }

        /// <summary>Asks the region for those of these objects that it has not told of. One that is gone gets no answer.</summary>
        internal void RequestUnknown(ulong region, IEnumerable<uint> localIds)
        {
            (uint LocalId, byte CacheMissType)[] unknown;
            lock (_gate)
            {
                unknown = [.. localIds.Where(localId => _localIds.ContainsKey((region, localId)) == false && _cachedRequests.ContainsKey((region, localId)) == false)
                    .Select(static localId => (localId, (byte)0))];
            }

            if (unknown.Length > 0)
            {
                _ = RequestCachedObjectsAsync(region, unknown);
            }
        }

        /// <summary>The packet numbers noted for a region's objects are of a circuit that is closed; another one starts over.</summary>
        internal void ForgetPacketNumbers(ulong region)
        {
            lock (_gate)
            {
                foreach (var (key, id) in _localIds)
                {
                    if (key.Region == region)
                    {
                        _terseSequences.Remove(key);
                        _propertySequences.Remove(id);
                    }
                }

                foreach (var key in _cachedRequests.Keys.Where(key => key.Region == region).ToArray())
                {
                    _cachedRequests.Remove(key);
                }
            }
        }

        /// <summary>One object of a region the agent left, with the CRC that says which version of it this is.</summary>
        internal readonly record struct DepartedObject(WorldObjectSnapshot Snapshot, uint Crc);

        /// <summary>
        /// The region's own objects, linkset roots before their children. Worn objects are left out: they belong to
        /// avatars, which a simulator always describes again.
        /// </summary>
        internal DepartedObject[] CopyRegionObjects(ulong region)
        {
            var roots = new List<DepartedObject>();
            var children = new List<DepartedObject>();
            lock (_gate)
            {
                foreach (var ((objectRegion, localId), id) in _localIds)
                {
                    if (objectRegion != region
                        || _crcs.TryGetValue((region, localId), out var crc) == false
                        || _objects.TryGetValue(id, out var snapshot) == false
                        || RootOf(snapshot).ParentLocalId != 0)
                    {
                        continue;
                    }

                    (snapshot.ParentLocalId == 0 ? roots : children).Add(new DepartedObject(snapshot, crc));
                }
            }

            return [.. roots, .. children];
        }

        /// <summary>Puts back a region's objects after <see cref="Reset"/>, as if each had just been confirmed from the cache.</summary>
        internal void RestoreRegionObjects(ulong region, IReadOnlyList<DepartedObject> departed)
        {
            lock (_publishOrder)
            {
                try
                {
                    lock (_gate)
                    {
                        foreach (var (snapshot, crc) in departed)
                        {
                            var key = (region, snapshot.LocalId);
                            if (_localIds.ContainsKey(key) == false && _objects.ContainsKey(snapshot.Id) == false)
                            {
                                RestoreLocked(key, crc, snapshot);
                            }
                        }
                    }
                }
                finally
                {
                    DeliverPending();
                }
            }
        }

        private void RestoreLocked((ulong Region, uint LocalId) key, uint crc, WorldObjectSnapshot restored)
        {
            _localIds[key] = restored.Id;
            _crcs[key] = crc;
            _cachedRequests.Remove(key);
            SetObject(restored.Id, restored);
            if (restored.TextureEntry is { Length: > 0 } textureEntry)
            {
                _textureEntries[restored.Id] = textureEntry;
            }

            if (string.IsNullOrEmpty(restored.MediaUrl) == false)
            {
                _mediaUrls[restored.Id] = restored.MediaUrl;
            }
            else
            {
                _mediaUrls.Remove(restored.Id);
            }

            CachedObjectRestored?.Invoke(key.Region, key.LocalId);
            Enqueue(new ObjectChangedEvent(SceneChange.Added, restored));
        }

        internal void Reset()
        {
            lock (_gate)
            {
                _objects.Clear();
                _childIds.Clear();
                // LLUDP packet sequences and local IDs restart per circuit; stale tables would reject or
                // misapply the new region's first updates.
                _localIds.Clear();
                _terseSequences.Clear();
                _propertySequences.Clear();
                _cachedRequests.Clear();
                _crcs.Clear();
                _textureEntries.Clear();
                _mediaUrls.Clear();
                _selection.Clear();
            }

            foreach (var state in _states.Values)
            {
                state.TrySetException(new ObjectException("RegionChanged"));
            }

            _states.Clear();
            _reads.Clear();
            _deletes.Clear();
        }
        public IReadOnlyList<WorldObjectSnapshot> GetObserved()
        {
            lock (_gate)
            {
                return _objects.Values.ToArray();
            }
        }

        /// <summary>The observed objects parented directly to one local id of a region, without copying the table.</summary>
        internal List<WorldObjectSnapshot> GetChildrenOf(ulong regionHandle, uint parentLocalId)
        {
            var children = new List<WorldObjectSnapshot>();
            if (parentLocalId == 0)
            {
                return children;
            }

            lock (_gate)
            {
                foreach (var candidate in _objects.Values)
                {
                    if (candidate.ParentLocalId == parentLocalId && candidate.RegionHandle == regionHandle)
                    {
                        children.Add(candidate);
                    }
                }
            }

            return children;
        }

        /// <summary>Puts the children of a root, given by rising local id, in link order.</summary>
        internal Guid[] SortByLink(Guid rootId, IReadOnlyList<Guid> children) => _linkOrder.Sort(rootId, children);

        /// <summary>The parts linked to a root in link order, without avatars that sit on it.</summary>
        internal List<WorldObjectSnapshot> GetLinkedParts(WorldObjectSnapshot root)
        {
            var parts = GetChildrenOf(root.RegionHandle, root.LocalId)
                .Where(static part => part.Pcode != 47)
                .OrderBy(static part => part.LocalId)
                .ToDictionary(static part => part.Id);
            return _linkOrder.Sort(root.Id, [.. parts.Keys]).Select(id => parts[id]).ToList();
        }

        internal bool TryGetRegionHandle(Guid id, out ulong regionHandle)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(id, out var found))
                {
                    regionHandle = found.RegionHandle;
                    return true;
                }
            }

            regionHandle = 0;
            return false;
        }

        internal IReadOnlyList<Guid> SelectedIds
        {
            get
            {
                lock (_gate)
                {
                    return _selection.ToArray();
                }
            }
        }

        private bool IsExplicitlySelected(Guid id)
        {
            lock (_gate)
            {
                return _selection.Contains(id);
            }
        }

        public async Task<IReadOnlyList<ObjectProperties>> SelectAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            using var deadline = new CancellationTokenSource(s_timeout, time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
            var states = new WorldObjectSnapshot[ids.Count];
            var reads = new TaskCompletionSource<ObjectProperties>[ids.Count];
            for (var index = 0; index < ids.Count; index++)
            {
                states[index] = Find(ids[index]);
                reads[index] = new TaskCompletionSource<ObjectProperties>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            await EnterReadsAsync(ids, reads, linked.Token).ConfigureAwait(false);
            try
            {
                var agent = login();
                foreach (var region in Enumerable.Range(0, states.Length).GroupBy(index => states[index].RegionHandle))
                {
                    foreach (var batch in region.Chunk(254))
                    {
                        await sendToRegion(region.Key, MessageId.ObjectSelect,
                            SimMessages.ObjectIds(agent.Agent, agent.Session, batch.Select(index => states[index].LocalId).ToArray()),
                            true, stop.Token).ConfigureAwait(false);
                    }
                }

                var properties = new ObjectProperties[ids.Count];
                for (var index = 0; index < properties.Length; index++)
                {
                    properties[index] = await reads[index].Task.WaitAsync(stop.Token).ConfigureAwait(false);
                }
                lock (_gate)
                {
                    foreach (var id in ids)
                    {
                        _selection.Add(id);
                    }
                }
                publish(new ObjectSelectionChangedEvent(Array.AsReadOnly(ids.ToArray())));
                return Array.AsReadOnly(properties);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
            {
                throw new ObjectException("ObjectPropertiesTimeout", ids[0]);
            }
            finally
            {
                for (var index = 0; index < ids.Count; index++)
                {
                    LeaveRead(ids[index], reads[index]);
                }
            }
        }

        /// <summary>
        /// Selects and at once deselects the objects, which makes the simulator send their properties. The answers arrive as
        /// updates of the observed objects. Objects that are selected or being read already are left alone.
        /// </summary>
        public async Task<int> RequestPropertiesAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            var states = new List<WorldObjectSnapshot>(ids.Count);
            lock (_gate)
            {
                foreach (var id in ids)
                {
                    if (_selection.Contains(id) == false && _reads.ContainsKey(id) == false && _objects.TryGetValue(id, out var state))
                    {
                        states.Add(state);
                    }
                }
            }

            var agent = login();
            foreach (var region in states.GroupBy(static state => state.RegionHandle))
            {
                foreach (var batch in region.Chunk(254))
                {
                    var localIds = batch.Select(static state => state.LocalId).ToArray();
                    foreach (var message in (MessageId[])[MessageId.ObjectSelect, MessageId.ObjectDeselect])
                    {
                        await sendToRegion(region.Key, message, SimMessages.ObjectIds(agent.Agent, agent.Session, localIds), true, linked.Token).ConfigureAwait(false);
                    }
                }
            }

            return states.Count;
        }

        public async Task DeselectAsync(IReadOnlyList<Guid>? ids, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            List<Guid> targets;
            lock (_gate)
            {
                targets = ids is null ? _selection.Where(_objects.ContainsKey).ToList() : ids.Where(id => _selection.Contains(id)).ToList();
            }
            if (targets.Count == 0)
            {
                return;
            }

            var states = new List<WorldObjectSnapshot>(targets.Count);
            foreach (var id in targets)
            {
                if (TryGetObserved(id, out var state) == true)
                {
                    states.Add(state);
                }
            }
            var agent = login();
            foreach (var region in states.GroupBy(state => state.RegionHandle))
            {
                foreach (var batch in region.Chunk(254))
                {
                    await sendToRegion(region.Key, MessageId.ObjectDeselect,
                        SimMessages.ObjectIds(agent.Agent, agent.Session, batch.Select(state => state.LocalId).ToArray()),
                        true, linked.Token).ConfigureAwait(false);
                }
            }
            lock (_gate)
            {
                foreach (var id in targets)
                {
                    _selection.Remove(id);
                }
            }
            publish(new ObjectSelectionChangedEvent(SelectedIds));
        }

        internal bool Deselect(Guid id)
        {
            bool changed;
            lock (_gate)
            {
                changed = _selection.Remove(id);
            }

            if (changed == true)
            {
                publish(new ObjectSelectionChangedEvent(SelectedIds));
            }

            return changed;
        }

        internal bool TryGetObjectByLocalId(ulong regionHandle, uint localId, out WorldObjectSnapshot found)
        {
            lock (_gate)
            {
                if (_localIds.TryGetValue((regionHandle, localId), out var id) == true && _objects.TryGetValue(id, out found!))
                {
                    return true;
                }
            }

            found = null!;
            return false;
        }

        public async Task<WorldObjectSnapshot> CreateAsync(ObjectCreation creation, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var rayStart = creation.RayStart ?? creation.Position + new Vector3(0, 0, 1);
                var shape = s_shapes[creation.Kind];
                var group = creation.GroupId != Guid.Empty ? creation.GroupId : activeGroup();
                var rotation = creation.Rotation ?? DefaultCreationRotation(creation.Kind);
                return await CreateCoreAsync("Create", MessageId.ObjectAdd, creation.RegionHandle, rayStart, creation.Position,
                    agent => SimMessages.AddObject(
                        agent.Agent,
                        agent.Session,
                        group,
                        rayStart,
                        creation.Position,
                        creation.Placement == ObjectPlacement.SurfacePoint,
                        creation.Scale,
                        rotation,
                        (byte)creation.Material,
                        shape,
                        creation.RayTargetId),
                    null, null, null, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        /// <summary>The active group unless another is named (gAgent.getGroupID, lltooldraganddrop.cpp:1935); group land asks for it.</summary>
        private Guid GroupOf(InventoryObjectPlacement placement) => placement.GroupId != Guid.Empty ? placement.GroupId : activeGroup();

        /// <summary>
        /// "Can't rez object: ..." or "... at ... because the owner of this land does not allow it": nothing will come, so
        /// whoever waits for it is told at once.
        /// </summary>
        internal void NoteAlert(string message)
        {
            if (message.Contains("rez object", StringComparison.OrdinalIgnoreCase) == false)
            {
                return;
            }

            lock (_gate)
            {
                _rezTogetherRefused = _createdTogether is { Count: 0 };
                _created?.TrySetException(new ObjectException("ObjectRezRefused"));
            }
        }

        internal Task<WorldObjectSnapshot> RezInventoryWithinMutationAsync(SimInventoryItem item, InventoryObjectPlacement placement, bool removeItem, CancellationToken token, bool verifyCreator = true)
        {
            var start = placement.RayStart ?? placement.Position + new Vector3(0, 0, 1);
            var bypass = placement.Placement == ObjectPlacement.SurfacePoint;
            var end = bypass == true ? placement.Position : 2 * placement.Position - start;
            return CreateCoreAsync("RezInventory", MessageId.RezObject, placement.RegionHandle, start, placement.Position,
                agent => SimMessages.RezInventoryObject(agent.Agent, agent.Session, GroupOf(placement), start, end, bypass, item, placement.RayTargetId, removeItem, placement.SelectOnRez),
                item.CreatorId, item.ItemId, item.Name, token, requireCreateSelected: placement.SelectOnRez, verifyCreator: verifyCreator);
        }

        /// <summary>Rezzes a task-inventory item, setting FromTaskID so the copy is saved back into the source object.</summary>
        internal Task<WorldObjectSnapshot> RezTaskInventoryWithinMutationAsync(Guid sourceObjectId, SimInventoryItem item, InventoryObjectPlacement placement, CancellationToken token)
        {
            var start = placement.RayStart ?? placement.Position + new Vector3(0, 0, 1);
            var bypass = placement.Placement == ObjectPlacement.SurfacePoint;
            var end = bypass == true ? placement.Position : 2 * placement.Position - start;
            return CreateCoreAsync("RezTaskInventory", MessageId.RezObject, placement.RegionHandle, start, placement.Position,
                agent => SimMessages.RezInventoryObject(
                    agent.Agent,
                    agent.Session,
                    GroupOf(placement),
                    start,
                    end,
                    bypass,
                    item,
                    placement.RayTargetId,
                    removeItem: false,
                    rezSelected: placement.SelectOnRez,
                    fromTaskId: sourceObjectId),
                item.CreatorId, item.ItemId, item.Name, token, requireCreateSelected: placement.SelectOnRez);
        }

        /// <summary>
        /// Rezzes an object embedded in a notecard; the embedded item's permission slam travels in RezData and the
        /// notecard/containing object are named in NotecardData (lltooldraganddrop.cpp:1925-1978).
        /// </summary>
        internal Task<WorldObjectSnapshot> RezFromNotecardWithinMutationAsync(
            Guid notecardItemId,
            Guid objectId,
            Guid itemId,
            uint itemFlags,
            uint groupMask,
            uint everyoneMask,
            uint nextOwnerMask,
            InventoryObjectPlacement placement,
            CancellationToken token)
        {
            var start = placement.RayStart ?? placement.Position + new Vector3(0, 0, 1);
            var bypass = placement.Placement == ObjectPlacement.SurfacePoint;
            var end = bypass == true ? placement.Position : 2 * placement.Position - start;
            return CreateCoreAsync("RezFromNotecard", MessageId.RezObjectFromNotecard, placement.RegionHandle, start, placement.Position,
                agent => SimMessages.RezObjectFromNotecard(
                    agent.Agent,
                    agent.Session,
                    GroupOf(placement),
                    start,
                    end,
                    bypass,
                    placement.SelectOnRez,
                    removeItem: false,
                    notecardItemId,
                    objectId,
                    itemId,
                    itemFlags,
                    groupMask,
                    everyoneMask,
                    nextOwnerMask,
                    placement.RayTargetId),
                null, itemId, null, token, requireCreateSelected: placement.SelectOnRez);
        }

        private async Task<WorldObjectSnapshot> CreateCoreAsync(
            string operation,
            MessageId message,
            ulong regionHandle,
            Vector3 rayStart,
            Vector3 rayEnd,
            Func<LoginData, byte[]> encode,
            Guid? expectedCreator,
            Guid? inventoryItemId,
            string? expectedName,
            CancellationToken token,
            bool requireCreateSelected = true,
            bool verifyCreator = true)
        {
            var received = new TaskCompletionSource<WorldObjectSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            Guid? createdId = null;
            try
            {
                lock (_gate)
                {
                    _creationRayStart = rayStart;
                    _creationRayEnd = rayEnd;
                    _creationRegion = regionHandle;
                    _creationRequireSelected = requireCreateSelected;
                    _created = received;
                }

                var agent = login();
                await sendToRegion(regionHandle, message, encode(agent), true, token).ConfigureAwait(false);
                var observed = await received.Task.WaitAsync(s_timeout, time, token).ConfigureAwait(false);
                createdId = observed.Id;
                var properties = await GetPropertiesAsync(observed.Id, token).ConfigureAwait(false);
                if (properties.OwnerId != agent.Agent
                    || (verifyCreator == true && properties.CreatorId != (expectedCreator ?? agent.Agent)))
                {
                    throw new ObjectException("CreatedObjectOwnershipMismatch", observed.Id);
                }
                if (expectedName is not null && properties.Name != expectedName)
                {
                    throw new ObjectException("InventoryRezObjectNameMismatch", observed.Id);
                }
                if (inventoryItemId is { } itemId && properties.ItemId != Guid.Empty && properties.ItemId != itemId)
                {
                    throw new ObjectException("InventoryRezObjectReferenceMismatch", observed.Id);
                }

                return Find(observed.Id);
            }
            catch (TimeoutException)
            {
                if (operation == "Create")
                {
                    publish(new ObjectOperationUnconfirmedEvent(operation, createdId, "ObjectCreationTimeout"));
                }
                throw new ObjectException("ObjectCreationTimeout", createdId);
            }
            finally
            {
                lock (_gate)
                {
                    _created = null;
                }
            }
        }

        /// <summary>
        /// Sends DeRezObject for owned roots in one region with a shared transaction id. The viewer packs up to 250 roots
        /// per packet and emits PacketCount/PacketNumber pairs; children are not sent because the UI derezzes roots.
        /// </summary>
        public async Task<Guid> DeRezAsync(IReadOnlyList<Guid> objectIds, ObjectDeRezDestination destination, Guid groupId, Guid destinationId, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count == 0)
            {
                throw new ArgumentException("At least one object is required.", nameof(objectIds));
            }
            if (Enum.IsDefined(destination) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(destination));
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var states = new WorldObjectSnapshot[objectIds.Count];
                for (var index = 0; index < states.Length; index++)
                {
                    ArgumentOutOfRangeException.ThrowIfEqual(objectIds[index], Guid.Empty);
                    states[index] = Find(objectIds[index]);
                }
                if (states.Any(state => state.ParentLocalId != 0) == true)
                {
                    throw new ObjectException("ObjectDeRezRequiresRoots", states.First(state => state.ParentLocalId != 0).Id);
                }
                if (states.Select(state => state.RegionHandle).Distinct().Count() != 1)
                {
                    throw new ObjectException("ObjectDeRezCrossRegion");
                }

                foreach (var state in states)
                {
                    await EnsureCanDeRezAsync(state, destination, linked.Token).ConfigureAwait(false);
                }

                var transaction = Guid.NewGuid();
                var localIds = states.Select(state => state.LocalId).ToArray();
                var packetCount = checked((byte)((localIds.Length + 249) / 250));
                for (var packet = 0; packet < packetCount; packet++)
                {
                    var batch = localIds.AsSpan(packet * 250, Math.Min(250, localIds.Length - packet * 250));
                    var agent = login();
                    await sendToRegion(states[0].RegionHandle, MessageId.DeRezObject,
                        SimMessages.DeRezObject(
                            agent.Agent,
                            agent.Session,
                            groupId,
                            (byte)destination,
                            destinationId,
                            transaction,
                            packetCount,
                            checked((byte)packet),
                            batch), true, linked.Token).ConfigureAwait(false);
                }

                publish(new ObjectDeRezRequestedEvent(transaction, destination, Array.AsReadOnly(objectIds.ToArray())));
                return transaction;
            }
            finally
            {
                _mutations.Release();
            }
        }

        /// <summary>
        /// Mirrors llviewermenu.cpp:5045-5059 for each destination: take/trash require transfer plus effective modify,
        /// or owner operation through GP_OBJECT_MANIPULATE, and reject permanent-enforced objects; return-to-owner
        /// allows any non-attachment; other destinations require transfer plus effective copy.
        /// </summary>
        private async Task EnsureCanDeRezAsync(WorldObjectSnapshot state, ObjectDeRezDestination destination, CancellationToken token)
        {
            var agentId = login().Agent;
            if (destination == ObjectDeRezDestination.ReturnToOwner)
            {
                if ((state.AttachmentState ?? 0) != 0)
                {
                    throw new ObjectException("ObjectDeRezAttachment", state.Id);
                }

                return;
            }

            var properties = state.Properties ?? await GetPropertiesAsync(state.Id, token).ConfigureAwait(false);
            var groupOwned = properties.OwnerId == Guid.Empty && properties.GroupId != Guid.Empty;
            var activeGroupId = activeGroup();
            var groupMask = properties.GroupId != Guid.Empty && properties.GroupId == activeGroupId ? properties.GroupMask : 0u;
            var ownerMask = groupOwned == false && properties.OwnerId == agentId ? properties.OwnerMask : 0u;
            var canModify = (state.Flags & ObjectFlags.CanModify) != 0
                || (ownerMask & (uint)ObjectPermissionBits.Modify) != 0
                || (groupMask & (uint)ObjectPermissionBits.Modify) != 0;
            var canCopy = (state.Flags & ObjectFlags.CanCopy) != 0
                || (ownerMask & (uint)ObjectPermissionBits.Copy) != 0
                || (groupMask & (uint)ObjectPermissionBits.Copy) != 0;

            // LLPermissions::allowTransferTo: a group-owned object uses the group mask; a personal object is always
            // transferable by its owner, and otherwise the owner's owner-mask transfer bit decides.
            var transferTo = groupOwned
                ? (properties.GroupMask & (uint)ObjectPermissionBits.Transfer) != 0
                : properties.OwnerId == agentId || (properties.OwnerMask & (uint)ObjectPermissionBits.Transfer) != 0;
            var ownerOperation = groupOwned
                ? ((_groupPowers?.Invoke(properties.GroupId) ?? 0) & GroupPowerObjectManipulate) != 0
                : properties.OwnerId == agentId;

            if (destination is ObjectDeRezDestination.TakeIntoAgentInventory or ObjectDeRezDestination.Trash)
            {
                var permanentEnforced = (state.Flags & ObjectFlags.AffectsNavigation) != 0
                    && state.RegionHandle != login().RegionHandle;
                if (permanentEnforced == true)
                {
                    throw new ObjectException("ObjectDeRezPermanentEnforced", state.Id);
                }

                if ((transferTo == true && canModify == true) || ownerOperation == true)
                {
                    return;
                }
            }
            else if (transferTo == true && canCopy == true)
            {
                return;
            }

            throw new ObjectException(properties.OwnerId == agentId ? "ObjectNotModifiable" : "ObjectNotOwned", state.Id);
        }

        /// <summary>
        /// Sends Undo/Redo to each object region, chunked at the viewer's 254 ids per packet. The default root-only form
        /// matches SEND_ONLY_ROOTS; Edit Linked Parts sends non-roots first and roots afterwards, as SEND_CHILDREN_FIRST.
        /// </summary>
        public async Task UndoAsync(IReadOnlyList<Guid> objectIds, Guid groupId, bool redo, bool editLinkedParts, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count == 0)
            {
                throw new ArgumentException("At least one object is required.", nameof(objectIds));
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var states = new WorldObjectSnapshot[objectIds.Count];
                for (var index = 0; index < states.Length; index++)
                {
                    ArgumentOutOfRangeException.ThrowIfEqual(objectIds[index], Guid.Empty);
                    states[index] = Find(objectIds[index]);
                }

                var kind = redo == true ? MessageId.Redo : MessageId.Undo;
                var submitted = new List<Guid>(states.Length);
                foreach (var region in states.GroupBy(state => state.RegionHandle))
                {
                    // Without Edit Linked Parts the viewer has the linkset root selected; map any child id to
                    // its root instead of silently dropping it.
                    var relevant = editLinkedParts == true ? region.ToArray() : region.Select(RootOf).DistinctBy(state => state.Id).ToArray();
                    var ordered = (editLinkedParts == true
                            ? relevant.Where(state => state.ParentLocalId != 0).Concat(relevant.Where(state => state.ParentLocalId == 0))
                            : relevant)
                        .Select(state => state.Id)
                        .ToArray();
                    foreach (var batch in ordered.Chunk(254))
                    {
                        var agent = login();
                        await sendToRegion(region.Key, kind, SimMessages.ObjectHistory(agent.Agent, agent.Session, groupId, batch), true, linked.Token).ConfigureAwait(false);
                    }

                    submitted.AddRange(ordered);
                }

                publish(new ObjectHistoryRequestedEvent(redo, Array.AsReadOnly(submitted.ToArray())));
            }
            finally
            {
                _mutations.Release();
            }
        }

        public async Task<WorldObjectSnapshot> GetStateAsync(Guid id, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            var observed = Find(id);
            var received = new TaskCompletionSource<WorldObjectSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                if (_states.TryAdd(id, received) == false)
                {
                    throw new ObjectException("ObjectStateRequestInProgress", id);
                }
            }

            try
            {
                var agent = login();
                await SendObjectAsync(id, MessageId.RequestMultipleObjects, SimMessages.RequestObject(agent.Agent, agent.Session, observed.LocalId), linked.Token).ConfigureAwait(false);
                return await received.Task.WaitAsync(s_timeout, time, linked.Token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new ObjectException("ObjectStateTimeout", id);
            }
            finally
            {
                lock (_gate)
                {
                    _states.Remove(id);
                }
            }
        }

        public async Task<WorldObjectSnapshot> SetTransformAsync(Guid id, ObjectTransform transform, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                // Move/rotate need the simulator's effective move flag (LLViewerObject::permMove);
                // size needs modify (permModify). A combined update keeps the modify gate, matching
                // the existing batch path and the old behaviour. Group-owned objects edited under
                // the active group are covered by both helpers.
                var needsMove = transform.Position is not null || transform.Rotation is not null;
                var needsModify = transform.Scale is not null;
                if (needsMove == false && needsModify == false)
                {
                    throw new ArgumentException("Supply a position, rotation or scale.", nameof(transform));
                }

                if (needsModify)
                {
                    await EnsureCanModifyAsync(id, linked.Token).ConfigureAwait(false);
                }
                else
                {
                    await EnsureCanMoveAsync(id, linked.Token).ConfigureAwait(false);
                }
                var observed = Find(id);
                if (observed.ParentLocalId != 0)
                {
                    throw new ObjectException("TransformRequiresRootObject", id);
                }

                var agent = login();
                // With a scale in the same row the grid sizes the object and ignores the rotation (live, Sandbox Island). The
                // build floater sends them apart too (llpanelobject.cpp:1611, 1642).
                var separateRotation = transform.Scale is not null && transform.Rotation is not null;
                var body = SimMessages.ObjectTransform(
                    agent.Agent,
                    agent.Session,
                    observed.LocalId,
                    transform.Position,
                    separateRotation ? null : transform.Rotation,
                    transform.Scale,
                    transform.ApplyToLinkedSet,
                    transform.UniformScale);
                await SendObjectAsync(id, MessageId.MultipleObjectUpdate, body, linked.Token).ConfigureAwait(false);
                if (separateRotation == true)
                {
                    var rotationBody = SimMessages.ObjectTransform(agent.Agent, agent.Session, observed.LocalId, null, transform.Rotation, null, transform.ApplyToLinkedSet, false);
                    await SendObjectAsync(id, MessageId.MultipleObjectUpdate, rotationBody, linked.Token).ConfigureAwait(false);
                }

                return await ConfirmStateAsync(id, "SetTransform", state => MatchesTransform(state, transform), linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        private sealed record BatchTransformRow(int Index, SimMessages.SimObjectTransformRow Row, ObjectTransform Transform);

        public async Task<IReadOnlyList<WorldObjectSnapshot>> SetTransformsAsync(IReadOnlyList<(Guid Id, ObjectTransform Transform)> transforms, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var states = new WorldObjectSnapshot[transforms.Count];
                for (var index = 0; index < states.Length; index++)
                {
                    var (id, transform) = transforms[index];
                    states[index] = Find(id);
                    // A worn attachment root is parented to its avatar and edited in attachment-point space
                    // (LLManipTranslate "handle attachments in local space", llmaniptranslate.cpp:695-713).
                    var wornRoot = states[index].ParentLocalId != 0 && IsWornAttachmentRoot(states[index]);
                    if (states[index].ParentLocalId != 0 && wornRoot == false)
                    {
                        throw new ObjectException("TransformRequiresRootObject", id);
                    }

                    var needsMove = transform.Position is not null || transform.Rotation is not null;
                    var needsModify = transform.Scale is not null;
                    if (needsMove == false && needsModify == false)
                    {
                        throw new ArgumentException("Supply a position, rotation or scale.", nameof(transforms));
                    }

                    if (needsModify)
                    {
                        await EnsureCanModifyAsync(id, linked.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        await EnsureCanMoveAsync(id, linked.Token).ConfigureAwait(false);
                    }
                    if (transform.Position is { } position)
                    {
                        if (wornRoot)
                        {
                            ObjectsClient.ValidateAttachmentPosition(position);
                        }
                        else
                        {
                            ObjectsClient.ValidatePosition(position);
                        }
                    }
                    if (transform.Scale is { } scale)
                    {
                        ObjectsClient.ValidateScale(scale);
                    }
                    if (transform.Rotation is { } rotation)
                    {
                        ObjectsClient.ValidateRotation(rotation);
                    }
                }

                var sent = new HashSet<int>();
                for (var index = 0; index < states.Length; index++)
                {
                    if (sent.Contains(index) == true)
                    {
                        continue;
                    }
                    var region = states[index].RegionHandle;
                    var regionIndexes = Enumerable.Range(index, states.Length - index)
                        .Where(candidate => states[candidate].RegionHandle == region)
                        .ToArray();
                    foreach (var candidate in regionIndexes)
                    {
                        sent.Add(candidate);
                    }
                    var rows = new List<BatchTransformRow>(regionIndexes.Length);
                    var rotations = new List<BatchTransformRow>();
                    foreach (var candidate in regionIndexes)
                    {
                        var (_, transform) = transforms[candidate];
                        var separateRotation = transform.Scale is not null && transform.Rotation is not null;
                        var row = new SimMessages.SimObjectTransformRow(states[candidate].LocalId, transform.Position,
                            separateRotation ? null : transform.Rotation, transform.Scale, transform.ApplyToLinkedSet,
                            transform.UniformScale);
                        rows.Add(new BatchTransformRow(candidate, row, transform));
                        if (separateRotation == true)
                        {
                            rotations.Add(new BatchTransformRow(candidate,
                                new SimMessages.SimObjectTransformRow(states[candidate].LocalId, null, transform.Rotation, null, transform.ApplyToLinkedSet, false), transform));
                        }
                    }
                    foreach (var batch in rows.Chunk(254))
                    {
                        var agent = login();
                        await sendToRegion(region, MessageId.MultipleObjectUpdate,
                            SimMessages.ObjectTransforms(agent.Agent, agent.Session, batch.Select(item => item.Row).ToArray()),
                            true, linked.Token).ConfigureAwait(false);
                    }
                    foreach (var batch in rotations.Chunk(254))
                    {
                        var agent = login();
                        await sendToRegion(region, MessageId.MultipleObjectUpdate,
                            SimMessages.ObjectTransforms(agent.Agent, agent.Session, batch.Select(item => item.Row).ToArray()),
                            true, linked.Token).ConfigureAwait(false);
                    }
                }

                var confirmed = new WorldObjectSnapshot[transforms.Count];
                for (var index = 0; index < confirmed.Length; index++)
                {
                    var (id, transform) = transforms[index];
                    confirmed[index] = await ConfirmStateAsync(id, "SetTransform", state => MatchesTransform(state, transform), linked.Token).ConfigureAwait(false);
                }

                return Array.AsReadOnly(confirmed);
            }
            finally
            {
                _mutations.Release();
            }
        }

        public async Task<WorldObjectSnapshot> SetPartTransformAsync(Guid id, ObjectPartTransform transform, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var observed = Find(id);
                if (observed.ParentLocalId == 0)
                {
                    throw new ObjectException("PartTransformRequiresLinkedChild", id);
                }

                Guid parentId;
                lock (_gate)
                {
                    if (_localIds.TryGetValue((observed.RegionHandle, observed.ParentLocalId), out var parent) == false)
                    {
                        throw new ObjectException("PartTransformParentNotObserved", id);
                    }

                    parentId = parent;
                }

                // Linked-set permissions are checked on the root, which owns the whole object.
                // Effective modify rights include group-owned objects edited under the active group.
                await EnsureCanModifyAsync(parentId, linked.Token).ConfigureAwait(false);
                var agent = login();
                // The viewer's linked-part edit sends only the selected part and omits the linked-set flag.
                var separateRotation = transform.Scale is not null && transform.Rotation is not null;
                var body = SimMessages.ObjectTransform(
                    agent.Agent,
                    agent.Session,
                    observed.LocalId,
                    transform.Position,
                    separateRotation ? null : transform.Rotation,
                    transform.Scale,
                    false,
                    transform.UniformScale);
                await SendObjectAsync(id, MessageId.MultipleObjectUpdate, body, linked.Token).ConfigureAwait(false);
                if (separateRotation == true)
                {
                    var rotationBody = SimMessages.ObjectTransform(agent.Agent, agent.Session, observed.LocalId, null, transform.Rotation, null, false, false);
                    await SendObjectAsync(id, MessageId.MultipleObjectUpdate, rotationBody, linked.Token).ConfigureAwait(false);
                }

                return await ConfirmStateAsync(id, "SetPartTransform",
                    state => state.ParentLocalId == observed.ParentLocalId && MatchesTransform(state, transform), linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        public async Task<ObjectLinksetSnapshot> LinkAsync(Guid[] ids, CancellationToken token)
        {
            var parts = await EditHierarchyAsync(ids, link: true, token).ConfigureAwait(false);
            return new ObjectLinksetSnapshot(parts[0], parts);
        }

        public Task<IReadOnlyList<WorldObjectSnapshot>> UnlinkAsync(Guid[] ids, CancellationToken token)
        {
            return EditHierarchyAsync(ids, link: false, token);
        }

        private async Task<IReadOnlyList<WorldObjectSnapshot>> EditHierarchyAsync(Guid[] ids, bool link, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var states = new WorldObjectSnapshot[ids.Length];
                for (var index = 0; index < ids.Length; index++)
                {
                    var id = ids[index];
                    await EnsureCanModifyAsync(id, linked.Token).ConfigureAwait(false);
                    var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                    states[index] = state;
                    if (link == true && state.ParentLocalId != 0)
                    {
                        throw new ObjectException("LinkRequiresRootObjects", id);
                    }
                    if (link == false && state.ParentLocalId != 0)
                    {
                        lock (_gate)
                        {
                            if (_localIds.ContainsKey((state.RegionHandle, state.ParentLocalId)) == false)
                            {
                                throw new ObjectException("UnlinkParentNotObserved", id);
                            }
                        }
                    }
                    if (link == true && (state.Flags & ObjectFlags.AffectsNavigation) != 0
                        && state.RegionHandle != login().RegionHandle)
                    {
                        throw new ObjectException("ObjectLinkPermanentEnforced", id);
                    }
                }

                var region = states[0].RegionHandle;
                if (states.Any(state => state.RegionHandle != region) == true)
                {
                    throw new ObjectException(link == true ? "ObjectLinkCrossRegion" : "ObjectDelinkCrossRegion", ids[0]);
                }
                var agent = login();

                // The viewer converts every modifiable part with physics shape NONE to CONVEX_HULL before delinking
                // (llselectmgr.cpp:5208-5225). Physics shape is only available from the GetObjectPhysicsData capability.
                if (link == false && readPhysics is not null)
                {
                    foreach (var state in states)
                    {
                        if (EffectiveFlag(state, ObjectFlags.CanModify) == false)
                        {
                            continue;
                        }

                        ObjectPhysicsSnapshot? physics;
                        try
                        {
                            physics = await readPhysics(state.Id, linked.Token).ConfigureAwait(false);
                        }
                        catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
                        {
                            break;
                        }

                        if (physics is null || physics.ShapeType != ObjectPhysicsShapeType.None)
                        {
                            continue;
                        }

                        var flags = state.Flags;
                        await SendObjectAsync(
                            state.Id,
                            MessageId.ObjectFlagUpdate,
                            SimMessages.ObjectPhysics(
                                agent.Agent,
                                agent.Session,
                                state.LocalId,
                                (flags & ObjectFlags.Physics) != 0,
                                (flags & ObjectFlags.Temporary) != 0,
                                (flags & ObjectFlags.Phantom) != 0,
                                (byte)ObjectPhysicsShapeType.ConvexHull,
                                physics.Density ?? 0,
                                physics.Friction ?? 0,
                                physics.Restitution ?? 0,
                                physics.GravityMultiplier ?? 0),
                            linked.Token).ConfigureAwait(false);
                    }
                }

                var partsBefore = states.Select(state => state.ParentLocalId == 0 ? GetLinkedParts(state).Select(static part => part.Id).ToArray() : []).ToArray();
                var localIds = states.Select(state => state.LocalId).ToArray();
                var message = link == true ? MessageId.ObjectLink : MessageId.ObjectDelink;
                if (link == true && localIds.Length > 254)
                {
                    // The viewer splits a 255-256 part link into 254-row messages that repeat the root id.
                    await sendToRegion(region, message, SimMessages.ObjectIds(agent.Agent, agent.Session, localIds.AsSpan(0, 254).ToArray()), true, linked.Token).ConfigureAwait(false);
                    for (var offset = 254; offset < localIds.Length; offset++)
                    {
                        await sendToRegion(region, message, SimMessages.ObjectIds(agent.Agent, agent.Session, [localIds[0], localIds[offset]]), true, linked.Token).ConfigureAwait(false);
                    }
                }
                else
                {
                    foreach (var batch in localIds.Chunk(254))
                    {
                        await sendToRegion(region, message, SimMessages.ObjectIds(agent.Agent, agent.Session, batch), true, linked.Token).ConfigureAwait(false);
                    }
                }

                var result = await ConfirmHierarchyAsync(ids, link, linked.Token).ConfigureAwait(false);
                if (link)
                {
                    _linkOrder.Linked(ids, partsBefore);
                }
                else
                {
                    for (var index = 0; index < ids.Length; index++)
                    {
                        if (states[index].ParentLocalId == 0)
                        {
                            _linkOrder.RootUnlinked(ids[index], partsBefore[index].Except(ids).ToArray());
                        }
                    }
                }

                return result;
            }
            finally
            {
                _mutations.Release();
            }
        }

        private async Task<IReadOnlyList<WorldObjectSnapshot>> ConfirmHierarchyAsync(Guid[] ids, bool link, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(s_timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            var operation = link == true ? "Link" : "Unlink";
            try
            {
                while (true)
                {
                    var states = new WorldObjectSnapshot[ids.Length];
                    for (var index = 0; index < ids.Length; index++)
                    {
                        states[index] = await GetStateAsync(ids[index], linked.Token).ConfigureAwait(false);
                    }

                    var matches = states[0].ParentLocalId == 0;
                    for (var index = 1; index < states.Length; index++)
                    {
                        var expectedParent = link == true ? states[0].LocalId : 0;
                        matches &= states[index].ParentLocalId == expectedParent;
                    }
                    if (matches == true)
                    {
                        return Array.AsReadOnly(states);
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), time, linked.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw ReadbackTimeout(ids[0], operation);
            }
            catch (ObjectException error) when (error.Code == "ObjectStateTimeout")
            {
                throw ReadbackTimeout(ids[0], operation);
            }
        }

        public Task<WorldObjectSnapshot> SetPrimitiveKindAsync(Guid id, PrimitiveKind kind, CancellationToken token)
        {
            return EditStateAsync(id, "SetPrimitiveKind", MessageId.ObjectShape,
                (agent, state) => SimMessages.ObjectShape(agent.Agent, agent.Session, state.LocalId, s_shapes[kind]),
                state => state.Kind == kind, token);
        }

        /// <summary>
        /// Resends the observed volume parameters as ObjectShape, which LLViewerObject::updateVolume does after a
        /// parameter-entry change such as switching a prim to a sculpt.
        /// </summary>
        internal Task SendShapeUpdateAsync(Guid id, CancellationToken token)
        {
            var session = login();
            var state = GetStateSnapshot(id) ?? throw new ObjectException("ObjectNotObserved", id);
            var shape = ToSimShape(state.Shape ?? new ObjectShapeParameters());
            return SendToObjectRegionAsync(id, MessageId.ObjectShape, SimMessages.ObjectShape(session.Agent, session.Session, state.LocalId, shape), token);
        }

        public Task<WorldObjectSnapshot> SetShapeParametersAsync(Guid id, ObjectShapeParameters shape, CancellationToken token)
        {
            return EditStateAsync(id, "SetShapeParameters", MessageId.ObjectShape,
                (agent, state) => SimMessages.ObjectShape(agent.Agent, agent.Session, state.LocalId, ToSimShape(shape)),
                state => state.Shape == shape, token);
        }

        private static ObjectShapeParameters ToShapeParameters(SimPrimitiveShape shape)
        {
            return new ObjectShapeParameters
            {
                PathCurve = shape.PathCurve,
                ProfileCurve = shape.ProfileCurve,
                PathBegin = shape.PathBegin,
                PathEnd = shape.PathEnd,
                PathScaleX = shape.PathScaleX,
                PathScaleY = shape.PathScaleY,
                PathShearX = shape.PathShearX,
                PathShearY = shape.PathShearY,
                PathTwist = shape.PathTwist,
                PathTwistBegin = shape.PathTwistBegin,
                PathRadiusOffset = shape.PathRadiusOffset,
                PathTaperX = shape.PathTaperX,
                PathTaperY = shape.PathTaperY,
                PathRevolutions = shape.PathRevolutions,
                PathSkew = shape.PathSkew,
                ProfileBegin = shape.ProfileBegin,
                ProfileEnd = shape.ProfileEnd,
                ProfileHollow = shape.ProfileHollow,
            };
        }

        private static SimPrimitiveShape ToSimShape(ObjectShapeParameters shape)
        {
            return new SimPrimitiveShape
            {
                PathCurve = shape.PathCurve,
                ProfileCurve = shape.ProfileCurve,
                PathBegin = shape.PathBegin,
                PathEnd = shape.PathEnd,
                PathScaleX = shape.PathScaleX,
                PathScaleY = shape.PathScaleY,
                PathShearX = shape.PathShearX,
                PathShearY = shape.PathShearY,
                PathTwist = shape.PathTwist,
                PathTwistBegin = shape.PathTwistBegin,
                PathRadiusOffset = shape.PathRadiusOffset,
                PathTaperX = shape.PathTaperX,
                PathTaperY = shape.PathTaperY,
                PathRevolutions = shape.PathRevolutions,
                PathSkew = shape.PathSkew,
                ProfileBegin = shape.ProfileBegin,
                ProfileEnd = shape.ProfileEnd,
                ProfileHollow = shape.ProfileHollow,
            };
        }

        private static PrimitiveKind? IdentifyShape(SimPrimitiveShape? shape)
        {
            foreach (var (kind, preset) in s_shapes)
            {
                if (preset == shape)
                {
                    return kind;
                }
            }

            return null;
        }

        /// <summary>A preset's volume as editable shape parameters (base-type changes away from a sculpt).</summary>
        internal static ObjectShapeParameters PresetShapeParameters(PrimitiveKind kind)
        {
            return ToShapeParameters(s_shapes[kind]);
        }

        /// <summary>The shape an <see cref="ObjectCreation"/> of this kind sends; exposed for deterministic tests.</summary>
        internal static SimPrimitiveShape PresetShape(PrimitiveKind kind)
        {
            return s_shapes[kind];
        }

        public Task<WorldObjectSnapshot> SetMaterialAsync(Guid id, ObjectMaterial material, CancellationToken token)
        {
            byte? preservedFlags = null;
            byte[] Encode(LoginData agent, WorldObjectSnapshot state)
            {
                var flags = state.MaterialFlags ?? throw new ObjectException("ObjectMaterialFlagsUnavailable", id);
                preservedFlags = flags;
                return SimMessages.ObjectMaterial(agent.Agent, agent.Session, state.LocalId, (byte)((byte)material | flags));
            }
            bool Matches(WorldObjectSnapshot state)
            {
                return state.Material == material && state.MaterialFlags == preservedFlags;
            }
            return EditStateAsync(id, "SetMaterial", MessageId.ObjectMaterial, Encode, Matches, token);
        }

        public Task<WorldObjectSnapshot> SetClickActionAsync(Guid id, ObjectClickAction action, CancellationToken token)
        {
            byte[] Encode(LoginData agent, WorldObjectSnapshot state)
            {
                if (action == ObjectClickAction.Buy && state.Properties?.SaleType is not > 0)
                {
                    throw new ObjectException("BuyClickActionRequiresSale", id);
                }
                return SimMessages.ObjectClickAction(agent.Agent, agent.Session, state.LocalId, (byte)action);
            }
            return EditStateAsync(id, "SetClickAction", MessageId.ObjectClickAction, Encode, state => state.ClickAction == action, token);
        }

        public async Task<ObjectProperties> SetSaleInfoAsync(Guid id, ObjectSale sale, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var previous = await EnsureOwnedAsync(id, linked.Token, requireModify: true).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.ParentLocalId != 0)
                {
                    throw new ObjectException("SaleInfoRequiresRootObject", id);
                }

                var agent = login();
                await SendObjectAsync(
                    id,
                    MessageId.ObjectSaleInfo,
                    SimMessages.ObjectSaleInfo(agent.Agent, agent.Session, state.LocalId, (byte)sale.Type, sale.Price),
                    linked.Token).ConfigureAwait(false);
                var confirmed = await ConfirmPropertiesAsync(id, "SetSaleInfo",
                    properties => properties.SaleType == (byte)sale.Type && properties.SalePrice == sale.Price, linked.Token).ConfigureAwait(false);

                // The viewer switches Buy/Touch on every selected prim when the for-sale state changes
                // (llpanelpermissions.cpp:1269-1297); a whole-object selection includes the linkset's children.
                var wasForSale = previous.SaleType != (byte)ObjectSaleType.NotForSale;
                var isForSale = (byte)sale.Type != (byte)ObjectSaleType.NotForSale;
                if (wasForSale != isForSale)
                {
                    var parts = GetLinksetParts([id]);
                    if (parts.Count > 0
                        && parts.All(part => part.ClickAction is ObjectClickAction.Buy or ObjectClickAction.Touch))
                    {
                        var clickAction = isForSale == true ? ObjectClickAction.Buy : ObjectClickAction.Touch;
                        foreach (var region in parts.GroupBy(part => part.RegionHandle))
                        {
                            foreach (var chunk in region.Chunk(ObjectEditBatchLimit))
                            {
                                await sendToRegion(region.Key, MessageId.ObjectClickAction,
                                    SimMessages.ObjectClickAction(agent.Agent, agent.Session, chunk.Select(part => (part.LocalId, (byte)clickAction)).ToArray()), true, linked.Token)
                                    .ConfigureAwait(false);
                            }
                        }

                        foreach (var part in parts)
                        {
                            await ConfirmStateAsync(part.Id, "SetClickAction", snapshot => snapshot.ClickAction == clickAction, linked.Token).ConfigureAwait(false);
                        }
                    }
                }

                publish(new ObjectSaleUpdatedEvent(id, sale));
                return confirmed;
            }
            finally
            {
                _mutations.Release();
            }
        }

        public async Task<ObjectProperties> SetOwnerAsync(Guid id, Guid ownerId, Guid groupId, bool bypassPermissions, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await EnsureOwnedAsync(id, linked.Token).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.ParentLocalId != 0)
                {
                    throw new ObjectException("ObjectOwnerRequiresRootObject", id);
                }

                var agent = login();
                await SendObjectAsync(
                    id,
                    MessageId.ObjectOwner,
                    SimMessages.ObjectOwner(agent.Agent, agent.Session, state.LocalId, ownerId, groupId, bypassPermissions),
                    linked.Token).ConfigureAwait(false);
                return await ConfirmPropertiesAsync(id, "SetOwner", properties => HasOwnership(properties, ownerId, groupId), linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        /// <summary>
        /// A null owner with a group deeds to that group. The grid then reports the null owner back, which is how
        /// LLPermissions::fixOwnership (llpermissions.cpp) tells a group-owned object.
        /// </summary>
        private static bool HasOwnership(ObjectProperties properties, Guid ownerId, Guid groupId)
        {
            var isOwner = properties.OwnerId == ownerId || (ownerId == Guid.Empty && properties.OwnerId == groupId);
            return isOwner && properties.GroupId == groupId;
        }

        public async Task<ObjectProperties> SetGroupAsync(Guid id, Guid groupId, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await EnsureOwnedAsync(id, linked.Token).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.ParentLocalId != 0)
                {
                    throw new ObjectException("ObjectGroupRequiresRootObject", id);
                }

                var agent = login();
                await SendObjectAsync(id, MessageId.ObjectGroup, SimMessages.ObjectGroup(agent.Agent, agent.Session, groupId, state.LocalId), linked.Token).ConfigureAwait(false);
                return await ConfirmPropertiesAsync(id, "SetGroup", properties => properties.GroupId == groupId, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }


        public async Task<WorldObjectSnapshot> SetIncludeInSearchAsync(Guid id, bool includeInSearch, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await EnsureCanModifyAsync(id, linked.Token).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.ParentLocalId != 0)
                {
                    throw new ObjectException("ObjectSearchRequiresRootObject", id);
                }

                var agent = login();
                var flags = state.Flags;
                await SendObjectAsync(
                    id,
                    MessageId.ObjectFlagUpdate,
                    SimMessages.ObjectBehavior(
                        agent.Agent,
                        agent.Session,
                        state.LocalId,
                        (flags & ObjectFlags.Physics) != 0,
                        (flags & ObjectFlags.Temporary) != 0,
                        (flags & ObjectFlags.Phantom) != 0),
                    linked.Token).ConfigureAwait(false);
                await SendObjectAsync(
                    id,
                    MessageId.ObjectIncludeInSearch,
                    SimMessages.ObjectIncludeInSearch(agent.Agent, agent.Session, state.LocalId, includeInSearch),
                    linked.Token).ConfigureAwait(false);
                return await ConfirmStateAsync(id, "SetIncludeInSearch", snapshot => SimMessages.HasFlag((uint)snapshot.Flags, 15) == includeInSearch, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }
        private const int ObjectEditBatchLimit = 254;

        /// <summary>
        /// Sends one ObjectData row per selected root, grouped by region and chunked at the viewer's 254-row limit,
        /// then confirms each object. The viewer packs a whole selection into one message per region
        /// (llselectmgr.cpp SEND_ONLY_ROOTS).
        /// </summary>
        private async Task<IReadOnlyList<T>> RootBatchAsync<T>(
            string operation,
            MessageId message,
            IReadOnlyList<Guid> ids,
            Func<LoginData, IReadOnlyList<WorldObjectSnapshot>, byte[]> encode,
            Func<Guid, CancellationToken, Task<T>> confirm,
            bool requireModify,
            CancellationToken token,
            Func<LoginData, IReadOnlyList<WorldObjectSnapshot>, CancellationToken, Task>? beforeSend = null,
            bool requireRoots = true,
            Func<LoginData, IReadOnlyList<WorldObjectSnapshot>, CancellationToken, Task>? afterConfirm = null)
        {
            ArgumentNullException.ThrowIfNull(ids);
            ArgumentNullException.ThrowIfNull(encode);
            ArgumentNullException.ThrowIfNull(confirm);
            if (ids.Count is 0 or > ObjectEditBatchLimit)
            {
                throw new ArgumentOutOfRangeException(nameof(ids), "Supply 1-254 objects.");
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var states = new List<WorldObjectSnapshot>(ids.Count);
                foreach (var id in ids.Distinct())
                {
                    if (requireModify == true)
                    {
                        await EnsureCanModifyAsync(id, linked.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        await EnsureOwnedAsync(id, linked.Token).ConfigureAwait(false);
                    }

                    var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                    if (requireRoots == true && state.ParentLocalId != 0)
                    {
                        throw new ObjectException(operation + "RequiresRootObject", id);
                    }

                    states.Add(state);
                }

                var agent = login();
                foreach (var region in states.GroupBy(state => state.RegionHandle))
                {
                    foreach (var chunk in region.Chunk(ObjectEditBatchLimit))
                    {
                        if (beforeSend is not null)
                        {
                            await beforeSend(agent, chunk, linked.Token).ConfigureAwait(false);
                        }

                        var body = encode(agent, chunk);
                        await sendToRegion(region.Key, message, body, true, linked.Token).ConfigureAwait(false);
                    }
                }

                var confirmed = new List<T>(states.Count);
                foreach (var state in states)
                {
                    confirmed.Add(await confirm(state.Id, linked.Token).ConfigureAwait(false));
                }

                if (afterConfirm is not null)
                {
                    await afterConfirm(agent, states, linked.Token).ConfigureAwait(false);
                }

                return confirmed;
            }
            finally
            {
                _mutations.Release();
            }
        }

        public Task<IReadOnlyList<ObjectProperties>> SetSaleInfosAsync(IReadOnlyList<Guid> ids, ObjectSale sale, CancellationToken token)
        {
            bool? wasForSale = null;
            if (ids.Count > 0 && TryGetObserved(ids[0], out var first) == true && first.Properties is { } properties)
            {
                wasForSale = properties.SaleType != (byte)ObjectSaleType.NotForSale;
            }

            return RootBatchAsync("SetSaleInfo", MessageId.ObjectSaleInfo, ids,
                (agent, states) => SimMessages.ObjectSaleInfo(agent.Agent, agent.Session, states.Select(state => (state.LocalId, (byte)sale.Type, sale.Price)).ToArray()),
                (id, ct) => ConfirmPropertiesAsync(id, "SetSaleInfo", properties => properties.SaleType == (byte)sale.Type && properties.SalePrice == sale.Price, ct),
                requireModify: true, token,
                afterConfirm: (agent, states, ct) => SwitchSaleClickActionsAsync(agent, states, sale, wasForSale, ct));
        }

        /// <summary>
        /// llpanelpermissions.cpp:1269-1297: when every part of the selected linksets uses Buy or Touch, a change in
        /// for-sale status switches each part to Buy (for sale) or Touch (not for sale) with SEND_INDIVIDUALS.
        /// </summary>
        private async Task SwitchSaleClickActionsAsync(LoginData agent, IReadOnlyList<WorldObjectSnapshot> roots, ObjectSale sale, bool? wasForSale, CancellationToken token)
        {
            var isForSale = (byte)sale.Type != (byte)ObjectSaleType.NotForSale;
            if (wasForSale is null || wasForSale == isForSale)
            {
                return;
            }

            var parts = GetLinksetParts(roots.Select(root => root.Id).ToArray());
            if (parts.Count == 0
                || parts.Any(part => part.ClickAction is not (ObjectClickAction.Buy or ObjectClickAction.Touch)))
            {
                return;
            }

            var action = isForSale == true ? ObjectClickAction.Buy : ObjectClickAction.Touch;
            foreach (var region in parts.GroupBy(part => part.RegionHandle))
            {
                foreach (var chunk in region.Chunk(ObjectEditBatchLimit))
                {
                    await sendToRegion(region.Key, MessageId.ObjectClickAction,
                        SimMessages.ObjectClickAction(agent.Agent, agent.Session, chunk.Select(part => (part.LocalId, (byte)action)).ToArray()), true, token).ConfigureAwait(false);
                }
            }

            foreach (var part in parts)
            {
                await ConfirmStateAsync(part.Id, "SetClickAction", snapshot => snapshot.ClickAction == action, token)
                    .ConfigureAwait(false);
            }
        }

        public Task<IReadOnlyList<ObjectProperties>> SetOwnerBatchAsync(IReadOnlyList<Guid> ids, Guid ownerId, Guid groupId, bool bypassPermissions, CancellationToken token)
        {
            return RootBatchAsync("SetOwner", MessageId.ObjectOwner, ids,
                (agent, states) => SimMessages.ObjectOwner(agent.Agent, agent.Session, states.Select(state => state.LocalId).ToArray(), ownerId, groupId, bypassPermissions),
                (id, ct) => ConfirmPropertiesAsync(id, "SetOwner", properties => HasOwnership(properties, ownerId, groupId), ct),
                requireModify: false, token);
        }

        public Task<IReadOnlyList<ObjectProperties>> SetGroupsAsync(IReadOnlyList<Guid> ids, Guid groupId, CancellationToken token)
        {
            return RootBatchAsync("SetGroup", MessageId.ObjectGroup, ids,
                (agent, states) => SimMessages.ObjectGroup(agent.Agent, agent.Session, groupId, states.Select(state => state.LocalId).ToArray()),
                (id, ct) => ConfirmPropertiesAsync(id, "SetGroup", properties => properties.GroupId == groupId, ct),
                requireModify: false, token);
        }

        public Task<IReadOnlyList<WorldObjectSnapshot>> SetClickActionsAsync(IReadOnlyList<Guid> ids, ObjectClickAction action, CancellationToken token)
        {
            return RootBatchAsync("SetClickAction", MessageId.ObjectClickAction, ids,
                (agent, states) => SimMessages.ObjectClickAction(agent.Agent, agent.Session, states.Select(state => (state.LocalId, (byte)action)).ToArray()),
                (id, ct) => ConfirmStateAsync(id, "SetClickAction", snapshot => snapshot.ClickAction == action, ct),
                requireModify: true, token,
                // ClickAction is one of the viewer's SEND_INDIVIDUALS messages, so linked children are valid.
                requireRoots: false);
        }

        /// <summary>
        /// Applies one click action to every prim of the linkset, which is what LLSelectMgr::selectionSetClickAction
        /// does for a whole-object selection (llselectmgr.cpp:2968-2988).
        /// </summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> SetLinksetClickActionAsync(Guid objectId, ObjectClickAction action, CancellationToken token)
        {
            var parts = GetLinksetParts([objectId]).Select(part => part.Id).ToArray();
            return SetClickActionsAsync(parts, action, token);
        }

        /// <summary>All observed prims whose linkset root is one of the supplied objects, including the roots.</summary>
        internal IReadOnlyList<WorldObjectSnapshot> GetLinksetParts(IReadOnlyList<Guid> ids)
        {
            lock (_gate)
            {
                var roots = new HashSet<Guid>();
                foreach (var id in ids)
                {
                    if (_objects.TryGetValue(id, out var state) == true)
                    {
                        roots.Add(RootOf(state).Id);
                    }
                }

                return _objects.Values.Where(state => roots.Contains(RootOf(state).Id)).ToArray();
            }
        }

        public Task<IReadOnlyList<WorldObjectSnapshot>> SetIncludeInSearchBatchAsync(IReadOnlyList<Guid> ids, bool includeInSearch, CancellationToken token)
        {
            return RootBatchAsync("SetIncludeInSearch", MessageId.ObjectIncludeInSearch, ids,
                (agent, states) => SimMessages.ObjectIncludeInSearch(agent.Agent, agent.Session, states.Select(state => (state.LocalId, includeInSearch)).ToArray()),
                (id, ct) => ConfirmStateAsync(id, "SetIncludeInSearch", snapshot => SimMessages.HasFlag((uint)snapshot.Flags, 15) == includeInSearch, ct),
                requireModify: true, token,
                beforeSend: async (agent, states, ct) =>
                {
                    foreach (var state in states)
                    {
                        var flags = state.Flags;
                        await SendObjectAsync(
                            state.Id,
                            MessageId.ObjectFlagUpdate,
                            SimMessages.ObjectBehavior(
                                agent.Agent,
                                agent.Session,
                                state.LocalId,
                                (flags & ObjectFlags.Physics) != 0,
                                (flags & ObjectFlags.Temporary) != 0,
                                (flags & ObjectFlags.Phantom) != 0),
                            ct).ConfigureAwait(false);
                    }
                });
        }

        public async Task<WorldObjectSnapshot> DragAsync(Guid id, Vector3 destination, CancellationToken token, TouchSurfaceInfo? surface = null)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await EnsureCanMoveAsync(id, linked.Token).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.Position is not { } start)
                {
                    throw new ObjectException("DragPositionUnavailable", id);
                }

                // The viewer's grab tool picks any part, including a linked child in Edit Linked Parts, and sends
                // that part's local id with the root-to-part offset in the root's frame (lltoolgrab.cpp:216-269,380-423).
                Vector3 startWorld;
                Vector3 cursorStart;
                Vector3 grabOffset;
                if (state.ParentLocalId != 0)
                {
                    if (TryGetRoot(id, out var foundRoot) == false)
                    {
                        throw new ObjectException("DragRootUnavailable", id);
                    }

                    if (foundRoot.Position is not { } rootStart || foundRoot.Rotation is not { } rootRotation || foundRoot.ParentLocalId != 0)
                    {
                        throw new ObjectException("DragPositionUnavailable", id);
                    }

                    // A linked child's stored Position is parent-relative; the grab tool works in region space.
                    startWorld = rootStart + Vector3.Transform(start, rootRotation);
                    // The viewer drags from the root center even when the pick is a part (lltoolgrab.cpp:389-392).
                    cursorStart = rootStart;
                    grabOffset = -start;
                }
                else
                {
                    startWorld = start;
                    cursorStart = start;
                    grabOffset = Vector3.Zero;
                }

                // The mouse delta that brings the grabbed point to the destination also moves the root.
                var cursorEnd = cursorStart + (destination - startWorld);
                var agent = login();
                await SendObjectAsync(id, MessageId.ObjectGrab, SimMessages.ObjectGrab(agent.Agent, agent.Session, state.LocalId, grabOffset, surface), linked.Token, reliable: false).ConfigureAwait(false);
                var lastUpdate = time.GetTimestamp();
                try
                {
                    const int StepCount = 3;
                    for (var step = 1; step <= StepCount; step++)
                    {
                        // The viewer sends the real milliseconds since the previous hover update
                        // (lltoolgrab.cpp:706-712), not a constant.
                        var now = time.GetTimestamp();
                        var timeSinceLast = (uint)Math.Clamp(Math.Round(time.GetElapsedTime(lastUpdate, now).TotalMilliseconds), 0, uint.MaxValue);
                        lastUpdate = now;
                        // The viewer streams grab updates while the pointer moves; the grabbed part follows the target point.
                        var grabPosition = Vector3.Lerp(cursorStart, cursorEnd, step / (float)StepCount);
                        await SendObjectAsync(
                            id,
                            MessageId.ObjectGrabUpdate,
                            SimMessages.ObjectGrabUpdate(agent.Agent, agent.Session, id, grabOffset, grabPosition, timeSinceLast, surface),
                            linked.Token,
                            reliable: false).ConfigureAwait(false);
                        await Task.Delay(TimeSpan.FromMilliseconds(100), time, linked.Token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    await ReleaseGrabAsync(id, state.LocalId, surface).ConfigureAwait(false);
                }

                var confirmed = state.ParentLocalId != 0
                    ? await ConfirmLinkedWorldPositionAsync(id, destination, linked.Token).ConfigureAwait(false)
                    : await ConfirmStateAsync(id, "Drag",
                        current => current.Position is { } position && Vector3.DistanceSquared(position, destination) <= 0.25f * 0.25f, linked.Token).ConfigureAwait(false);
                publish(new ObjectDraggedEvent(id, destination, confirmed));
                return confirmed;
            }
            finally
            {
                _mutations.Release();
            }
        }

        /// <summary>
        /// Starts the viewer's streaming grab (LLToolGrabBase::startGrab, lltoolgrab.cpp:380-423): resolve the
        /// picked part and linkset root, compute the root-frame grab offset and send ObjectGrab. Unlike
        /// <see cref="DragAsync"/> this holds no mutation lock and waits for no readback; the caller streams
        /// pointer positions with <see cref="UpdateGrabAsync"/> and closes with <see cref="EndGrabAsync"/>.
        /// </summary>
        public async Task<ObjectGrabSession> BeginGrabAsync(Guid id, TouchSurfaceInfo? surface, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
            if (state.Position is not { } start)
            {
                throw new ObjectException("GrabPositionUnavailable", id);
            }

            Guid rootId;
            Vector3 rootStart;
            Quaternion rootRotation;
            Vector3 partWorld;
            if (state.ParentLocalId == 0)
            {
                rootId = id;
                rootStart = start;
                rootRotation = state.Rotation ?? Quaternion.Identity;
                partWorld = start;
            }
            else
            {
                if (TryGetRoot(id, out var foundRoot) == false
                    || foundRoot.Position is not { } foundStart
                    || foundRoot.Rotation is not { } foundRotation
                    || foundRoot.ParentLocalId != 0)
                {
                    throw new ObjectException("GrabRootUnavailable", id);
                }

                rootId = foundRoot.Id;
                rootStart = foundStart;
                rootRotation = foundRotation;
                partWorld = foundStart + Vector3.Transform(start, foundRotation);
            }

            // GrabOffsetInitial is (root center - picked part) rotated into the root's local frame; for a
            // direct child that reduces to -position (lltoolgrab.cpp:397-410).
            var grabOffset = Vector3.Transform(
                rootStart - partWorld,
                Quaternion.Conjugate(Quaternion.Normalize(rootRotation)));
            var agent = login();
            await SendObjectAsync(id, MessageId.ObjectGrab, SimMessages.ObjectGrab(agent.Agent, agent.Session, state.LocalId, grabOffset, surface), linked.Token, reliable: false).ConfigureAwait(false);
            return new ObjectGrabSession(id, state.LocalId, rootId, grabOffset, surface, time.GetTimestamp());
        }

        /// <summary>
        /// Streams one ObjectGrabUpdate at a region-space grab point. The caller runs the viewer's grab-plane
        /// math (lltoolgrab.cpp:617-700); this only stamps the elapsed milliseconds.
        /// </summary>
        public async Task UpdateGrabAsync(ObjectGrabSession session, Vector3 grabPosition, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            var now = time.GetTimestamp();
            var timeSinceLast = (uint)Math.Clamp(
                Math.Round(time.GetElapsedTime(session.LastUpdateTimestamp, now).TotalMilliseconds),
                0,
                uint.MaxValue);
            session.LastUpdateTimestamp = now;
            var agent = login();
            await SendObjectAsync(
                session.ObjectId,
                MessageId.ObjectGrabUpdate,
                SimMessages.ObjectGrabUpdate(agent.Agent, agent.Session, session.ObjectId, session.GrabOffset, grabPosition, timeSinceLast, session.Surface),
                linked.Token,
                reliable: false).ConfigureAwait(false);
        }

        /// <summary>Sends ObjectDeGrab for a streaming grab; for a scripted object this doubles as the touch.</summary>
        public Task EndGrabAsync(ObjectGrabSession session)
        {
            return ReleaseGrabAsync(session.ObjectId, session.LocalId, session.Surface);
        }

        public async Task<ObjectSurface> SetSurfaceTextureAsync(Guid id, int face, Guid textureId, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var (_, cachedProperties) = await EnsureCanModifyWithPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                var properties = cachedProperties ?? await GetPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                if (properties.TextureIds.Count == 0)
                {
                    throw new ObjectException("SurfaceTextureFacesUnavailable", id);
                }
                if (face >= properties.TextureIds.Count)
                {
                    throw new ObjectException("SurfaceTextureFaceOutOfRange", id);
                }

                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);

                SimTextureFace[] faces;
                string mediaUrl;
                lock (_gate)
                {
                    if (_textureEntries.TryGetValue(id, out var entry) == false)
                    {
                        throw new ObjectException("SurfaceTextureEntryUnavailable", id);
                    }

                    mediaUrl = _mediaUrls.TryGetValue(id, out var url) == true ? url : "";
                    try
                    {
                        faces = SimTextureEntries.Decode(entry, properties.TextureIds.Count);
                    }
                    catch (SimTextureEntryException error)
                    {
                        throw new ObjectException(error.Code, id);
                    }
                }

                // Face -1 sets every face in one ObjectImage (a Shift texture drop, dropTextureAllFaces).
                for (var index = face < 0 ? 0 : face; index < (face < 0 ? faces.Length : face + 1); index++)
                {
                    faces[index] = faces[index] with { TextureId = textureId };
                }

                byte[] encoded;
                try
                {
                    encoded = SimTextureEntries.Encode(faces);
                }
                catch (SimTextureEntryException error)
                {
                    throw new ObjectException(error.Code, id);
                }

                var agent = login();
                await SendObjectAsync(id, MessageId.ObjectImage, SimMessages.ObjectImage(agent.Agent, agent.Session, state.LocalId, mediaUrl, encoded), linked.Token).ConfigureAwait(false);
                await ConfirmSurfaceAsync(id, Math.Max(face, 0), textureId, faces, linked.Token).ConfigureAwait(false);
                var surface = new ObjectSurface(id, face, textureId, faces.Length);
                publish(new ObjectSurfaceUpdatedEvent(surface));
                return surface;
            }
            finally
            {
                _mutations.Release();
            }
        }

        /// <summary>
        /// Swaps <paramref name="oldTextureId"/> for <paramref name="newTextureId"/> on every face of one object in a single
        /// ObjectImage (LLLocalBitmap::updateUserPrims sets each matching face, then sends one TE update). Returns the number
        /// of faces changed; nothing is sent when no face uses the old texture.
        /// </summary>
        public async Task<int> ReplaceSurfaceTextureAsync(Guid id, Guid oldTextureId, Guid newTextureId, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var (_, cachedProperties) = await EnsureCanModifyWithPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                var properties = cachedProperties ?? await GetPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                if (properties.TextureIds.Count == 0)
                {
                    throw new ObjectException("SurfaceTextureFacesUnavailable", id);
                }

                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                SimTextureFace[] faces;
                string mediaUrl;
                lock (_gate)
                {
                    if (_textureEntries.TryGetValue(id, out var entry) == false)
                    {
                        throw new ObjectException("SurfaceTextureEntryUnavailable", id);
                    }

                    mediaUrl = _mediaUrls.TryGetValue(id, out var url) == true ? url : "";
                    try
                    {
                        faces = SimTextureEntries.Decode(entry, properties.TextureIds.Count);
                    }
                    catch (SimTextureEntryException error)
                    {
                        throw new ObjectException(error.Code, id);
                    }
                }

                var changed = 0;
                var firstFace = -1;
                for (var face = 0; face < faces.Length; face++)
                {
                    if (faces[face].TextureId == oldTextureId)
                    {
                        faces[face] = faces[face] with { TextureId = newTextureId };
                        firstFace = firstFace < 0 ? face : firstFace;
                        changed++;
                    }
                }

                if (changed == 0)
                {
                    return 0;
                }

                byte[] encoded;
                try
                {
                    encoded = SimTextureEntries.Encode(faces);
                }
                catch (SimTextureEntryException error)
                {
                    throw new ObjectException(error.Code, id);
                }

                var agent = login();
                await SendObjectAsync(id, MessageId.ObjectImage, SimMessages.ObjectImage(agent.Agent, agent.Session, state.LocalId, mediaUrl, encoded), linked.Token).ConfigureAwait(false);
                await ConfirmSurfaceAsync(id, firstFace, newTextureId, faces, linked.Token).ConfigureAwait(false);
                publish(new ObjectSurfaceUpdatedEvent(new ObjectSurface(id, firstFace, newTextureId, faces.Length)));
                return changed;
            }
            finally
            {
                _mutations.Release();
            }
        }

        public async Task<ObjectSurfaceFace> GetSurfaceFaceAsync(Guid id, int face, CancellationToken token)
        {
            var faces = await GetSurfaceFacesAsync(id, token).ConfigureAwait(false);
            return face < faces.Count ? faces[face] : throw new ObjectException("SurfaceTextureFaceOutOfRange", id);
        }

        public async Task<IReadOnlyList<ObjectSurfaceFace>> GetSurfaceFacesAsync(Guid id, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var properties = await GetPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_textureEntries.TryGetValue(id, out var entry) == false)
                    {
                        throw new ObjectException("SurfaceTextureEntryUnavailable", id);
                    }

                    try
                    {
                        return SimTextureEntries.Decode(entry, properties.TextureIds.Count).Select(ToSurfaceFace).ToArray();
                    }
                    catch (SimTextureEntryException error)
                    {
                        throw new ObjectException(error.Code, id);
                    }
                }
            }
            finally
            {
                _mutations.Release();
            }
        }

        public async Task<ObjectSurfaceFace> SetSurfaceFaceAsync(Guid id, int face, ObjectSurfaceFace value, CancellationToken token)
        {
            ValidateSurfaceFace(value);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var (_, cachedProperties) = await EnsureCanModifyWithPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                var properties = cachedProperties ?? await GetPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                if (properties.TextureIds.Count == 0)
                {
                    throw new ObjectException("SurfaceTextureFacesUnavailable", id);
                }
                if (face >= properties.TextureIds.Count)
                {
                    throw new ObjectException("SurfaceTextureFaceOutOfRange", id);
                }

                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                SimTextureFace[] faces;
                string mediaUrl;
                lock (_gate)
                {
                    if (_textureEntries.TryGetValue(id, out var entry) == false)
                    {
                        throw new ObjectException("SurfaceTextureEntryUnavailable", id);
                    }

                    mediaUrl = _mediaUrls.TryGetValue(id, out var url) == true ? url : "";
                    try
                    {
                        faces = SimTextureEntries.Decode(entry, properties.TextureIds.Count);
                    }
                    catch (SimTextureEntryException error)
                    {
                        throw new ObjectException(error.Code, id);
                    }
                }

                faces[face] = ToSimTextureFace(value);
                byte[] encoded;
                try
                {
                    encoded = SimTextureEntries.Encode(faces);
                }
                catch (SimTextureEntryException error)
                {
                    throw new ObjectException(error.Code, id);
                }

                var agent = login();
                await SendObjectAsync(id, MessageId.ObjectImage, SimMessages.ObjectImage(agent.Agent, agent.Session, state.LocalId, mediaUrl, encoded), linked.Token).ConfigureAwait(false);
                await ConfirmTextureEntryAsync(id, "SetSurfaceFace", entry => MatchesSurfaceFace(entry, face, faces[face], faces.Length), linked.Token).ConfigureAwait(false);
                publish(new ObjectSurfaceFaceUpdatedEvent(id, face, value));
                return value;
            }
            finally
            {
                _mutations.Release();
            }
        }

        public async Task SetSurfaceFacesAsync(Guid id, IReadOnlyList<ObjectSurfaceFace> values, CancellationToken token)
        {
            foreach (var value in values)
            {
                ValidateSurfaceFace(value);
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await EnsureCanModifyWithPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                var faces = values.Select(ToSimTextureFace).ToArray();
                string mediaUrl;
                lock (_gate)
                {
                    mediaUrl = _mediaUrls.TryGetValue(id, out var url) == true ? url : "";
                }

                var agent = login();
                await SendObjectAsync(id, MessageId.ObjectImage, SimMessages.ObjectImage(agent.Agent, agent.Session, state.LocalId, mediaUrl, SimTextureEntries.Encode(faces)), linked.Token).ConfigureAwait(false);
                await ConfirmTextureEntryAsync(id, "SetSurfaceFaces", entry => MatchesSurfaces(entry, faces), linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        private async Task ConfirmTextureEntryAsync(Guid id, string operation, Func<byte[], bool> matches, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(s_timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                    byte[]? entry;
                    lock (_gate)
                    {
                        entry = _textureEntries.TryGetValue(id, out var stored) == true ? stored : null;
                    }

                    if (entry is not null && matches(entry) == true)
                    {
                        return;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), time, linked.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw ReadbackTimeout(id, operation);
            }
            catch (ObjectException error) when (error.Code == "ObjectStateTimeout")
            {
                throw ReadbackTimeout(id, operation);
            }
        }

        private static bool MatchesSurfaceFace(byte[] entry, int face, SimTextureFace expected, int faceCount)
        {
            try
            {
                var faces = SimTextureEntries.Decode(entry, faceCount);
                return face < faces.Length && faces[face] == expected;
            }
            catch (SimTextureEntryException)
            {
                return false;
            }
        }

        private static ObjectSurfaceFace ToSurfaceFace(SimTextureFace face)
        {
            return new ObjectSurfaceFace(
                face.TextureId,
                face.Red,
                face.Green,
                face.Blue,
                face.Alpha,
                face.ScaleS,
                face.ScaleT,
                face.OffsetS,
                face.OffsetT,
                face.Rotation,
                face.BumpShinyFullbright,
                face.MediaFlags,
                face.Glow,
                face.MaterialId);
        }

        private static SimTextureFace ToSimTextureFace(ObjectSurfaceFace face)
        {
            return new SimTextureFace(
                face.TextureId,
                face.Red,
                face.Green,
                face.Blue,
                face.Alpha,
                face.ScaleS,
                face.ScaleT,
                face.OffsetS,
                face.OffsetT,
                face.Rotation,
                face.BumpShinyFullbright,
                face.MediaFlags,
                face.Glow,
                face.MaterialId);
        }

        private static void ValidateSurfaceFace(ObjectSurfaceFace face)
        {
            if (float.IsFinite(face.ScaleS) == false || float.IsFinite(face.ScaleT) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(face), "Texture scales must be finite.");
            }
        }

        private async Task ConfirmSurfaceAsync(Guid id, int face, Guid textureId, SimTextureFace[] expected, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(s_timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                    byte[]? entry;
                    lock (_gate)
                    {
                        entry = _textureEntries.TryGetValue(id, out var stored) == true ? stored : null;
                    }

                    if (entry is not null && MatchesSurfaces(entry, expected) == true)
                    {
                        break;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), time, linked.Token).ConfigureAwait(false);
                }

                var properties = await GetPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                if (properties.TextureIds.Count <= face || properties.TextureIds[face] != textureId)
                {
                    throw ReadbackTimeout(id, "SetSurfaceTexture");
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw ReadbackTimeout(id, "SetSurfaceTexture");
            }
            catch (ObjectException error) when (error.Code == "ObjectStateTimeout")
            {
                throw ReadbackTimeout(id, "SetSurfaceTexture");
            }
            catch (ObjectException error) when (error.Code == "ObjectPropertiesTimeout")
            {
                throw ReadbackTimeout(id, "SetSurfaceTexture");
            }
        }

        private static bool MatchesSurfaces(ReadOnlySpan<byte> entry, SimTextureFace[] expected)
        {
            try
            {
                var faces = SimTextureEntries.Decode(entry, expected.Length);
                return faces.AsSpan().SequenceEqual(expected);
            }
            catch (SimTextureEntryException)
            {
                return false;
            }
        }

        private async Task ReleaseGrabAsync(Guid id, uint localId, TouchSurfaceInfo? surface = null)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2), time);
            var agent = login();
            try
            {
                await SendObjectAsync(id, MessageId.ObjectDeGrab, SimMessages.ObjectDeGrab(agent.Agent, agent.Session, localId, surface), cleanup.Token, reliable: false).ConfigureAwait(false);
            }
            catch (ObjectException error)
            {
                publish(new ObjectOperationUnconfirmedEvent("DeGrab", id, error.Code));
            }
            catch (OperationCanceledException) when (cleanup.IsCancellationRequested == true)
            {
                publish(new ObjectOperationUnconfirmedEvent("DeGrab", id, "DeGrabQueueTimeout"));
            }
        }

        public Task<WorldObjectSnapshot> SetBehaviorAsync(Guid id, ObjectBehavior behavior, CancellationToken token)
        {
            byte[] Encode(LoginData agent, WorldObjectSnapshot state)
            {
                var physics = behavior.Physics ?? ((state.Flags & ObjectFlags.Physics) != 0);
                var temporary = behavior.Temporary ?? ((state.Flags & ObjectFlags.Temporary) != 0);
                var phantom = behavior.Phantom ?? ((state.Flags & ObjectFlags.Phantom) != 0);
                return SimMessages.ObjectBehavior(agent.Agent, agent.Session, state.LocalId, physics, temporary, phantom);
            }

            bool Matches(WorldObjectSnapshot state)
            {
                return (behavior.Physics is null || behavior.Physics == ((state.Flags & ObjectFlags.Physics) != 0))
                    && (behavior.Temporary is null || behavior.Temporary == ((state.Flags & ObjectFlags.Temporary) != 0))
                    && (behavior.Phantom is null || behavior.Phantom == ((state.Flags & ObjectFlags.Phantom) != 0));
            }

            return EditStateAsync(id, "SetBehavior", MessageId.ObjectFlagUpdate, Encode, Matches, token);
        }

        private async Task<WorldObjectSnapshot> EditStateAsync(Guid id, string operation, MessageId message,
            Func<LoginData, WorldObjectSnapshot, byte[]> encode, Func<WorldObjectSnapshot, bool> matches, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await EnsureCanModifyAsync(id, linked.Token).ConfigureAwait(false);
                var observed = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (operation == "SetPrimitiveKind" && observed.Kind is null)
                {
                    throw new ObjectException("PrimitiveShapeNotSupported", id);
                }

                await SendObjectAsync(id, message, encode(login(), observed), linked.Token).ConfigureAwait(false);
                return await ConfirmStateAsync(id, operation, matches, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        private async Task<WorldObjectSnapshot> ConfirmStateAsync(Guid id, string operation, Func<WorldObjectSnapshot, bool> matches, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(s_timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var current = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                    if (matches(current) == true)
                    {
                        return current;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), time, linked.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw ReadbackTimeout(id, operation);
            }
            catch (ObjectException error) when (error.Code == "ObjectStateTimeout")
            {
                throw ReadbackTimeout(id, operation);
            }
        }

        /// <summary>
        /// Confirms a linked part's region position, composing the root transform with the part's parent-relative
        /// Position. A full refresh also fetches the root so both values describe the same update window.
        /// </summary>
        private async Task<WorldObjectSnapshot> ConfirmLinkedWorldPositionAsync(Guid id, Vector3 expectedWorld, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(s_timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var current = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                    if (current.ParentLocalId != 0
                        && TryGetRoot(id, out var root) == true
                        && root.Position is { } rootPosition
                        && root.Rotation is { } rootRotation
                        && current.Position is { } partPosition
                        && Vector3.DistanceSquared(rootPosition + Vector3.Transform(partPosition, rootRotation), expectedWorld) <= 0.25f * 0.25f)
                    {
                        return current;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), time, linked.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw ReadbackTimeout(id, "Drag");
            }
            catch (ObjectException error) when (error.Code == "ObjectStateTimeout")
            {
                throw ReadbackTimeout(id, "Drag");
            }
        }

        private ObjectException ReadbackTimeout(Guid id, string operation)
        {
            var code = operation switch
            {
                "SetTransform" => "ObjectTransformReadbackTimeout",
                "SetMaterial" => "ObjectMaterialReadbackTimeout",
                "SetClickAction" => "ObjectClickActionReadbackTimeout",
                "SetSaleInfo" => "ObjectSaleInfoReadbackTimeout",
                "Drag" => "ObjectDragReadbackTimeout",
                "SetSurfaceTexture" => "ObjectSurfaceReadbackTimeout",
                "SetBehavior" => "ObjectBehaviorReadbackTimeout",
                "SetPrimitiveKind" => "ObjectShapeReadbackTimeout",
                "SetShapeParameters" => "ObjectShapeParametersReadbackTimeout",
                "SetExtraParams" => "ObjectExtraParamsReadbackTimeout",
                "SetOwner" => "ObjectOwnerReadbackTimeout",
                "SetGroup" => "ObjectGroupReadbackTimeout",
                "SetIncludeInSearch" => "ObjectSearchReadbackTimeout",
                "Attach" => "ObjectAttachReadbackTimeout",
                "DropAttachment" => "ObjectDropReadbackTimeout",
                "Link" => "ObjectLinkReadbackTimeout",
                "Unlink" => "ObjectUnlinkReadbackTimeout",
                "SetPermissions" => "ObjectPermissionsReadbackTimeout",
                "SetName" or "SetDescription" => "ObjectMetadataReadbackTimeout",
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            };
            publish(new ObjectOperationUnconfirmedEvent(operation, id, code));
            return new ObjectException(code, id);
        }

        private static bool MatchesTransform(WorldObjectSnapshot current, ObjectTransform requested)
        {
            return MatchesTransform(current, requested.Position, requested.Rotation, requested.Scale);
        }

        private static bool MatchesTransform(WorldObjectSnapshot current, ObjectPartTransform requested)
        {
            return MatchesTransform(current, requested.Position, requested.Rotation, requested.Scale);
        }

        private static bool MatchesTransform(WorldObjectSnapshot current, Vector3? position, Quaternion? rotation, Vector3? scale)
        {
            const float PositionToleranceSquared = 0.02f * 0.02f;
            const float ScaleToleranceSquared = 0.001f * 0.001f;
            const float MinimumRotationDot = 0.999999f;
            if (position is { } requestedPosition && (current.Position is not { } observedPosition || Vector3.DistanceSquared(requestedPosition, observedPosition) > PositionToleranceSquared))
            {
                return false;
            }
            if (scale is { } requestedScale && (current.Scale is not { } observedScale || Vector3.DistanceSquared(requestedScale, observedScale) > ScaleToleranceSquared))
            {
                return false;
            }
            if (rotation is { } requestedRotation
                && (current.Rotation is not { } observedRotation
                    || MathF.Abs(Quaternion.Dot(Quaternion.Normalize(requestedRotation), Quaternion.Normalize(observedRotation))) < MinimumRotationDot))
            {
                return false;
            }

            return true;
        }

        public async Task<ObjectProperties> GetPropertiesAsync(Guid id, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            var observed = Find(id);
            var received = new TaskCompletionSource<ObjectProperties>(TaskCreationOptions.RunContinuationsAsynchronously);
            await EnterReadsAsync([id], [received], linked.Token).ConfigureAwait(false);

            var selectionRequested = false;
            var explicitSelection = IsExplicitlySelected(id);
            try
            {
                var agent = login();
                selectionRequested = true;
                await SendObjectAsync(id, MessageId.ObjectSelect, SimMessages.ObjectIds(agent.Agent, agent.Session, [observed.LocalId]), linked.Token).ConfigureAwait(false);
                return await received.Task.WaitAsync(s_timeout, time, linked.Token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new ObjectException("ObjectPropertiesTimeout", id);
            }
            finally
            {
                LeaveRead(id, received);

                if (selectionRequested == true && explicitSelection == false && sessionToken.IsCancellationRequested == false)
                {
                    var agent = login();
                    try
                    {
                        await SendObjectAsync(id, MessageId.ObjectDeselect, SimMessages.ObjectIds(agent.Agent, agent.Session, [observed.LocalId]), sessionToken).ConfigureAwait(false);
                    }
                    catch (ObjectException error)
                    {
                        publish(new ObjectOperationUnconfirmedEvent("Deselect", id, error.Code));
                    }
                    catch (OperationCanceledException) when (sessionToken.IsCancellationRequested == true)
                    {
                        publish(new ObjectOperationUnconfirmedEvent("Deselect", id, "ObjectSessionClosed"));
                    }
                }
            }
        }

        /// <summary>
        /// Waits until nothing else reads these objects' properties, then registers <paramref name="reads"/> for the answers.
        /// A running read is not shared: its answer may be from before an edit that this caller wants to see.
        /// </summary>
        private async Task EnterReadsAsync(IReadOnlyList<Guid> ids, TaskCompletionSource<ObjectProperties>[] reads, CancellationToken cancellationToken)
        {
            while (true)
            {
                Task running;
                Guid busy;
                lock (_gate)
                {
                    // All or none: two callers that each held a part would wait for each other
                    busy = ids.FirstOrDefault(_reads.ContainsKey);
                    if (busy == Guid.Empty)
                    {
                        for (var index = 0; index < ids.Count; index++)
                        {
                            _reads.Add(ids[index], reads[index]);
                        }

                        return;
                    }

                    running = _reads[busy].Task;
                }

                try
                {
                    await Task.WhenAny(running).WaitAsync(s_timeout, time, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    throw new ObjectException("ObjectPropertiesRequestInProgress", busy);
                }

                // Its owner takes it out of the table right after the answer
                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            }
        }

        private void LeaveRead(Guid id, TaskCompletionSource<ObjectProperties> received)
        {
            lock (_gate)
            {
                if (_reads.TryGetValue(id, out var current) && current == received)
                {
                    _reads.Remove(id);
                }
            }

            // Wakes the next reader when no answer came
            received.TrySetCanceled();
        }

        private bool IsPermissionRoot(WorldObjectSnapshot state) =>
            state.ParentLocalId == 0 || IsWornAttachmentRoot(state);

        /// <summary>
        /// A worn attachment's linkset root is parented directly to its avatar. Its children are parented to
        /// prims and still reject root-only edits, matching the viewer's root-only selection semantics.
        /// </summary>
        private bool IsWornAttachmentRoot(WorldObjectSnapshot state)
        {
            if (state.ParentLocalId == 0)
            {
                return false;
            }

            if (_avatarLocalId?.Invoke() is uint avatarLocalId
                && avatarLocalId != 0
                && state.ParentLocalId == avatarLocalId)
            {
                return true;
            }

            var parent = GetByLocalId(state.RegionHandle, state.ParentLocalId);
            return parent is { Pcode: 47 };
        }

        public async Task<ObjectProperties> SetPermissionsAsync(Guid id, ObjectPermissionChange change, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var properties = await EnsureOwnedAsync(id, linked.Token).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (IsPermissionRoot(state) == false)
                {
                    throw new ObjectException("PermissionsRequireRootObject", id);
                }

                if (change.RequiresOverride && change.Override == false)
                {
                    throw new ObjectException("ObjectPermissionFieldRequiresOverride", id);
                }

                var mask = (uint)change.Mask;
                var granted = change.Grantable(properties);
                if (change.Enabled == true && change.Field != ObjectPermissionField.Owner && granted != mask)
                {
                    throw new ObjectException("ObjectPermissionNotGrantedToOwner", id);
                }
                const uint CopyAndTransfer = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer);
                if (change.Field == ObjectPermissionField.Everyone
                    && change.Enabled == true
                    && (change.Mask & ObjectPermissionBits.Copy) != 0
                    && (properties.OwnerMask & CopyAndTransfer) != CopyAndTransfer)
                {
                    throw new ObjectException("EveryoneCopyRequiresOwnerCopyAndTransfer", id);
                }

                var currentMask = PermissionMask(properties, change.Field);
                var expectedMask = change.Enabled == true ? currentMask | granted : currentMask & ~mask;
                if (change.Field == ObjectPermissionField.NextOwner && (expectedMask & CopyAndTransfer) == 0)
                {
                    throw new ObjectException("NextOwnerRequiresCopyOrTransfer", id);
                }

                var agent = login();
                var body = SimMessages.ObjectPermissions(agent.Agent, agent.Session, state.LocalId, (byte)change.Field, change.Enabled, mask, change.Override);
                await SendObjectAsync(id, MessageId.ObjectPermissions, body, linked.Token).ConfigureAwait(false);
                return await ConfirmPropertiesAsync(id, "SetPermissions", result => PermissionMask(result, change.Field) == expectedMask, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        /// <summary>
        /// Applies one permission change to several roots in one ObjectPermissions message per region. The viewer's
        /// Base/Owner rows are god-only and always set HeaderData.Override, except for locking.
        /// </summary>
        public async Task<IReadOnlyList<ObjectProperties>> SetPermissionsBatchAsync(IReadOnlyList<Guid> ids, ObjectPermissionChange change, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(ids);
            if (ids.Count is 0 or > ObjectEditBatchLimit)
            {
                throw new ArgumentOutOfRangeException(nameof(ids), "Supply 1-254 objects.");
            }
            if (change.RequiresOverride && change.Override == false)
            {
                throw new ArgumentException("This change of the Base or Owner permission row requires Override.", nameof(change));
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var states = new List<WorldObjectSnapshot>(ids.Count);
                var expected = new List<(Guid Id, uint Mask)>(ids.Count);
                foreach (var id in ids.Distinct())
                {
                    var properties = await EnsureOwnedAsync(id, linked.Token).ConfigureAwait(false);
                    var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                    if (IsPermissionRoot(state) == false)
                    {
                        throw new ObjectException("PermissionsRequireRootObject", id);
                    }

                    var mask = (uint)change.Mask;
                    var granted = change.Grantable(properties);
                    if (change.Enabled == true && change.Field != ObjectPermissionField.Owner && granted != mask)
                    {
                        throw new ObjectException("ObjectPermissionNotGrantedToOwner", id);
                    }
                    const uint CopyAndTransfer = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer);
                    if (change.Field == ObjectPermissionField.Everyone
                        && change.Enabled == true
                        && (change.Mask & ObjectPermissionBits.Copy) != 0
                        && (properties.OwnerMask & CopyAndTransfer) != CopyAndTransfer)
                    {
                        throw new ObjectException("EveryoneCopyRequiresOwnerCopyAndTransfer", id);
                    }

                    var currentMask = PermissionMask(properties, change.Field);
                    var expectedMask = change.Enabled == true ? currentMask | granted : currentMask & ~mask;
                    if (change.Field == ObjectPermissionField.NextOwner && (expectedMask & CopyAndTransfer) == 0)
                    {
                        throw new ObjectException("NextOwnerRequiresCopyOrTransfer", id);
                    }

                    states.Add(state);
                    expected.Add((id, expectedMask));
                }

                var agent = login();
                foreach (var region in states.GroupBy(state => state.RegionHandle))
                {
                    foreach (var chunk in region.Chunk(ObjectEditBatchLimit))
                    {
                        var body = SimMessages.ObjectPermissions(agent.Agent, agent.Session,
                            chunk.Select(state => (state.LocalId, (byte)change.Field, change.Enabled, (uint)change.Mask)).ToArray(),
                            change.Override);
                        await sendToRegion(region.Key, MessageId.ObjectPermissions, body, true, linked.Token).ConfigureAwait(false);
                    }
                }

                var confirmed = new List<ObjectProperties>(states.Count);
                foreach (var (id, expectedMask) in expected)
                {
                    confirmed.Add(await ConfirmPropertiesAsync(id, "SetPermissions", result => PermissionMask(result, change.Field) == expectedMask, linked.Token).ConfigureAwait(false));
                }

                return confirmed;
            }
            finally
            {
                _mutations.Release();
            }
        }

        private static uint PermissionMask(ObjectProperties properties, ObjectPermissionField field)
        {
            return field switch
            {
                ObjectPermissionField.Base => properties.BaseMask,
                ObjectPermissionField.Owner => properties.OwnerMask,
                ObjectPermissionField.Group => properties.GroupMask,
                ObjectPermissionField.Everyone => properties.EveryoneMask,
                ObjectPermissionField.NextOwner => properties.NextOwnerMask,
                _ => throw new ArgumentOutOfRangeException(nameof(field)),
            };
        }

        public async Task<ObjectProperties> SetTextAsync(Guid id, string text, bool description, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                if (description == false && string.IsNullOrEmpty(text) == true)
                {
                    throw new ArgumentException("The viewer does not send an empty object name.", nameof(text));
                }
                await EnsureCanModifyAsync(id, linked.Token).ConfigureAwait(false);
                var observed = Find(id);
                var agent = login();
                var message = description ? MessageId.ObjectDescription : MessageId.ObjectName;
                await SendObjectAsync(id, message, SimMessages.ObjectText(agent.Agent, agent.Session, observed.LocalId, text), linked.Token).ConfigureAwait(false);
                var operation = description == true ? "SetDescription" : "SetName";
                return await ConfirmPropertiesAsync(id, operation,
                    properties => string.Equals(description == true ? properties.Description : properties.Name, text, StringComparison.Ordinal), linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        private async Task<ObjectProperties> ConfirmPropertiesAsync(Guid id, string operation, Func<ObjectProperties, bool> matches, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(s_timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var properties = await GetPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                    if (matches(properties) == true)
                    {
                        return properties;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), time, linked.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw ReadbackTimeout(id, operation);
            }
            catch (ObjectException error) when (error.Code == "ObjectPropertiesTimeout")
            {
                throw ReadbackTimeout(id, operation);
            }
        }

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken)
        {
            return DeleteAsync(id, force: false, cancellationToken);
        }

        public async Task DeleteAsync(Guid id, bool force, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            var removed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                var properties = await GetPropertiesAsync(id, linked.Token).ConfigureAwait(false);
                var observed = Find(id);
                if (force == false && properties.OwnerId == Guid.Empty && properties.GroupId != Guid.Empty)
                {
                    // What the group owns goes by the member's powers, as for every other way into the Trash
                    await EnsureCanDeRezAsync(observed with { Properties = properties }, ObjectDeRezDestination.Trash, linked.Token).ConfigureAwait(false);
                }
                else if (properties.OwnerId != login().Agent)
                {
                    throw new ObjectException("ObjectNotOwned", id);
                }

                if (observed.ParentLocalId != 0)
                {
                    throw new ObjectException("DeleteRequiresRootObject", id);
                }

                var agent = login();
                MessageId kind;
                byte[] body;
                if (force == true)
                {
                    kind = MessageId.ObjectDelete;
                    body = SimMessages.ObjectIds(agent.Agent, agent.Session, [observed.LocalId], delete: true, force: true);
                }
                else
                {
                    // The Delete key derezzes to Trash with SEND_ONLY_ROOTS, count 1 and number 1
                    // (llselectmgr.cpp:4268-4275, packDeRezHeader at 5582-5584); ObjectDelete Force=false
                    // is never sent by the viewer outside the god-only force-delete path.
                    var trash = _trash?.Invoke() ?? Guid.Empty;
                    if (trash == Guid.Empty)
                    {
                        throw new InvalidOperationException("The personal inventory does not identify a Trash folder.");
                    }

                    var transaction = Guid.NewGuid();
                    kind = MessageId.DeRezObject;
                    body = SimMessages.DeRezObject(agent.Agent, agent.Session, activeGroup(), (byte)ObjectDeRezDestination.Trash, trash, transaction, 1, 1, [observed.LocalId]);
                    publish(new ObjectDeRezRequestedEvent(transaction, ObjectDeRezDestination.Trash, Array.AsReadOnly([id])));
                }

                lock (_gate)
                {
                    _deletes.Add(id, removed);
                }

                await SendObjectAsync(id, kind, body, linked.Token).ConfigureAwait(false);
                await removed.Task.WaitAsync(s_timeout, time, linked.Token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                publish(new ObjectOperationUnconfirmedEvent("Delete", id, "ObjectRemovalTimeout"));
                throw new ObjectException("ObjectRemovalTimeout", id);
            }
            finally
            {
                lock (_gate)
                {
                    _deletes.Remove(id);
                }

                _mutations.Release();
            }
        }

        internal async Task<ObjectProperties> EnsureOwnedAsync(Guid id, CancellationToken token, bool requireModify = false)
        {
            var properties = await GetPropertiesAsync(id, token).ConfigureAwait(false);
            if (properties.OwnerId != login().Agent)
            {
                throw new ObjectException("ObjectNotOwned", id);
            }
            if (requireModify == true && (properties.OwnerMask & (1u << 14)) == 0)
            {
                throw new ObjectException("ObjectNotModifiable", id);
            }

            return properties;
        }

        /// <summary>
        /// Matches LLViewerObject::permModify(): the simulator sets FLAGS_OBJECT_MODIFY from the agent's effective rights,
        /// including group-owned objects modified under the active group, and linked children inherit the root's flag.
        /// </summary>
        internal async Task<WorldObjectSnapshot> EnsureCanModifyAsync(Guid id, CancellationToken token)
        {
            var (state, _) = await EnsureCanModifyWithPropertiesAsync(id, token).ConfigureAwait(false);
            return state;
        }

        /// <summary>
        /// Effective-modify gate that also returns the property read when the update flags forced a fallback, so callers
        /// that need both permission and properties do not select the object twice.
        /// </summary>
        internal async Task<(WorldObjectSnapshot State, ObjectProperties? Properties)> EnsureCanModifyWithPropertiesAsync(Guid id, CancellationToken token)
        {
            var state = Find(id);
            if (EffectiveFlag(state, ObjectFlags.CanModify) == true)
            {
                return (state, null);
            }

            // Update flags are authoritative. Fall back to a property read when a fixture or an older update omitted
            // them, accepting either personal or active-group modify rights as the simulator would compute them.
            var properties = await GetPropertiesAsync(id, token).ConfigureAwait(false);
            var groupId = activeGroup();
            var personal = properties.OwnerId == login().Agent && (properties.OwnerMask & (uint)ObjectPermissionBits.Modify) != 0;
            var group = properties.GroupId != Guid.Empty && properties.GroupId == groupId
                && (properties.GroupMask & (uint)ObjectPermissionBits.Modify) != 0;
            if (personal == false && group == false)
            {
                throw new ObjectException(properties.OwnerId == login().Agent ? "ObjectNotModifiable" : "ObjectNotOwned", id);
            }

            return (state, properties);
        }

        /// <summary>Matches LLViewerObject::permMove(): the simulator sets FLAGS_OBJECT_MOVE for effective move rights.</summary>
        internal async Task<WorldObjectSnapshot> EnsureCanMoveAsync(Guid id, CancellationToken token)
        {
            var state = Find(id);
            if (EffectiveFlag(state, ObjectFlags.CanMove) == true)
            {
                return state;
            }

            var properties = await GetPropertiesAsync(id, token).ConfigureAwait(false);
            var groupId = activeGroup();
            var personal = properties.OwnerId == login().Agent && (properties.OwnerMask & (uint)ObjectPermissionBits.Move) != 0;
            var group = properties.GroupId != Guid.Empty && properties.GroupId == groupId
                && (properties.GroupMask & (uint)ObjectPermissionBits.Move) != 0;
            if (personal == false && group == false)
            {
                throw new ObjectException(properties.OwnerId == login().Agent ? "ObjectNotMovable" : "ObjectNotOwned", id);
            }

            return state;
        }

        /// <summary>Matches LLViewerObject::allowOpen(): the inventory panel opens for an owner or an effective modifier.</summary>
        internal async Task<WorldObjectSnapshot> EnsureCanReadInventoryAsync(Guid id, CancellationToken token)
        {
            var state = Find(id);
            if (EffectiveFlag(state, ObjectFlags.OwnedByYou) == true || EffectiveFlag(state, ObjectFlags.CanModify) == true)
            {
                return state;
            }

            var properties = await GetPropertiesAsync(id, token).ConfigureAwait(false);
            var groupId = activeGroup();
            var owner = properties.OwnerId == login().Agent;
            var groupModify = properties.GroupId != Guid.Empty && properties.GroupId == groupId
                && (properties.GroupMask & (uint)ObjectPermissionBits.Modify) != 0;
            var personalModify = owner && (properties.OwnerMask & (uint)ObjectPermissionBits.Modify) != 0;
            if (owner == false && groupModify == false && personalModify == false)
            {
                throw new ObjectException("ObjectNotOwned", id);
            }

            return state;
        }

        private bool EffectiveFlag(WorldObjectSnapshot state, ObjectFlags flag)
        {
            if (state.ParentLocalId == 0)
            {
                return (state.Flags & flag) != 0;
            }

            lock (_gate)
            {
                if (_localIds.TryGetValue((state.RegionHandle, state.ParentLocalId), out var parentId) == true
                    && _objects.TryGetValue(parentId, out var parent) == true)
                {
                    return (parent.Flags & flag) != 0;
                }
            }

            return (state.Flags & flag) != 0;
        }

        internal async Task<T> RunInventoryMutationAsync<T>(Guid? id, string operation, Func<CancellationToken, Task<T>> mutation, CancellationToken token)
        {
            return await RunMutationAsync(id, operation, mutation, token).ConfigureAwait(false);
        }

        internal async Task<T> RunMutationAsync<T>(Guid? id, string operation, Func<CancellationToken, Task<T>> mutation, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                return await mutation(linked.Token).ConfigureAwait(false);
            }
            catch (ObjectException error)
            {
                publish(new ObjectOperationUnconfirmedEvent(operation, id ?? error.ObjectId, error.Code));
                throw;
            }
            catch (GridException error)
            {
                publish(new ObjectOperationUnconfirmedEvent(operation, id, error.Code.ToString()));
                throw;
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested == true)
            {
                publish(new ObjectOperationUnconfirmedEvent(operation, id, "Canceled"));
                throw;
            }
            finally
            {
                _mutations.Release();
            }
        }

        /// <summary>
        /// The object and all it is linked to upwards: a mute of any of them covers the object. The official
        /// get_object_to_mute_from_id (llmutelist.cpp:70) looks at the parent only, but not at one's own avatar.
        /// </summary>
        internal IReadOnlyList<Guid> GetMuteTargetIds(Guid id)
        {
            var targets = new List<Guid>(3) { id };
            lock (_gate)
            {
                while (TryGetParentId(targets[^1], out var parent) == true && targets.Contains(parent) == false)
                {
                    targets.Add(parent);
                }
            }

            return targets;
        }

        /// <summary>True when an avatar wears the object. What is worn gets a new id every time its owner signs in.</summary>
        internal bool IsWorn(Guid id)
        {
            var root = GetMuteTargetIds(id)[^1];
            lock (_gate)
            {
                // Avatars are not among the objects: the root of what is worn has a parent all the same
                return _objects.TryGetValue(root, out var state) == true && state.ParentLocalId != 0 && state.AttachmentState is not (null or 0);
            }
        }

        private bool TryGetParentId(Guid id, out Guid parent)
        {
            parent = Guid.Empty;
            return _objects.TryGetValue(id, out var state) == true
                && state.ParentLocalId != 0
                && _localIds.TryGetValue((state.RegionHandle, state.ParentLocalId), out parent) == true;
        }

        internal WorldObjectSnapshot? GetByLocalId(ulong regionHandle, uint localId)
        {
            lock (_gate)
            {
                if (_localIds.TryGetValue((regionHandle, localId), out var id) == true && _objects.TryGetValue(id, out var found) == true
                    && found.LocalId == localId && found.RegionHandle == regionHandle)
                {
                    return found;
                }
                return null;
            }
        }

        /// <summary>
        /// Applies NameValuePair additions/replacements or RemoveNameValuePair removals to an observed object and
        /// publishes the updated snapshot. Additions respect the viewer's read-only name protection.
        /// </summary>
        internal void ApplyNameValues(Guid id, IReadOnlyList<string> pairs, bool remove)
        {
            lock (_publishOrder)
            {
                try
                {
                    ApplyNameValuesLocked(id, pairs, remove);
                }
                finally
                {
                    DeliverPending();
                }
            }
        }

        private void ApplyNameValuesLocked(Guid id, IReadOnlyList<string> pairs, bool remove)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(id, out var observed) == false)
                {
                    return;
                }

                var values = observed.NameValues is null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(observed.NameValues, StringComparer.Ordinal);
                var readOnly = observed.ReadOnlyNameValues is null
                    ? new HashSet<string>(StringComparer.Ordinal)
                    : new HashSet<string>(observed.ReadOnlyNameValues, StringComparer.Ordinal);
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

                    if (SimMessages.TryParseNameValuePair(pair, out var key, out var value, out var isReadOnly) == false)
                    {
                        continue;
                    }
                    if (values.ContainsKey(key) == true && readOnly.Contains(key) == true)
                    {
                        continue;
                    }

                    values[key] = value;
                    if (isReadOnly == true)
                    {
                        readOnly.Add(key);
                    }
                    else
                    {
                        readOnly.Remove(key);
                    }
                    changed = true;
                }

                if (changed == false)
                {
                    return;
                }

                var current = observed with
                {
                    NameValues = values,
                    ReadOnlyNameValues = readOnly.Count > 0 ? readOnly : null,
                };
                SetObject(id, current);
                Enqueue(new ObjectChangedEvent(SceneChange.Updated, current));
            }
        }

        internal WorldObjectSnapshot GetStateSnapshot(Guid id)
        {
            return Find(id);
        }

        internal Task SendAsync(MessageId message, byte[] body, CancellationToken token)
        {
            return send(message, body, token);
        }

        internal Task SendToObjectRegionAsync(Guid id, MessageId message, byte[] body, CancellationToken token)
        {
            return SendObjectAsync(id, message, body, token);
        }

        /// <summary>
        /// Addresses an object message to the region that owns the object, matching the viewer's use of the object's
        /// region host. Unobserved objects fall back to the active circuit, which is also where a newly seen object
        /// necessarily lives.
        /// </summary>
        private Task SendObjectAsync(Guid id, MessageId message, byte[] body, CancellationToken token, bool reliable = true)
        {
            return TryGetRegionHandle(id, out var regionHandle) == true
                ? sendToRegion(regionHandle, message, body, reliable, token)
                : send(message, body, token);
        }

        internal Task<WorldObjectSnapshot> ConfirmExtraParamsAsync(Guid id, Func<WorldObjectSnapshot, bool> matches, CancellationToken token)
        {
            return ConfirmStateAsync(id, "SetExtraParams", matches, token);
        }

        internal Task<WorldObjectSnapshot> ConfirmObservedStateAsync(Guid id, string operation, Func<WorldObjectSnapshot, bool> matches, CancellationToken token)
        {
            return ConfirmStateAsync(id, operation, matches, token);
        }

        private WorldObjectSnapshot Find(Guid id)
        {
            lock (_gate)
            {
                return _objects.TryGetValue(id, out var found) ? found : throw new ObjectException("ObjectNotObserved", id);
            }
        }

        internal bool TryGetRoot(Guid id, out WorldObjectSnapshot found)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(id, out found!) == false)
                {
                    return false;
                }

                WalkToRoot(ref found);
                return true;
            }
        }

        /// <summary>Resolves a local id in one region and walks to its linkset root.</summary>
        internal bool TryGetRootByLocalId(ulong regionHandle, uint localId, out WorldObjectSnapshot found)
        {
            lock (_gate)
            {
                if (_localIds.TryGetValue((regionHandle, localId), out var id) == false
                    || _objects.TryGetValue(id, out found!) == false)
                {
                    found = null!;
                    return false;
                }

                WalkToRoot(ref found);
                return true;
            }
        }

        private void WalkToRoot(ref WorldObjectSnapshot found)
        {
            while (found.ParentLocalId != 0)
            {
                if (_localIds.TryGetValue((found.RegionHandle, found.ParentLocalId), out var parentId) == false
                    || _objects.TryGetValue(parentId, out var parent) == false)
                {
                    break;
                }

                found = parent;
            }
        }

        internal bool TryGetObserved(Guid id, out WorldObjectSnapshot found)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(id, out found!) == true)
                {
                    return true;
                }
            }

            found = null!;
            return false;
        }

        /// <summary>
        /// Stores the sound state LLViewerObject::setAttachedSound keeps; a null sound id clears a previous loop.
        /// Returns false when the object has not been observed yet (the caller postpones like process_attached_sound).
        /// </summary>
        internal bool ApplyAttachedSound(Guid id, Guid soundId, Guid ownerId, float gain, byte flags)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(id, out var current) == false)
                {
                    return false;
                }

                SetObject(id, current with
                {
                    AttachedSoundId = soundId,
                    AttachedSoundOwnerId = ownerId,
                    AttachedSoundGain = gain,
                    AttachedSoundFlags = flags,
                });
                return true;
            }
        }

        internal bool ApplyAttachedSoundGain(Guid id, float gain)
        {
            lock (_gate)
            {
                if (_objects.TryGetValue(id, out var current) == false)
                {
                    return false;
                }

                SetObject(id, current with { AttachedSoundGain = gain });
                return true;
            }
        }

        /// <summary>
        /// Composes a part's parent-relative Position and Rotation through its ancestors, matching the viewer's
        /// getPositionAgent/getRotation for linked parts.
        /// </summary>
        internal bool TryGetWorldTransform(Guid id, out Vector3 position, out Quaternion rotation, bool requireCompleteHierarchy = false)
        {
            position = default;
            rotation = Quaternion.Identity;
            lock (_gate)
            {
                if (_objects.TryGetValue(id, out var current) == false || current.Position is not { } partPosition)
                {
                    return false;
                }

                position = partPosition;
                rotation = current.Rotation ?? Quaternion.Identity;
                HashSet<Guid>? visited = null;
                while (current.ParentLocalId != 0)
                {
                    if ((visited ??= []).Add(current.Id) == false
                        || _localIds.TryGetValue((current.RegionHandle, current.ParentLocalId), out var parentId) == false
                        || _objects.TryGetValue(parentId, out var parent) == false
                        || parent.Position is not { } parentPosition)
                    {
                        return requireCompleteHierarchy == false;
                    }

                    var parentRotation = parent.Rotation ?? Quaternion.Identity;
                    position = parentPosition + Vector3.Transform(position, parentRotation);
                    rotation = parentRotation * rotation;
                    current = parent;
                }

                return true;
            }
        }

        public void Observe(Packet packet, ulong region, ObjectUpdateRows rows = default)
        {
            (uint LocalId, byte CacheMissType)[]? requested;
            PrepareCachedRows(packet, region);
            lock (_publishOrder)
            {
                try
                {
                    requested = ObserveLocked(packet, region, rows);
                }
                finally
                {
                    // State is already updated; subscribers are notified after _gate is released.
                    DeliverPending();
                }
            }

            if (requested is not null)
            {
                _ = RequestCachedObjectsAsync(region, requested);
            }
        }

        /// <summary>
        /// Has the object cache read what it needs for the rows that will be looked up. It may be a whole region's file, and
        /// under <see cref="_gate"/> the window's thread would wait for it.
        /// </summary>
        private void PrepareCachedRows(Packet packet, ulong region)
        {
            if (objectCache is null
                || packet.Message != MessageId.ObjectUpdateCached
                || SimMessages.TryReadCachedObjects(packet.Body, region, out var cached) == false)
            {
                return;
            }

            SimMessages.SimCachedObject[] unknown;
            lock (_gate)
            {
                unknown = [.. cached.Where(row => _crcs.TryGetValue((region, row.LocalId), out var crc) == false || crc != row.Crc)];
            }

            foreach (var row in unknown)
            {
                objectCache.Prepare(region, row.LocalId, row.Crc);
            }
        }

        /// <summary>Applies one object packet under <see cref="_gate"/> and returns the cache-miss rows to request.</summary>
        private (uint LocalId, byte CacheMissType)[]? ObserveLocked(Packet packet, ulong region, ObjectUpdateRows rows)
        {
            (uint LocalId, byte CacheMissType)[]? requestedRows = null;
            lock (_gate)
            {
                if (packet.Message is MessageId.ObjectUpdate or MessageId.ObjectUpdateCompressed)
                {
                    if (rows.TryGetObjects(packet, region, out var objects) == false)
                    {
                        return null;
                    }

                    foreach (var row in objects)
                    {
                        if (row.IsAvatar == true || row.Id == Guid.Empty)
                        {
                            continue;
                        }

                        var key = (region, row.LocalId);
                        _crcs[key] = row.Crc;
                        var added = _objects.TryGetValue(row.Id, out var previous) == false;
                        if (previous is not null && (previous.LocalId != row.LocalId || previous.RegionHandle != region))
                        {
                            _localIds.Remove((previous.RegionHandle, previous.LocalId));
                            _terseSequences.Remove((previous.RegionHandle, previous.LocalId));
                        }

                        if (_localIds.TryGetValue(key, out var oldId) == true && oldId != row.Id)
                        {
                            Remove(oldId);
                        }

                        _localIds[key] = row.Id;
                        _cachedRequests.Remove(key);
                        var textureEntry = previous?.TextureEntry;
                        if (row.TextureEntry.IsEmpty == false)
                        {
                            textureEntry = ShareTextureEntry(row.TextureEntry.Span, previous?.TextureEntry,
                                _textureEntries.TryGetValue(row.Id, out var storedEntry) == true ? storedEntry : null);
                            _textureEntries[row.Id] = textureEntry;
                        }
                        if (row.HasMediaUrl == true)
                        {
                            // An empty MediaURL is the viewer's media clear; a compressed update without the
                            // flag carries no URL and checkMediaURL("") also clears it.
                            if (string.IsNullOrEmpty(row.MediaUrl) == true)
                            {
                                _mediaUrls.Remove(row.Id);
                            }
                            else
                            {
                                _mediaUrls[row.Id] = row.MediaUrl;
                            }
                        }
                        else if (packet.Message == MessageId.ObjectUpdateCompressed)
                        {
                            _mediaUrls.Remove(row.Id);
                        }
                        // A newer terse update keeps its transform over an older full row, but only while the parent is
                        // unchanged: after a re-parent the previous position and rotation are in another frame.
                        var reparented = previous is not null && previous.ParentLocalId != row.ParentId;
                        var transformIsOlder = reparented == false
                            && _terseSequences.TryGetValue(key, out var lastTerse) == true && unchecked((int)(packet.Sequence - lastTerse)) <= 0;
                        var position = transformIsOlder ? previous?.Position : row.Position ?? (reparented ? null : previous?.Position);
                        var rotation = transformIsOlder ? previous?.Rotation : row.Rotation ?? (reparented ? null : previous?.Rotation);
                        var pcode = row.Pcode ?? previous?.Pcode;
                        // Every full or compressed update replaces it, also with nothing (llviewerobject.cpp:1467-1500,1824-1843):
                        // that is how an object that was unlinked loses its count of parts
                        var genericData = row.GenericData;
                        int? linksetPrimCount = null;
                        if (genericData.IsEmpty == false && row.IsAvatar == false && pcode != 0x6F && pcode != 0xFF)
                        {
                            // Trees carry a genome; every other object's first generic byte is the linkset prim count.
                            linksetPrimCount = genericData.Span[0];
                        }

                        // A sculpted prim still carries volume parameters (path/profile curves drive
                        // its UV layout), but it has no editable primitive-preset kind.
                        var sculpted = (row.ExtraParams ?? previous?.ExtraParams)?.Sculpt is not null;
                        var current = new WorldObjectSnapshot(
                            row.Id,
                            region,
                            row.LocalId,
                            row.ParentId,
                            position,
                            rotation,
                            row.Scale ?? previous?.Scale,
                            (ObjectFlags)row.UpdateFlags,
                            previous?.Properties)
                        {
                            Pcode = pcode,
                            GenericData = genericData,
                            LinksetPrimCount = linksetPrimCount,
                            // A full update always carries the sound block (a null id clears it); a compressed update
                            // only when its flag 0x10 is present, otherwise the previous loop stays.
                            AttachedSoundId = row.HasAttachedSound ? row.SoundId : previous?.AttachedSoundId ?? Guid.Empty,
                            AttachedSoundOwnerId = row.HasAttachedSound ? row.OwnerId : previous?.AttachedSoundOwnerId ?? Guid.Empty,
                            AttachedSoundGain = row.HasAttachedSound ? row.SoundGain : previous?.AttachedSoundGain ?? 0,
                            AttachedSoundFlags = row.HasAttachedSound ? row.SoundFlags : previous?.AttachedSoundFlags ?? 0,
                            AttachedSoundRadius = row.HasAttachedSound ? row.SoundRadius : previous?.AttachedSoundRadius ?? 0,
                            Material = row.Material is { } material ? (ObjectMaterial)(material & MaterialTypeMask) : previous?.Material,
                            MaterialFlags = row.Material is { } code ? (byte)(code & MaterialFlagsMask) : previous?.MaterialFlags,
                            ClickAction = row.ClickAction is { } action ? (ObjectClickAction)action : previous?.ClickAction,
                            Kind = sculpted ? null : IdentifyShape(row.Shape),
                            Shape = row.Shape is { } shape ? ToShapeParameters(shape) : previous?.Shape,
                            ExtraParams = row.ExtraParams ?? previous?.ExtraParams,
                            ParticleSystem = row.HasParticleSystem ? row.ParticleSystem : previous?.ParticleSystem,
                            // Compressed updates omit text unless FLAGS_TEXT is set; an absent flag clears it,
                            // exactly as LLViewerObject::processUpdateMessage does (llviewerobject.cpp:1843-1852).
                            Text = row.HasText ? row.Text : null,
                            TextColor = row.HasText ? row.TextColor : null,
                            // Full-precision updates carry their own velocity, acceleration and omega and replace the
                            // previously observed terse values; compressed updates without them retain the old motion.
                            Velocity = row.Velocity ?? previous?.Velocity,
                            Acceleration = row.Acceleration ?? previous?.Acceleration,
                            AngularVelocity = row.AngularVelocity ?? previous?.AngularVelocity,
                            AttachmentState = row.AttachmentState ?? previous?.AttachmentState,
                            OwnerId = row.OwnerId != Guid.Empty ? row.OwnerId : previous?.OwnerId ?? Guid.Empty,
                            AttachmentItemId = row.ItemId != Guid.Empty ? row.ItemId : previous?.AttachmentItemId ?? Guid.Empty,
                            NameValues = row.NameValues ?? previous?.NameValues,
                            ReadOnlyNameValues = row.ReadOnlyNameValues ?? previous?.ReadOnlyNameValues,
                            TextureEntry = textureEntry,
                            // Full updates replace TextureAnim (an empty block clears it); a compressed volume
                            // update replaces it too (no 0x40 flag clears it); other rows keep the previous one.
                            TextureAnimation = row.HasTextureAnimation
                                ? (row.TextureAnimation.IsEmpty ? null : row.TextureAnimation.ToArray())
                                : previous?.TextureAnimation,
                            MediaUrl = _mediaUrls.TryGetValue(row.Id, out var mediaUrl) ? mediaUrl : null,
                        };
                        SetObject(row.Id, current);
                        objectCache?.Store(region, row.LocalId, row.Crc, current);
                        Enqueue(new ObjectChangedEvent(added ? SceneChange.Added : SceneChange.Updated, current));
                        if (_states.TryGetValue(row.Id, out var stateRead) == true)
                        {
                            EnqueueResult(stateRead, current);
                        }
                        if (added == true && current.ParentLocalId == 0)
                        {
                            NoteRootCreatedTogether(current, region);
                        }

                        if (added == true
                            && (_creationRequireSelected == false || (current.Flags & ObjectFlags.CreateSelected) != 0)
                            && current.ParentLocalId == 0
                            && (_creationRegion == 0 || region == _creationRegion)
                            && current.Position is { } createdPosition && NearCreationRay(createdPosition) == true)
                        {
                            // With RezSelected=false the simulator does not mark the new root as create-selected, so
                            // identify it by the new root's position on the requested ray instead.
                            if (_created is not null)
                            {
                                EnqueueResult(_created, current);
                            }
                        }
                    }
                }
                else if (packet.Message == MessageId.ImprovedTerseObjectUpdate && rows.TryGetDeltas(packet, region, out var deltas) == true)
                {
                    foreach (var row in deltas)
                    {
                        var key = (region, row.Id);
                        if (row.IsAvatar == true
                            || _localIds.TryGetValue(key, out var id) == false
                            || (_terseSequences.TryGetValue(key, out var lastTerse) == true && unchecked((int)(packet.Sequence - lastTerse)) <= 0))
                        {
                            continue;
                        }

                        _terseSequences[key] = packet.Sequence;
                        var previous = _objects[id];
                        var textureEntry = previous.TextureEntry;
                        if (row.TextureEntry.IsEmpty == false)
                        {
                            // llSetColor/llSetTexture arrive as terse updates; the viewer applies unpackTEMessage.
                            textureEntry = ShareTextureEntry(row.TextureEntry.Span, previous.TextureEntry,
                                _textureEntries.TryGetValue(id, out var storedEntry) == true ? storedEntry : null);
                            _textureEntries[id] = textureEntry;
                        }

                        var current = previous with
                        {
                            Position = row.Position,
                            Rotation = row.Rotation ?? previous.Rotation,
                            Velocity = row.Velocity ?? previous.Velocity,
                            Acceleration = row.Acceleration ?? previous.Acceleration,
                            AngularVelocity = row.AngularVelocity ?? previous.AngularVelocity,
                            // The terse branch sets mAttachmentState from the State byte on every row.
                            AttachmentState = row.AttachmentState,
                            TextureEntry = textureEntry,
                        };
                        SetObject(id, current);
                        Enqueue(new ObjectChangedEvent(current.Position != previous.Position ? SceneChange.Moved : SceneChange.Updated, current));
                    }
                }
                else if (packet.Message == MessageId.ObjectProperties)
                {
                    if (SimMessages.TryReadObjectProperties(packet.Body, out var properties) == false)
                    {
                        Enqueue(new ObjectOperationUnconfirmedEvent("ReadProperties", null, "MalformedObjectProperties"));
                        return null;
                    }

                    var outdated = new List<(uint LocalId, byte CacheMissType)>();
                    foreach (var row in properties)
                    {
                        if (_objects.TryGetValue(row.Id, out var observed) == false
                            || (_propertySequences.TryGetValue(row.Id, out var sequence) == true && unchecked((int)(packet.Sequence - sequence)) <= 0))
                        {
                            continue;
                        }

                        _propertySequences[row.Id] = packet.Sequence;
                        var currentProperties = new ObjectProperties(
                            row.Id,
                            row.CreatorId,
                            row.OwnerId,
                            row.GroupId,
                            row.CreationDate,
                            row.BaseMask,
                            row.OwnerMask,
                            row.GroupMask,
                            row.EveryoneMask,
                            row.NextOwnerMask,
                            row.SaleType,
                            row.SalePrice,
                            row.Category,
                            row.InventorySerial,
                            row.ItemId,
                            row.FolderId,
                            row.FromTaskId,
                            row.LastOwnerId,
                            row.Name,
                            row.Description,
                            row.TouchName,
                            row.SitName)
                        {
                            OwnershipCost = row.OwnershipCost,
                            AggregatePermissions = row.AggregatePermissions,
                            AggregateTexturePermissions = row.AggregateTexturePermissions,
                            AggregateOwnerTexturePermissions = row.AggregateOwnerTexturePermissions,
                            TextureIds = row.TextureIds,
                        };
                        var current = observed with { Properties = currentProperties };
                        SetObject(row.Id, current);
                        Enqueue(new ObjectChangedEvent(SceneChange.Updated, current));
                        if (_reads.TryGetValue(row.Id, out var waiting) == true)
                        {
                            EnqueueResult(waiting, currentProperties);
                        }

                        if (_changedOwners.TryGetValue(row.OwnerId, out var asked) && asked.Add(row.Id))
                        {
                            outdated.Add((observed.LocalId, 0));
                        }
                    }

                    if (outdated.Count > 0)
                    {
                        requestedRows = [.. outdated];
                    }
                }
                else if (packet.Message == MessageId.ObjectUpdateCached && SimMessages.TryReadCachedObjects(packet.Body, region, out var cached) == true)
                {
                    var requested = new List<(uint LocalId, byte CacheMissType)>();
                    var now = time.GetTimestamp();
                    foreach (var row in cached)
                    {
                        Interlocked.Increment(ref _cachedRowsReceived);
                        var key = (region, row.LocalId);
                        if (_localIds.TryGetValue(key, out var id) == true
                            && _crcs.TryGetValue(key, out var crc) == true
                            && crc == row.Crc)
                        {
                            // A cache hit applies the update flags to the existing object without a full request.
                            if (_objects.TryGetValue(id, out var observed) == true
                                && observed.Flags != (ObjectFlags)row.UpdateFlags)
                            {
                                var current = observed with { Flags = (ObjectFlags)row.UpdateFlags };
                                SetObject(id, current);
                                Enqueue(new ObjectChangedEvent(SceneChange.Updated, current));
                            }
                            continue;
                        }

                        if (objectCache is not null
                            && objectCache.TryGet(region, row.LocalId, row.Crc, out var cachedSnapshot) == true
                            && _objects.ContainsKey(cachedSnapshot.Id) == false
                            && CachedParentResolves(region, cachedSnapshot.ParentLocalId) == true)
                        {
                            // A persistent cache hit restores the full object without a request. The probe's
                            // update flags replace the stored ones, exactly as the viewer applies them.
                            var restored = cachedSnapshot with
                            {
                                RegionHandle = region,
                                LocalId = row.LocalId,
                                Flags = (ObjectFlags)row.UpdateFlags,
                            };
                            Interlocked.Increment(ref _objectCacheHits);
                            RestoreLocked(key, row.Crc, restored);
                            continue;
                        }

                        Interlocked.Increment(ref _objectCacheMisses);
                        var missType = _crcs.ContainsKey(key) == true ? (byte)1 : (byte)0;
                        if (_cachedRequests.TryGetValue(key, out var pending) == true)
                        {
                            if (time.GetElapsedTime(pending.Requested, now) < s_cachedRequestRetry)
                            {
                                // Already requested recently; the full update is still on its way.
                                continue;
                            }
                        }
                        else if (_cachedRequests.Count >= MaximumCachedRequests)
                        {
                            EvictCachedRequestsLocked(now);
                        }

                        _cachedRequests[key] = (missType, now);
                        requested.Add((row.LocalId, missType));
                    }

                    if (requested.Count > 0)
                    {
                        // Sent by Observe once both locks are released.
                        requestedRows = requested.ToArray();
                    }
                }
                else if (packet.Message == MessageId.ObjectImage && SimMessages.TryReadObjectImage(packet.Body, out var images) == true)
                {
                    foreach (var image in images)
                    {
                        ApplyObjectImage(region, image);
                    }
                }
                else if (packet.Message == MessageId.ObjectExtraParams && SimMessages.TryReadObjectExtraParams(packet.Body, out var extraParamUpdates) == true)
                {
                    foreach (var update in extraParamUpdates)
                    {
                        ApplyObjectExtraParams(region, update);
                    }
                }
                else if (packet.Message == MessageId.KillObject && SimMessages.TryReadKilledObjectIds(packet.Body, out var ids) == true)
                {
                    foreach (var localId in ids)
                    {
                        var key = (region, localId);
                        _cachedRequests.Remove(key);
                        // At sign-in a simulator also kills objects this session does not know yet, and names many of them
                        // in its cached updates right after: their rows stay (llviewermessage.cpp:3682).
                        if (_localIds.TryGetValue(key, out var id) == true)
                        {
                            objectCache?.Remove(region, localId);
                            // The viewer applies every KillObject; a newer update never resurrects a killed row.
                            Remove(id, confirmedRemoval: true);
                        }
                    }
                }
            }

            return requestedRows;
        }

        /// <summary>
        /// Returns <paramref name="previous"/> (or <paramref name="stored"/>) when the incoming texture entry carries the
        /// same bytes, so repeated updates of an unchanged object share one array instead of allocating a copy per update
        /// (and consumers can skip re-decoding by reference). Snapshot texture entries are never mutated in place.
        /// </summary>
        internal static byte[] ShareTextureEntry(ReadOnlySpan<byte> incoming, byte[]? previous, byte[]? stored)
        {
            if (previous is not null && incoming.SequenceEqual(previous) == true)
            {
                return previous;
            }

            if (stored is not null && ReferenceEquals(stored, previous) == false && incoming.SequenceEqual(stored) == true)
            {
                return stored;
            }

            return incoming.ToArray();
        }

        private void Enqueue(ClientEvent update)
        {
            _pending.Add(new PendingNotification(update, null));
        }

        // The completion helpers build their lambdas here so the callers' loop scopes do not get a closure
        // allocated per row; waiters are completed after the events collected before them are published.
        private void EnqueueResult<T>(TaskCompletionSource<T> source, T result)
        {
            _pending.Add(new PendingNotification(null, () => source.TrySetResult(result)));
        }

        private void EnqueueResult(TaskCompletionSource source)
        {
            _pending.Add(new PendingNotification(null, () => source.TrySetResult()));
        }

        private void EnqueueException<T>(TaskCompletionSource<T> source, Exception error)
        {
            _pending.Add(new PendingNotification(null, () => source.TrySetException(error)));
        }

        private void EnqueueException(TaskCompletionSource source, Exception error)
        {
            _pending.Add(new PendingNotification(null, () => source.TrySetException(error)));
        }

        /// <summary>
        /// Publishes the events and completes the waiters collected under <see cref="_gate"/>, in collection order.
        /// Call holding <see cref="_publishOrder"/> and not <see cref="_gate"/>. The list is swapped out under
        /// <see cref="_gate"/>, so a re-entrant writer started by a subscriber collects into a fresh list.
        /// </summary>
        private void DeliverPending()
        {
            while (true)
            {
                var replacement = _spareNotifications ?? [];
                _spareNotifications = null;
                List<PendingNotification> items;
                lock (_gate)
                {
                    if (_pending.Count == 0)
                    {
                        _spareNotifications = replacement;
                        return;
                    }

                    items = _pending;
                    _pending = replacement;
                }

                try
                {
                    foreach (var item in items)
                    {
                        if (item.Event is not null)
                        {
                            publish(item.Event);
                        }

                        item.Completion?.Invoke();
                    }
                }
                finally
                {
                    items.Clear();
                    if (items.Capacity <= 4096)
                    {
                        _spareNotifications = items;
                    }
                }
            }
        }

        private readonly record struct PendingNotification(ClientEvent? Event, Action? Completion);

        /// <summary>
        /// Applies one ObjectImage row the way LLViewerObject::processImmediateObjectImage does: the packed
        /// texture entry is a full single-face entry (face index byte plus that face's fields), so only that
        /// face changes and the object's other faces keep their cached values. The object snapshot and an
        /// ObjectChangedEvent are updated exactly like a full update carrying a new texture entry, which is
        /// what the viewer's HUD and face-material refresh paths consume.
        /// </summary>
        private void ApplyObjectImage(ulong region, SimObjectImage image)
        {
            if (_localIds.TryGetValue((region, image.LocalId), out var id) == false
                || _objects.TryGetValue(id, out var previous) == false
                || image.TextureEntry.Length == 0)
            {
                return;
            }

            var propertyFaceCount = previous.Properties?.TextureIds.Count ?? 0;
            var faceCount = propertyFaceCount is > 0 and <= ObjectSurfaceCodec.MaximumFaceCount
                ? propertyFaceCount
                : ObjectSurfaceCodec.MaximumFaceCount;
            SimTextureFace[] faces;
            if (SimTextureEntries.TryDecodeSingleFace(image.TextureEntry, out var face, out var faceValue) == true)
            {
                if (face >= faceCount)
                {
                    // LLViewerObject::setTE ignores a face index beyond the object's face count.
                    return;
                }

                var existing = _textureEntries.TryGetValue(id, out var cached) == true ? cached : previous.TextureEntry;
                try
                {
                    faces = existing is { Length: > 0 }
                        ? SimTextureEntries.Decode(existing, ObjectSurfaceCodec.MaximumFaceCount)
                        : CreateDefaultFaces(ObjectSurfaceCodec.MaximumFaceCount);
                }
                catch (SimTextureEntryException)
                {
                    // The cached entry cannot be merged without losing the other faces.
                    return;
                }

                faces[face] = faceValue;
            }
            else
            {
                // Some simulators send the object's full packed entry instead of a single-face entry.
                try
                {
                    faces = SimTextureEntries.Decode(image.TextureEntry, ObjectSurfaceCodec.MaximumFaceCount);
                }
                catch (SimTextureEntryException)
                {
                    return;
                }
            }

            byte[] merged;
            try
            {
                merged = SimTextureEntries.Encode(faces);
            }
            catch (SimTextureEntryException)
            {
                return;
            }

            _textureEntries[id] = merged;
            if (string.IsNullOrEmpty(image.MediaUrl) == false)
            {
                // ObjectImage carries the sender's current media URL; an empty value is not treated as a
                // clear because the simulator may omit it on a script-driven face change.
                _mediaUrls[id] = image.MediaUrl;
            }

            var current = previous with
            {
                TextureEntry = merged,
                MediaUrl = _mediaUrls.TryGetValue(id, out var mediaUrl) == true ? mediaUrl : previous.MediaUrl,
            };
            SetObject(id, current);
            Enqueue(new ObjectChangedEvent(SceneChange.Updated, current));
        }

        /// <summary>
        /// Applies one standalone ObjectExtraParams row the way LLViewerObjectList::processObjectExtraParams does:
        /// an in-use row replaces that parameter and publishes an object change, so the scene refreshes flexible
        /// animation, lights, light images, sculpt maps, extended-mesh animation and reflection probes; a row with
        /// ParamInUse false clears it. Rows for unknown local ids are ignored, and a row whose payload could not be
        /// decoded leaves the stored parameter untouched.
        /// </summary>
        private void ApplyObjectExtraParams(ulong region, SimObjectExtraParamUpdate update)
        {
            if (_localIds.TryGetValue((region, update.LocalId), out var id) == false
                || _objects.TryGetValue(id, out var previous) == false)
            {
                return;
            }

            var merged = MergeExtraParams(previous.ExtraParams, update);
            if (merged == previous.ExtraParams)
            {
                return;
            }

            var current = previous with { ExtraParams = merged };
            SetObject(id, current);
            Enqueue(new ObjectChangedEvent(SceneChange.Updated, current));
        }

        private static SimExtraParams? MergeExtraParams(SimExtraParams? existing, SimObjectExtraParamUpdate update)
        {
            if (update.InUse && HasDecodedValue(update.Params) == false)
            {
                // Unknown or malformed payloads are skipped, like LLNetworkData::unpack failures.
                return existing;
            }

            var parameters = existing ?? new SimExtraParams();
            parameters = update.Type switch
            {
                SimExtraParamType.Light => parameters with { Light = update.InUse ? update.Params.Light : null },
                SimExtraParamType.Flexible => parameters with { Flexible = update.InUse ? update.Params.Flexible : null },
                SimExtraParamType.Sculpt or SimExtraParamType.Mesh => parameters with { Sculpt = update.InUse ? update.Params.Sculpt : null },
                SimExtraParamType.LightImage => parameters with { LightImage = update.InUse ? update.Params.LightImage : null },
                SimExtraParamType.ExtendedMesh => parameters with { ExtendedMesh = update.InUse ? update.Params.ExtendedMesh : null },
                SimExtraParamType.ReflectionProbe => parameters with { ReflectionProbe = update.InUse ? update.Params.ReflectionProbe : null },
                SimExtraParamType.RenderMaterial => parameters with { RenderMaterial = update.InUse ? update.Params.RenderMaterial : null },
                _ => parameters,
            };
            return parameters.IsEmpty ? null : parameters;
        }

        private static bool HasDecodedValue(SimExtraParams parameters)
        {
            return parameters.Light is not null
                || parameters.Flexible is not null
                || parameters.Sculpt is not null
                || parameters.LightImage is not null
                || parameters.ExtendedMesh is not null
                || parameters.ReflectionProbe is not null
                || parameters.RenderMaterial is not null;
        }

        private static SimTextureFace[] CreateDefaultFaces(int faceCount)
        {
            var faces = new SimTextureFace[faceCount];
            Array.Fill(faces, new SimTextureFace(Guid.Empty, 255, 255, 255, 255, 1, 1, 0, 0, 0, 0, 0, 0, Guid.Empty));
            return faces;
        }

        private async Task RequestCachedObjectsAsync(ulong region, (uint LocalId, byte CacheMissType)[] rows)
        {
            var sent = 0;
            try
            {
                var agent = login();
                foreach (var batch in rows.Chunk(MaximumCachedRequestBatch))
                {
                    await sendToRegion(region, MessageId.RequestMultipleObjects, SimMessages.RequestObjects(agent.Agent, agent.Session, batch), true, sessionToken)
                        .ConfigureAwait(false);
                    sent += batch.Length;
                }
            }
            catch (Exception error)
            {
                // Rows whose request never went out are forgotten, so the next probe for them asks again instead
                // of waiting on a request that does not exist.
                lock (_gate)
                {
                    for (var index = sent; index < rows.Length; index++)
                    {
                        _cachedRequests.Remove((region, rows[index].LocalId));
                    }
                }

                if (error is ObjectException objectError)
                {
                    publish(new ObjectOperationUnconfirmedEvent("RequestCached", null, objectError.Code));
                }
                else if (error is not OperationCanceledException || sessionToken.IsCancellationRequested == false)
                {
                    publish(new ObjectOperationUnconfirmedEvent("RequestCached", null, error.GetType().Name));
                }
            }
        }

        /// <summary>
        /// Makes room in the full cache-miss table: drops every entry old enough to be re-requested, or the oldest
        /// eighth when none is (one walk of the table for each new miss, which dropping only the oldest entry
        /// meant during a burst of misses, was 0.3 s of a 20 s move through a busy region, under the gate).
        /// Call under <see cref="_gate"/>.
        /// </summary>
        private void EvictCachedRequestsLocked(long now)
        {
            List<(ulong Region, uint LocalId)>? expired = null;
            foreach (var pair in _cachedRequests)
            {
                if (time.GetElapsedTime(pair.Value.Requested, now) >= s_cachedRequestRetry)
                {
                    (expired ??= []).Add(pair.Key);
                }
            }

            if (expired is not null)
            {
                foreach (var key in expired)
                {
                    _cachedRequests.Remove(key);
                }

                return;
            }

            var oldest = new List<(long Requested, (ulong Region, uint LocalId) Key)>(_cachedRequests.Count);
            foreach (var pair in _cachedRequests)
            {
                oldest.Add((pair.Value.Requested, pair.Key));
            }

            oldest.Sort(static (left, right) => left.Requested.CompareTo(right.Requested));
            var drop = Math.Min(oldest.Count, Math.Max(1, MaximumCachedRequests / 8));
            for (var index = 0; index < drop; index++)
            {
                _cachedRequests.Remove(oldest[index].Key);
            }
        }

        /// <summary>
        /// A restored cache row may only name a parent that is live or also restorable from the same region cache;
        /// otherwise the row is requested so a stale parent id cannot attach it to the wrong frame. Call under
        /// <see cref="_gate"/>.
        /// </summary>
        private bool CachedParentResolves(ulong region, uint parentLocalId)
        {
            return parentLocalId == 0
                || _localIds.ContainsKey((region, parentLocalId)) == true
                || objectCache?.Contains(region, parentLocalId) == true;
        }

        private WorldObjectSnapshot RootOf(WorldObjectSnapshot state)
        {
            var current = state;
            for (var depth = 0; depth < 32 && current.ParentLocalId != 0; depth++)
            {
                if (_localIds.TryGetValue((current.RegionHandle, current.ParentLocalId), out var parentId) == false
                    || _objects.TryGetValue(parentId, out var parent) == false)
                {
                    break;
                }

                current = parent;
            }

            return current;
        }

        private bool NearCreationRay(Vector3 position)
        {
            var direction = _creationRayEnd - _creationRayStart;
            var lengthSquared = direction.LengthSquared();
            var fraction = lengthSquared > 0 ? Math.Clamp(Vector3.Dot(position - _creationRayStart, direction) / lengthSquared, 0, 1) : 0;
            var closest = _creationRayStart + direction * fraction;
            return Vector3.DistanceSquared(position, closest) <= 25;
        }

        private bool IsOwnRootAttachment(WorldObjectSnapshot state)
        {
            return state.AttachmentItemId != Guid.Empty && state.ParentLocalId != 0 && _avatarLocalId?.Invoke() == state.ParentLocalId;
        }

        /// <summary>Stores an object row and keeps the parent → children index in step. Call under <see cref="_gate"/>.</summary>
        private void SetObject(Guid id, WorldObjectSnapshot value)
        {
            if (_objects.TryGetValue(id, out var previous) == true)
            {
                if (previous.RegionHandle == value.RegionHandle && previous.ParentLocalId == value.ParentLocalId)
                {
                    _objects[id] = value;
                    return;
                }

                UnindexChild(id, previous);

                // A drop keeps the object id and only re-parents it to the ground: it leaves the avatar as a detach does
                if (previous.RegionHandle == value.RegionHandle && IsOwnRootAttachment(previous) == true)
                {
                    OwnAttachmentRemoved?.Invoke(previous);
                }
            }

            _objects[id] = value;
            if (value.ParentLocalId != 0)
            {
                var key = (value.RegionHandle, value.ParentLocalId);
                if (_childIds.TryGetValue(key, out var children) == false)
                {
                    children = [];
                    _childIds[key] = children;
                }

                children.Add(id);
            }
        }

        private void UnindexChild(Guid id, WorldObjectSnapshot state)
        {
            if (state.ParentLocalId == 0)
            {
                return;
            }

            var key = (state.RegionHandle, state.ParentLocalId);
            if (_childIds.TryGetValue(key, out var children) == true && children.Remove(id) == true && children.Count == 0)
            {
                _childIds.Remove(key);
            }
        }

        private void Remove(Guid id, bool confirmedRemoval = false)
        {
            if (_objects.Remove(id, out var removed) == false)
            {
                return;
            }

            UnindexChild(id, removed);

            _localIds.Remove((removed.RegionHandle, removed.LocalId));
            _terseSequences.Remove((removed.RegionHandle, removed.LocalId));
            _crcs.Remove((removed.RegionHandle, removed.LocalId));
            _propertySequences.Remove(id);
            _textureEntries.Remove(id);
            _mediaUrls.Remove(id);
            _cachedRequests.Remove((removed.RegionHandle, removed.LocalId));
            _objectRemoved?.Invoke(id);
            if (IsOwnRootAttachment(removed) == true)
            {
                OwnAttachmentRemoved?.Invoke(removed);
            }

            // LLViewerObject::markDead recursively marks child prims dead; seated avatars are detached by the
            // scene tracker, which carries their parent relation.
            if (_childIds.TryGetValue((removed.RegionHandle, removed.LocalId), out var childSet) == true && childSet.Count > 0)
            {
                foreach (var child in childSet.ToArray())
                {
                    // The simulator names only the root; the children's rows go with it (llviewerregion.cpp:1155)
                    if (confirmedRemoval == true && _objects.TryGetValue(child, out var childState))
                    {
                        objectCache?.Remove(childState.RegionHandle, childState.LocalId);
                    }

                    Remove(child, confirmedRemoval: true);
                }
            }

            var wasSelected = _selection.Remove(id);
            Enqueue(new ObjectChangedEvent(SceneChange.Removed, removed));
            if (wasSelected == true)
            {
                Enqueue(new ObjectSelectionChangedEvent(SelectedIds));
            }
            if (_reads.TryGetValue(id, out var read) == true)
            {
                EnqueueException(read, new ObjectException("ObjectRemoved", id));
            }
            if (_states.TryGetValue(id, out var stateRead) == true)
            {
                EnqueueException(stateRead, new ObjectException("ObjectRemoved", id));
            }
            if (_deletes.TryGetValue(id, out var deleted) == true)
            {
                if (confirmedRemoval == true)
                {
                    EnqueueResult(deleted);
                }
                else
                {
                    EnqueueException(deleted, new ObjectException("ObjectIdentityReplaced", id));
                }
            }
        }
    }
}
