using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed class ObjectController(
        Func<LoginData> login,
        Func<Guid> activeGroup,
        CancellationToken sessionToken,
        TimeProvider time,
        Func<MessageId, byte[], CancellationToken, Task> send,
        Func<ulong, MessageId, byte[], bool, CancellationToken, Task> sendToRegion,
        Action<ClientEvent> publish,
        Func<Guid, CancellationToken, Task<ObjectPhysicsSnapshot?>>? readPhysics = null)
    {
        private const byte MaterialTypeMask = 0x0F;
        private const byte MaterialFlagsMask = 0xF0;
        private const int MaximumCachedRequests = 4096;
        private const int MaximumCachedRequestBatch = 64;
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
        private readonly Dictionary<Guid, WorldObjectSnapshot> _objects = [];
        // Local ids are unique only within one simulator, exactly as the viewer's per-region object list treats them.
        private readonly Dictionary<(ulong Region, uint LocalId), Guid> _localIds = [];
        private readonly Dictionary<(ulong Region, uint LocalId), uint> _sequences = [];
        private readonly Dictionary<(ulong Region, uint LocalId), uint> _terseSequences = [];
        private readonly Dictionary<Guid, TaskCompletionSource<WorldObjectSnapshot>> _states = [];
        private readonly Dictionary<Guid, TaskCompletionSource<ObjectProperties>> _reads = [];
        private readonly Dictionary<Guid, TaskCompletionSource> _deletes = [];
        private readonly HashSet<Guid> _selection = [];
        private readonly Dictionary<Guid, uint> _propertySequences = [];
        private readonly Dictionary<(ulong Region, uint LocalId), uint> _crcs = [];
        private readonly Dictionary<Guid, byte[]> _textureEntries = [];
        private readonly Dictionary<Guid, string> _mediaUrls = [];
        private readonly Dictionary<(ulong Region, uint LocalId), byte> _cachedRequests = [];
        private TaskCompletionSource<WorldObjectSnapshot>? _created;
        private Vector3 _creationRayStart;
        private Vector3 _creationRayEnd;
        private ulong _creationRegion;
        private bool _creationRequireSelected = true;

        internal void Reset()
        {
            lock (_gate)
            {
                _objects.Clear();
                // LLUDP packet sequences and local IDs restart per circuit; stale tables would reject or
                // misapply the new region's first updates.
                _localIds.Clear();
                _sequences.Clear();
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
            lock (_gate)
            {
                for (var index = 0; index < ids.Count; index++)
                {
                    states[index] = Find(ids[index]);
                    reads[index] = new TaskCompletionSource<ObjectProperties>(TaskCreationOptions.RunContinuationsAsynchronously);
                    if (_reads.TryAdd(ids[index], reads[index]) == false)
                    {
                        for (var cleanup = 0; cleanup < index; cleanup++)
                        {
                            _reads.Remove(ids[cleanup]);
                        }
                        throw new ObjectException("ObjectPropertiesRequestInProgress", ids[index]);
                    }
                }
            }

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
                lock (_gate)
                {
                    foreach (var id in ids)
                    {
                        _reads.Remove(id);
                    }
                }
            }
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
                return await CreateCoreAsync("Create", MessageId.ObjectAdd, creation.RegionHandle, rayStart, creation.Position,
                    agent => SimMessages.AddObject(agent.Agent, agent.Session, creation.GroupId, rayStart, creation.Position,
                        creation.Placement == ObjectPlacement.SurfacePoint, creation.Scale, creation.Rotation, (byte)creation.Material, shape,
                        creation.RayTargetId),
                    null, null, null, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        internal Task<WorldObjectSnapshot> RezInventoryWithinMutationAsync(SimInventoryItem item, InventoryObjectPlacement placement, bool removeItem, CancellationToken token)
        {
            var start = placement.RayStart ?? placement.Position + new Vector3(0, 0, 1);
            var bypass = placement.Placement == ObjectPlacement.SurfacePoint;
            var end = bypass == true ? placement.Position : 2 * placement.Position - start;
            return CreateCoreAsync("RezInventory", MessageId.RezObject, placement.RegionHandle, start, placement.Position,
                agent => SimMessages.RezInventoryObject(agent.Agent, agent.Session, placement.GroupId, start, end, bypass, item,
                    placement.RayTargetId, removeItem, placement.SelectOnRez),
                item.CreatorId, item.ItemId, item.Name, token, requireCreateSelected: placement.SelectOnRez);
        }

        /// <summary>Rezzes a task-inventory item, setting FromTaskID so the copy is saved back into the source object.</summary>
        internal Task<WorldObjectSnapshot> RezTaskInventoryWithinMutationAsync(Guid sourceObjectId, SimInventoryItem item,
            InventoryObjectPlacement placement, CancellationToken token)
        {
            var start = placement.RayStart ?? placement.Position + new Vector3(0, 0, 1);
            var bypass = placement.Placement == ObjectPlacement.SurfacePoint;
            var end = bypass == true ? placement.Position : 2 * placement.Position - start;
            return CreateCoreAsync("RezTaskInventory", MessageId.RezObject, placement.RegionHandle, start, placement.Position,
                agent => SimMessages.RezInventoryObject(agent.Agent, agent.Session, placement.GroupId, start, end, bypass, item,
                    placement.RayTargetId, removeItem: false, rezSelected: placement.SelectOnRez, fromTaskId: sourceObjectId),
                item.CreatorId, item.ItemId, item.Name, token, requireCreateSelected: placement.SelectOnRez);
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
            bool requireCreateSelected = true)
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
                if (properties.OwnerId != agent.Agent || properties.CreatorId != (expectedCreator ?? agent.Agent))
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
        public async Task<Guid> DeRezAsync(IReadOnlyList<Guid> objectIds, ObjectDeRezDestination destination, Guid groupId, Guid destinationId,
            CancellationToken token)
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
                    await EnsureOwnedAsync(state.Id, linked.Token).ConfigureAwait(false);
                }

                var transaction = Guid.NewGuid();
                var localIds = states.Select(state => state.LocalId).ToArray();
                var packetCount = checked((byte)((localIds.Length + 249) / 250));
                for (var packet = 0; packet < packetCount; packet++)
                {
                    var batch = localIds.AsSpan(packet * 250, Math.Min(250, localIds.Length - packet * 250));
                    var agent = login();
                    await sendToRegion(states[0].RegionHandle, MessageId.DeRezObject,
                        SimMessages.DeRezObject(agent.Agent, agent.Session, groupId, (byte)destination, destinationId, transaction,
                            packetCount, checked((byte)packet), batch), true, linked.Token).ConfigureAwait(false);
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
                foreach (var region in states.GroupBy(state => state.RegionHandle))
                {
                    var ordered = (editLinkedParts == true
                            ? region.Where(state => state.ParentLocalId != 0).Concat(region.Where(state => state.ParentLocalId == 0))
                            : region.Where(state => state.ParentLocalId == 0))
                        .Select(state => state.Id)
                        .ToArray();
                    foreach (var batch in ordered.Chunk(254))
                    {
                        var agent = login();
                        await sendToRegion(region.Key, kind, SimMessages.ObjectHistory(agent.Agent, agent.Session, groupId, batch),
                            true, linked.Token).ConfigureAwait(false);
                    }
                }

                publish(new ObjectHistoryRequestedEvent(redo, Array.AsReadOnly(states.Select(state => state.Id).ToArray())));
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
                await EnsureOwnedAsync(id, linked.Token, requireModify: true).ConfigureAwait(false);
                var observed = Find(id);
                if (observed.ParentLocalId != 0)
                {
                    throw new ObjectException("TransformRequiresRootObject", id);
                }

                var agent = login();
                // Viewer uniform-scale updates omit rotation; simulators can ignore a rotation bundled with that flag.
                var separateRotation = transform.UniformScale == true && transform.Rotation is not null;
                var body = SimMessages.ObjectTransform(agent.Agent, agent.Session, observed.LocalId, transform.Position, separateRotation ? null : transform.Rotation,
                    transform.Scale, transform.ApplyToLinkedSet, transform.UniformScale);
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

        public async Task<IReadOnlyList<WorldObjectSnapshot>> SetTransformsAsync(
            IReadOnlyList<(Guid Id, ObjectTransform Transform)> transforms, CancellationToken cancellationToken)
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
                    if (states[index].ParentLocalId != 0)
                    {
                        throw new ObjectException("TransformRequiresRootObject", id);
                    }
                    await EnsureCanModifyAsync(id, linked.Token).ConfigureAwait(false);
                    if (transform.Position is { } position)
                    {
                        ObjectsClient.ValidatePosition(position);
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
                        var separateRotation = transform.UniformScale == true && transform.Rotation is not null;
                        var row = new SimMessages.SimObjectTransformRow(states[candidate].LocalId, transform.Position,
                            separateRotation ? null : transform.Rotation, transform.Scale, transform.ApplyToLinkedSet,
                            transform.UniformScale);
                        rows.Add(new BatchTransformRow(candidate, row, transform));
                        if (separateRotation == true)
                        {
                            rotations.Add(new BatchTransformRow(candidate,
                                new SimMessages.SimObjectTransformRow(states[candidate].LocalId, null, transform.Rotation, null,
                                    transform.ApplyToLinkedSet, false), transform));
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
                    confirmed[index] = await ConfirmStateAsync(id, "SetTransform", state => MatchesTransform(state, transform),
                        linked.Token).ConfigureAwait(false);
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
                await EnsureOwnedAsync(parentId, linked.Token, requireModify: true).ConfigureAwait(false);
                var agent = login();
                // The viewer's linked-part edit sends only the selected part and omits the linked-set flag.
                var separateRotation = transform.UniformScale == true && transform.Rotation is not null;
                var body = SimMessages.ObjectTransform(agent.Agent, agent.Session, observed.LocalId, transform.Position, separateRotation ? null : transform.Rotation,
                    transform.Scale, false, transform.UniformScale);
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
                        await SendObjectAsync(state.Id, MessageId.ObjectFlagUpdate,
                            SimMessages.ObjectPhysics(agent.Agent, agent.Session, state.LocalId,
                                (flags & ObjectFlags.Physics) != 0, (flags & ObjectFlags.Temporary) != 0,
                                (flags & ObjectFlags.Phantom) != 0, (byte)ObjectPhysicsShapeType.ConvexHull,
                                physics.Density ?? 0, physics.Friction ?? 0, physics.Restitution ?? 0,
                                physics.GravityMultiplier ?? 0), linked.Token).ConfigureAwait(false);
                    }
                }

                var localIds = states.Select(state => state.LocalId).ToArray();
                var message = link == true ? MessageId.ObjectLink : MessageId.ObjectDelink;
                if (link == true && localIds.Length > 254)
                {
                    // The viewer splits a 255-256 part link into 254-row messages that repeat the root id.
                    await sendToRegion(region, message,
                        SimMessages.ObjectIds(agent.Agent, agent.Session, localIds.AsSpan(0, 254).ToArray()), true,
                        linked.Token).ConfigureAwait(false);
                    for (var offset = 254; offset < localIds.Length; offset++)
                    {
                        await sendToRegion(region, message,
                            SimMessages.ObjectIds(agent.Agent, agent.Session, [localIds[0], localIds[offset]]), true,
                            linked.Token).ConfigureAwait(false);
                    }
                }
                else
                {
                    foreach (var batch in localIds.Chunk(254))
                    {
                        await sendToRegion(region, message,
                            SimMessages.ObjectIds(agent.Agent, agent.Session, batch), true, linked.Token).ConfigureAwait(false);
                    }
                }

                return await ConfirmHierarchyAsync(ids, link, linked.Token).ConfigureAwait(false);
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
                await SendObjectAsync(id, MessageId.ObjectSaleInfo, SimMessages.ObjectSaleInfo(agent.Agent, agent.Session, state.LocalId, (byte)sale.Type, sale.Price),
                    linked.Token).ConfigureAwait(false);
                var confirmed = await ConfirmPropertiesAsync(id, "SetSaleInfo",
                    properties => properties.SaleType == (byte)sale.Type && properties.SalePrice == sale.Price, linked.Token).ConfigureAwait(false);

                // The viewer switches a default Buy/Touch click action when the for-sale state changes (llpanelpermissions.cpp:1269-1297).
                var wasForSale = previous.SaleType != (byte)ObjectSaleType.NotForSale;
                var isForSale = (byte)sale.Type != (byte)ObjectSaleType.NotForSale;
                if (wasForSale != isForSale && state.ClickAction is ObjectClickAction.Buy or ObjectClickAction.Touch)
                {
                    var clickAction = isForSale == true ? ObjectClickAction.Buy : ObjectClickAction.Touch;
                    await SendObjectAsync(id, MessageId.ObjectClickAction,
                        SimMessages.ObjectClickAction(agent.Agent, agent.Session, state.LocalId, (byte)clickAction), linked.Token).ConfigureAwait(false);
                    await ConfirmStateAsync(id, "SetClickAction", snapshot => snapshot.ClickAction == clickAction, linked.Token).ConfigureAwait(false);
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
                await SendObjectAsync(id, MessageId.ObjectOwner, SimMessages.ObjectOwner(agent.Agent, agent.Session, state.LocalId, ownerId, groupId, bypassPermissions),
                    linked.Token).ConfigureAwait(false);
                // A null-owner header with a group deeds to that group; the simulator reports the group as the owner.
                var expectedOwner = ownerId == Guid.Empty && groupId != Guid.Empty ? groupId : ownerId;
                return await ConfirmPropertiesAsync(id, "SetOwner",
                    properties => properties.OwnerId == expectedOwner && properties.GroupId == groupId, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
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
                await SendObjectAsync(id, MessageId.ObjectGroup, SimMessages.ObjectGroup(agent.Agent, agent.Session, groupId, state.LocalId),
                    linked.Token).ConfigureAwait(false);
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
                await SendObjectAsync(id, MessageId.ObjectFlagUpdate,
                    SimMessages.ObjectBehavior(agent.Agent, agent.Session, state.LocalId, (flags & ObjectFlags.Physics) != 0,
                        (flags & ObjectFlags.Temporary) != 0, (flags & ObjectFlags.Phantom) != 0), linked.Token).ConfigureAwait(false);
                await SendObjectAsync(id, MessageId.ObjectIncludeInSearch,
                    SimMessages.ObjectIncludeInSearch(agent.Agent, agent.Session, state.LocalId, includeInSearch), linked.Token).ConfigureAwait(false);
                return await ConfirmStateAsync(id, "SetIncludeInSearch",
                    snapshot => SimMessages.HasFlag((uint)snapshot.Flags, 15) == includeInSearch, linked.Token).ConfigureAwait(false);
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
            Func<LoginData, IReadOnlyList<WorldObjectSnapshot>, CancellationToken, Task>? beforeSend = null)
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
                    if (state.ParentLocalId != 0)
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

                return confirmed;
            }
            finally
            {
                _mutations.Release();
            }
        }

        public Task<IReadOnlyList<ObjectProperties>> SetSaleInfosAsync(IReadOnlyList<Guid> ids, ObjectSale sale, CancellationToken token)
        {
            return RootBatchAsync("SetSaleInfo", MessageId.ObjectSaleInfo, ids,
                (agent, states) => SimMessages.ObjectSaleInfo(agent.Agent, agent.Session,
                    states.Select(state => (state.LocalId, (byte)sale.Type, sale.Price)).ToArray()),
                (id, ct) => ConfirmPropertiesAsync(id, "SetSaleInfo",
                    properties => properties.SaleType == (byte)sale.Type && properties.SalePrice == sale.Price, ct),
                requireModify: true, token);
        }

        public Task<IReadOnlyList<ObjectProperties>> SetOwnerBatchAsync(IReadOnlyList<Guid> ids, Guid ownerId, Guid groupId, bool bypassPermissions, CancellationToken token)
        {
            var expectedOwner = ownerId == Guid.Empty && groupId != Guid.Empty ? groupId : ownerId;
            return RootBatchAsync("SetOwner", MessageId.ObjectOwner, ids,
                (agent, states) => SimMessages.ObjectOwner(agent.Agent, agent.Session, states.Select(state => state.LocalId).ToArray(),
                    ownerId, groupId, bypassPermissions),
                (id, ct) => ConfirmPropertiesAsync(id, "SetOwner",
                    properties => properties.OwnerId == expectedOwner && properties.GroupId == groupId, ct),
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
                (agent, states) => SimMessages.ObjectClickAction(agent.Agent, agent.Session,
                    states.Select(state => (state.LocalId, (byte)action)).ToArray()),
                (id, ct) => ConfirmStateAsync(id, "SetClickAction", snapshot => snapshot.ClickAction == action, ct),
                requireModify: true, token);
        }

        public Task<IReadOnlyList<WorldObjectSnapshot>> SetIncludeInSearchBatchAsync(IReadOnlyList<Guid> ids, bool includeInSearch, CancellationToken token)
        {
            return RootBatchAsync("SetIncludeInSearch", MessageId.ObjectIncludeInSearch, ids,
                (agent, states) => SimMessages.ObjectIncludeInSearch(agent.Agent, agent.Session,
                    states.Select(state => (state.LocalId, includeInSearch)).ToArray()),
                (id, ct) => ConfirmStateAsync(id, "SetIncludeInSearch",
                    snapshot => SimMessages.HasFlag((uint)snapshot.Flags, 15) == includeInSearch, ct),
                requireModify: true, token,
                beforeSend: async (agent, states, ct) =>
                {
                    foreach (var state in states)
                    {
                        var flags = state.Flags;
                        await SendObjectAsync(state.Id, MessageId.ObjectFlagUpdate,
                            SimMessages.ObjectBehavior(agent.Agent, agent.Session, state.LocalId,
                                (flags & ObjectFlags.Physics) != 0, (flags & ObjectFlags.Temporary) != 0,
                                (flags & ObjectFlags.Phantom) != 0), ct).ConfigureAwait(false);
                    }
                });
        }

        public async Task<WorldObjectSnapshot> DragAsync(Guid id, Vector3 destination, CancellationToken token)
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
                await SendObjectAsync(id, MessageId.ObjectGrab, SimMessages.ObjectGrab(agent.Agent, agent.Session, state.LocalId, grabOffset), linked.Token, reliable: false).ConfigureAwait(false);
                try
                {
                    const int StepCount = 3;
                    for (var step = 1; step <= StepCount; step++)
                    {
                        // The viewer streams grab updates while the pointer moves; the grabbed part follows the target point.
                        var grabPosition = Vector3.Lerp(cursorStart, cursorEnd, step / (float)StepCount);
                        await SendObjectAsync(id, MessageId.ObjectGrabUpdate,
                            SimMessages.ObjectGrabUpdate(agent.Agent, agent.Session, id, grabOffset, grabPosition, 50), linked.Token,
                            reliable: false).ConfigureAwait(false);
                        await Task.Delay(TimeSpan.FromMilliseconds(100), time, linked.Token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    await ReleaseGrabAsync(id, state.LocalId).ConfigureAwait(false);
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

                faces[face] = faces[face] with { TextureId = textureId };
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
                await SendObjectAsync(id, MessageId.ObjectImage, SimMessages.ObjectImage(agent.Agent, agent.Session, state.LocalId, mediaUrl, encoded),
                    linked.Token).ConfigureAwait(false);
                await ConfirmSurfaceAsync(id, face, textureId, faces, linked.Token).ConfigureAwait(false);
                var surface = new ObjectSurface(id, face, textureId, faces.Length);
                publish(new ObjectSurfaceUpdatedEvent(surface));
                return surface;
            }
            finally
            {
                _mutations.Release();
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

        private async Task ReleaseGrabAsync(Guid id, uint localId)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2), time);
            var agent = login();
            try
            {
                await SendObjectAsync(id, MessageId.ObjectDeGrab, SimMessages.ObjectDeGrab(agent.Agent, agent.Session, localId), cleanup.Token, reliable: false).ConfigureAwait(false);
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
            lock (_gate)
            {
                if (_reads.TryAdd(id, received) == false)
                {
                    throw new ObjectException("ObjectPropertiesRequestInProgress", id);
                }
            }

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
                lock (_gate)
                {
                    _reads.Remove(id);
                }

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

        public async Task<ObjectProperties> SetPermissionsAsync(Guid id, ObjectPermissionChange change, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var properties = await EnsureOwnedAsync(id, linked.Token).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.ParentLocalId != 0)
                {
                    throw new ObjectException("PermissionsRequireRootObject", id);
                }

                if ((change.Field is ObjectPermissionField.Base or ObjectPermissionField.Owner) && change.Override == false)
                {
                    throw new ObjectException("ObjectPermissionFieldRequiresOverride", id);
                }

                var mask = (uint)change.Mask;
                if (change.Enabled == true && (mask & ~properties.OwnerMask) != 0)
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
                var expectedMask = change.Enabled == true ? currentMask | mask : currentMask & ~mask;
                if (change.Field == ObjectPermissionField.NextOwner && (expectedMask & CopyAndTransfer) == 0)
                {
                    throw new ObjectException("NextOwnerRequiresCopyOrTransfer", id);
                }

                var agent = login();
                var body = SimMessages.ObjectPermissions(agent.Agent, agent.Session, state.LocalId, (byte)change.Field, change.Enabled, mask,
                    change.Override);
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
        /// Base/Owner rows are god-only and always set HeaderData.Override.
        /// </summary>
        public async Task<IReadOnlyList<ObjectProperties>> SetPermissionsBatchAsync(IReadOnlyList<Guid> ids, ObjectPermissionChange change,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(ids);
            if (ids.Count is 0 or > ObjectEditBatchLimit)
            {
                throw new ArgumentOutOfRangeException(nameof(ids), "Supply 1-254 objects.");
            }
            if ((change.Field is ObjectPermissionField.Base or ObjectPermissionField.Owner) && change.Override == false)
            {
                throw new ArgumentException("Base and Owner permission rows require Override.", nameof(change));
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
                    if (state.ParentLocalId != 0)
                    {
                        throw new ObjectException("PermissionsRequireRootObject", id);
                    }

                    var mask = (uint)change.Mask;
                    if (change.Enabled == true && (mask & ~properties.OwnerMask) != 0)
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
                    var expectedMask = change.Enabled == true ? currentMask | mask : currentMask & ~mask;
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
                    confirmed.Add(await ConfirmPropertiesAsync(id, "SetPermissions",
                        result => PermissionMask(result, change.Field) == expectedMask, linked.Token).ConfigureAwait(false));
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
                await EnsureOwnedAsync(id, linked.Token).ConfigureAwait(false);
                var observed = Find(id);
                if (observed.ParentLocalId != 0)
                {
                    throw new ObjectException("DeleteRequiresRootObject", id);
                }

                lock (_gate)
                {
                    _deletes.Add(id, removed);
                }

                var agent = login();
                await SendObjectAsync(id, MessageId.ObjectDelete, SimMessages.ObjectIds(agent.Agent, agent.Session, [observed.LocalId],
                    delete: true, force), linked.Token).ConfigureAwait(false);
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
        internal async Task<(WorldObjectSnapshot State, ObjectProperties? Properties)> EnsureCanModifyWithPropertiesAsync(
            Guid id, CancellationToken token)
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
        /// Resolves a mute target the way LLMuteList::get_object_to_mute_from_id does: an object id is replaced by its
        /// linkset root so muting a root also filters messages from its children.
        /// </summary>
        internal Guid GetMuteTargetId(Guid id)
        {
            lock (_gate)
            {
                var current = id;
                var visited = new HashSet<Guid>();
                while (visited.Add(current) == true
                    && _objects.TryGetValue(current, out var state) == true
                    && state.ParentLocalId != 0
                    && _localIds.TryGetValue((state.RegionHandle, state.ParentLocalId), out var parent) == true)
                {
                    current = parent;
                }

                return current;
            }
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
                _objects[id] = current;
                publish(new ObjectChangedEvent(SceneChange.Updated, current));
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

                while (found.ParentLocalId != 0)
                {
                    if (_localIds.TryGetValue((found.RegionHandle, found.ParentLocalId), out var parentId) == false
                        || _objects.TryGetValue(parentId, out var parent) == false)
                    {
                        break;
                    }

                    found = parent;
                }

                return true;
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
        /// Composes a part's parent-relative Position and Rotation through its ancestors, matching the viewer's
        /// getPositionAgent/getRotation for linked parts.
        /// </summary>
        internal bool TryGetWorldTransform(Guid id, out Vector3 position, out Quaternion rotation)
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
                var visited = new HashSet<Guid>();
                while (current.ParentLocalId != 0 && visited.Add(current.Id) == true)
                {
                    if (_localIds.TryGetValue((current.RegionHandle, current.ParentLocalId), out var parentId) == false
                        || _objects.TryGetValue(parentId, out var parent) == false
                        || parent.Position is not { } parentPosition)
                    {
                        break;
                    }

                    var parentRotation = parent.Rotation ?? Quaternion.Identity;
                    position = parentPosition + Vector3.Transform(position, parentRotation);
                    rotation = parentRotation * rotation;
                    current = parent;
                }

                return true;
            }
        }

        public void Observe(Packet packet, ulong region)
        {
            lock (_gate)
            {
                if (packet.Message is MessageId.ObjectUpdate or MessageId.ObjectUpdateCompressed)
                {
                    if (SimMessages.TryReadSceneObjects(packet, region, out var objects) == false)
                    {
                        return;
                    }

                    foreach (var row in objects)
                    {
                        if (row.IsAvatar == true || row.Id == Guid.Empty || AcceptSequence(region, row.LocalId, packet.Sequence) == false)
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
                        if (row.TextureEntry.IsEmpty == false)
                        {
                            _textureEntries[row.Id] = row.TextureEntry.ToArray();
                        }
                        if (row.MediaUrl is not null)
                        {
                            _mediaUrls[row.Id] = row.MediaUrl;
                        }
                        var transformIsOlder = _terseSequences.TryGetValue(key, out var lastTerse) == true && unchecked((int)(packet.Sequence - lastTerse)) <= 0;
                        var position = transformIsOlder ? previous?.Position : row.Position ?? previous?.Position;
                        var rotation = transformIsOlder ? previous?.Rotation : row.Rotation ?? previous?.Rotation;
                        var current = new WorldObjectSnapshot(row.Id, region, row.LocalId, row.ParentId, position,
                            rotation, row.Scale ?? previous?.Scale, (ObjectFlags)row.UpdateFlags, previous?.Properties)
                        {
                            Material = row.Material is { } material ? (ObjectMaterial)(material & MaterialTypeMask) : previous?.Material,
                            MaterialFlags = row.Material is { } code ? (byte)(code & MaterialFlagsMask) : previous?.MaterialFlags,
                            ClickAction = row.ClickAction is { } action ? (ObjectClickAction)action : previous?.ClickAction,
                            Kind = IdentifyShape(row.Shape),
                            Shape = row.Shape is { } shape ? ToShapeParameters(shape) : previous?.Shape,
                            ExtraParams = row.ExtraParams ?? previous?.ExtraParams,
                            // Compressed updates omit text unless FLAGS_TEXT is set, so keep the previous value then.
                            Text = row.HasText ? row.Text : previous?.Text,
                            TextColor = row.HasText ? row.TextColor : previous?.TextColor,
                            // Full-precision updates carry their own velocity, acceleration and omega and replace the
                            // previously observed terse values; compressed updates without them retain the old motion.
                            Velocity = row.Velocity ?? previous?.Velocity,
                            Acceleration = row.Acceleration ?? previous?.Acceleration,
                            AngularVelocity = row.AngularVelocity ?? previous?.AngularVelocity,
                            AttachmentState = row.AttachmentState ?? previous?.AttachmentState,
                            NameValues = row.NameValues ?? previous?.NameValues,
                            ReadOnlyNameValues = row.ReadOnlyNameValues ?? previous?.ReadOnlyNameValues,
                            TextureEntry = row.TextureEntry.IsEmpty == false ? row.TextureEntry.ToArray() : previous?.TextureEntry,
                        };
                        _objects[row.Id] = current;
                        publish(new ObjectChangedEvent(added ? SceneChange.Added : SceneChange.Updated, current));
                        if (_states.TryGetValue(row.Id, out var stateRead) == true)
                        {
                            stateRead.TrySetResult(current);
                        }
                        if (added == true
                            && (_creationRequireSelected == false || (current.Flags & ObjectFlags.CreateSelected) != 0)
                            && current.ParentLocalId == 0
                            && (_creationRegion == 0 || region == _creationRegion)
                            && current.Position is { } createdPosition && NearCreationRay(createdPosition) == true)
                        {
                            // With RezSelected=false the simulator does not mark the new root as create-selected, so
                            // identify it by the new root's position on the requested ray instead.
                            _created?.TrySetResult(current);
                        }
                    }
                }
                else if (packet.Message == MessageId.ImprovedTerseObjectUpdate && SimMessages.TryReadSceneDeltas(packet.Body, region, out var deltas) == true)
                {
                    foreach (var row in deltas)
                    {
                        var key = (region, row.Id);
                        if (row.IsAvatar == true
                            || _localIds.TryGetValue(key, out var id) == false
                            || (_sequences.TryGetValue(key, out var lastFull) == true && unchecked((int)(packet.Sequence - lastFull)) <= 0)
                            || (_terseSequences.TryGetValue(key, out var lastTerse) == true && unchecked((int)(packet.Sequence - lastTerse)) <= 0))
                        {
                            continue;
                        }

                        _terseSequences[key] = packet.Sequence;
                        var previous = _objects[id];
                        var current = previous with
                        {
                            Position = row.Position,
                            Rotation = row.Rotation ?? previous.Rotation,
                            Velocity = row.Velocity ?? previous.Velocity,
                            Acceleration = row.Acceleration ?? previous.Acceleration,
                            AngularVelocity = row.AngularVelocity ?? previous.AngularVelocity,
                        };
                        _objects[id] = current;
                        publish(new ObjectChangedEvent(current.Position != previous.Position ? SceneChange.Moved : SceneChange.Updated, current));
                    }
                }
                else if (packet.Message == MessageId.ObjectProperties)
                {
                    if (SimMessages.TryReadObjectProperties(packet.Body, out var properties) == false)
                    {
                        publish(new ObjectOperationUnconfirmedEvent("ReadProperties", null, "MalformedObjectProperties"));
                        return;
                    }

                    foreach (var row in properties)
                    {
                        if (_objects.TryGetValue(row.Id, out var observed) == false
                            || (_propertySequences.TryGetValue(row.Id, out var sequence) == true && unchecked((int)(packet.Sequence - sequence)) <= 0))
                        {
                            continue;
                        }

                        _propertySequences[row.Id] = packet.Sequence;
                        var currentProperties = new ObjectProperties(row.Id, row.CreatorId, row.OwnerId, row.GroupId, row.CreationDate,
                            row.BaseMask, row.OwnerMask, row.GroupMask, row.EveryoneMask, row.NextOwnerMask, row.SaleType, row.SalePrice,
                            row.Category, row.InventorySerial, row.ItemId, row.FolderId, row.FromTaskId, row.LastOwnerId, row.Name, row.Description, row.TouchName, row.SitName)
                        {
                            OwnershipCost = row.OwnershipCost,
                            AggregatePermissions = row.AggregatePermissions,
                            AggregateTexturePermissions = row.AggregateTexturePermissions,
                            AggregateOwnerTexturePermissions = row.AggregateOwnerTexturePermissions,
                            TextureIds = row.TextureIds,
                        };
                        var current = observed with { Properties = currentProperties };
                        _objects[row.Id] = current;
                        publish(new ObjectChangedEvent(SceneChange.Updated, current));
                        if (_reads.TryGetValue(row.Id, out var waiting) == true)
                        {
                            waiting.TrySetResult(currentProperties);
                        }
                    }
                }
                else if (packet.Message == MessageId.ObjectUpdateCached && SimMessages.TryReadCachedObjects(packet.Body, region, out var cached) == true)
                {
                    var requested = new List<(uint LocalId, byte CacheMissType)>();
                    foreach (var row in cached)
                    {
                        if (_cachedRequests.Count >= MaximumCachedRequests)
                        {
                            break;
                        }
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
                                _objects[id] = current;
                                publish(new ObjectChangedEvent(SceneChange.Updated, current));
                            }
                            continue;
                        }

                        var missType = _crcs.ContainsKey(key) == true ? (byte)1 : (byte)0;
                        if (_cachedRequests.TryAdd(key, missType) == true)
                        {
                            requested.Add((row.LocalId, missType));
                        }
                    }

                    if (requested.Count > 0)
                    {
                        _ = RequestCachedObjectsAsync(region, requested.ToArray());
                    }
                }
                else if (packet.Message == MessageId.KillObject && SimMessages.TryReadKilledObjectIds(packet.Body, out var ids) == true)
                {
                    foreach (var localId in ids)
                    {
                        var key = (region, localId);
                        _cachedRequests.Remove(key);
                        if (_localIds.TryGetValue(key, out var id) == true)
                        {
                            // The viewer applies every KillObject; a newer update never resurrects a killed row.
                            Remove(id, confirmedRemoval: true);
                        }
                    }
                }
            }
        }

        private async Task RequestCachedObjectsAsync(ulong region, (uint LocalId, byte CacheMissType)[] rows)
        {
            try
            {
                var agent = login();
                foreach (var batch in rows.Chunk(MaximumCachedRequestBatch))
                {
                    await sendToRegion(region, MessageId.RequestMultipleObjects, SimMessages.RequestObjects(agent.Agent, agent.Session, batch),
                        true, sessionToken)
                        .ConfigureAwait(false);
                }
            }
            catch (ObjectException error)
            {
                publish(new ObjectOperationUnconfirmedEvent("RequestCached", null, error.Code));
            }
            catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
            {
            }
        }

        private bool AcceptSequence(ulong region, uint localId, uint sequence)
        {
            var key = (region, localId);
            if (_sequences.TryGetValue(key, out var last) == true && unchecked((int)(sequence - last)) <= 0)
            {
                return false;
            }

            if (_sequences.Count >= 32768 && _sequences.ContainsKey(key) == false)
            {
                publish(new ObjectOperationUnconfirmedEvent("Observe", null, "ObjectObservationCapacityExceeded"));
                return false;
            }

            _sequences[key] = sequence;
            return true;
        }

        private bool NearCreationRay(Vector3 position)
        {
            var direction = _creationRayEnd - _creationRayStart;
            var lengthSquared = direction.LengthSquared();
            var fraction = lengthSquared > 0 ? Math.Clamp(Vector3.Dot(position - _creationRayStart, direction) / lengthSquared, 0, 1) : 0;
            var closest = _creationRayStart + direction * fraction;
            return Vector3.DistanceSquared(position, closest) <= 25;
        }

        private void Remove(Guid id, bool confirmedRemoval = false)
        {
            if (_objects.Remove(id, out var removed) == false)
            {
                return;
            }

            _localIds.Remove((removed.RegionHandle, removed.LocalId));
            _terseSequences.Remove((removed.RegionHandle, removed.LocalId));
            _crcs.Remove((removed.RegionHandle, removed.LocalId));
            _propertySequences.Remove(id);
            _textureEntries.Remove(id);
            _mediaUrls.Remove(id);
            _cachedRequests.Remove((removed.RegionHandle, removed.LocalId));
            var wasSelected = _selection.Remove(id);
            publish(new ObjectChangedEvent(SceneChange.Removed, removed));
            if (wasSelected == true)
            {
                publish(new ObjectSelectionChangedEvent(SelectedIds));
            }
            if (_reads.TryGetValue(id, out var read) == true)
            {
                read.TrySetException(new ObjectException("ObjectRemoved", id));
            }
            if (_states.TryGetValue(id, out var stateRead) == true)
            {
                stateRead.TrySetException(new ObjectException("ObjectRemoved", id));
            }
            if (_deletes.TryGetValue(id, out var deleted) == true)
            {
                if (confirmedRemoval == true)
                {
                    deleted.TrySetResult();
                }
                else
                {
                    deleted.TrySetException(new ObjectException("ObjectIdentityReplaced", id));
                }
            }
        }
    }
}
