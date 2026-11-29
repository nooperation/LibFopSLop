using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed class ObjectController(
        Func<LoginData> login,
        CancellationToken sessionToken,
        TimeProvider time,
        Func<MessageId, byte[], CancellationToken, Task> send,
        Action<ClientEvent> publish)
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
        };
        private readonly Lock _gate = new();
        private readonly SemaphoreSlim _mutations = new(1, 1);
        private readonly Dictionary<Guid, WorldObjectSnapshot> _objects = [];
        private readonly Dictionary<uint, Guid> _localIds = [];
        private readonly Dictionary<uint, uint> _sequences = [];
        private readonly Dictionary<uint, uint> _terseSequences = [];
        private readonly Dictionary<Guid, TaskCompletionSource<WorldObjectSnapshot>> _states = [];
        private readonly Dictionary<Guid, TaskCompletionSource<ObjectProperties>> _reads = [];
        private readonly Dictionary<Guid, TaskCompletionSource> _deletes = [];
        private readonly Dictionary<Guid, uint> _propertySequences = [];
        private readonly Dictionary<Guid, byte[]> _textureEntries = [];
        private readonly Dictionary<Guid, string> _mediaUrls = [];
        private readonly HashSet<uint> _cachedRequests = [];
        private TaskCompletionSource<WorldObjectSnapshot>? _created;
        private Vector3 _creationRayStart;
        private Vector3 _creationRayEnd;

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
                _textureEntries.Clear();
                _mediaUrls.Clear();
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

        internal bool TryGetObjectByLocalId(uint localId, out WorldObjectSnapshot found)
        {
            lock (_gate)
            {
                if (_localIds.TryGetValue(localId, out var id) == true && _objects.TryGetValue(id, out found!))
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
                return await CreateCoreAsync("Create", MessageId.ObjectAdd, rayStart, creation.Position,
                    agent => SimMessages.AddObject(agent.Agent, agent.Session, creation.GroupId, rayStart, creation.Position,
                        creation.Placement == ObjectPlacement.SurfacePoint, creation.Scale, creation.Rotation, (byte)creation.Material, shape),
                    null, null, null, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }

        internal Task<WorldObjectSnapshot> RezInventoryWithinMutationAsync(SimInventoryItem item, InventoryObjectPlacement placement, CancellationToken token)
        {
            var start = placement.RayStart ?? placement.Position + new Vector3(0, 0, 1);
            var bypass = placement.Placement == ObjectPlacement.SurfacePoint;
            var end = bypass == true ? placement.Position : 2 * placement.Position - start;
            return CreateCoreAsync("RezInventory", MessageId.RezObject, start, placement.Position,
                agent => SimMessages.RezInventoryObject(agent.Agent, agent.Session, placement.GroupId, start, end, bypass, item),
                item.CreatorId, item.ItemId, item.Name, token);
        }

        private async Task<WorldObjectSnapshot> CreateCoreAsync(
            string operation,
            MessageId message,
            Vector3 rayStart,
            Vector3 rayEnd,
            Func<LoginData, byte[]> encode,
            Guid? expectedCreator,
            Guid? inventoryItemId,
            string? expectedName,
            CancellationToken token)
        {
            var received = new TaskCompletionSource<WorldObjectSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            Guid? createdId = null;
            try
            {
                lock (_gate)
                {
                    _creationRayStart = rayStart;
                    _creationRayEnd = rayEnd;
                    _created = received;
                }

                var agent = login();
                await send(message, encode(agent), token).ConfigureAwait(false);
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
                await send(MessageId.RequestMultipleObjects, SimMessages.RequestObject(agent.Agent, agent.Session, observed.LocalId), linked.Token).ConfigureAwait(false);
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
                await send(MessageId.MultipleObjectUpdate, body, linked.Token).ConfigureAwait(false);
                if (separateRotation == true)
                {
                    var rotationBody = SimMessages.ObjectTransform(agent.Agent, agent.Session, observed.LocalId, null, transform.Rotation, null, transform.ApplyToLinkedSet, false);
                    await send(MessageId.MultipleObjectUpdate, rotationBody, linked.Token).ConfigureAwait(false);
                }

                return await ConfirmStateAsync(id, "SetTransform", state => MatchesTransform(state, transform), linked.Token).ConfigureAwait(false);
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
                    if (_localIds.TryGetValue(observed.ParentLocalId, out var parent) == false)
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
                await send(MessageId.MultipleObjectUpdate, body, linked.Token).ConfigureAwait(false);
                if (separateRotation == true)
                {
                    var rotationBody = SimMessages.ObjectTransform(agent.Agent, agent.Session, observed.LocalId, null, transform.Rotation, null, false, false);
                    await send(MessageId.MultipleObjectUpdate, rotationBody, linked.Token).ConfigureAwait(false);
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
                foreach (var id in ids)
                {
                    await EnsureOwnedAsync(id, linked.Token, requireModify: true).ConfigureAwait(false);
                    var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                    if (link == true && state.ParentLocalId != 0)
                    {
                        throw new ObjectException("LinkRequiresRootObjects", id);
                    }
                    if (link == false && state.ParentLocalId != 0)
                    {
                        lock (_gate)
                        {
                            if (_localIds.ContainsKey(state.ParentLocalId) == false)
                            {
                                throw new ObjectException("UnlinkParentNotObserved", id);
                            }
                        }
                    }
                }

                var agent = login();
                var localIds = ids.Select(id => Find(id).LocalId).ToArray();
                var message = link == true ? MessageId.ObjectLink : MessageId.ObjectDelink;
                await send(message, SimMessages.ObjectIds(agent.Agent, agent.Session, localIds), linked.Token).ConfigureAwait(false);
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
                await EnsureOwnedAsync(id, linked.Token, requireModify: true).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.ParentLocalId != 0)
                {
                    throw new ObjectException("SaleInfoRequiresRootObject", id);
                }

                var agent = login();
                await send(MessageId.ObjectSaleInfo, SimMessages.ObjectSaleInfo(agent.Agent, agent.Session, state.LocalId, (byte)sale.Type, sale.Price),
                    linked.Token).ConfigureAwait(false);
                var confirmed = await ConfirmPropertiesAsync(id, "SetSaleInfo",
                    properties => properties.SaleType == (byte)sale.Type && properties.SalePrice == sale.Price, linked.Token).ConfigureAwait(false);
                publish(new ObjectSaleUpdatedEvent(id, sale));
                return confirmed;
            }
            finally
            {
                _mutations.Release();
            }
        }

        public async Task<ObjectProperties> SetOwnerAsync(Guid id, Guid ownerId, Guid groupId, CancellationToken token)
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
                await send(MessageId.ObjectOwner, SimMessages.ObjectOwner(agent.Agent, agent.Session, state.LocalId, ownerId, groupId, bypassPermissions: false),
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
                await send(MessageId.ObjectGroup, SimMessages.ObjectGroup(agent.Agent, agent.Session, groupId, state.LocalId),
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
                await EnsureOwnedAsync(id, linked.Token, requireModify: true).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.ParentLocalId != 0)
                {
                    throw new ObjectException("ObjectSearchRequiresRootObject", id);
                }

                var agent = login();
                await send(MessageId.ObjectIncludeInSearch,
                    SimMessages.ObjectIncludeInSearch(agent.Agent, agent.Session, state.LocalId, includeInSearch), linked.Token).ConfigureAwait(false);
                return await ConfirmStateAsync(id, "SetIncludeInSearch",
                    snapshot => SimMessages.HasFlag((uint)snapshot.Flags, 15) == includeInSearch, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _mutations.Release();
            }
        }
        public async Task<WorldObjectSnapshot> DragAsync(Guid id, Vector3 destination, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
            await _mutations.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await EnsureOwnedAsync(id, linked.Token, requireModify: true).ConfigureAwait(false);
                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.ParentLocalId != 0)
                {
                    throw new ObjectException("DragRequiresRootObject", id);
                }
                if (state.Position is not { } start)
                {
                    throw new ObjectException("DragPositionUnavailable", id);
                }

                var agent = login();
                await send(MessageId.ObjectGrab, SimMessages.ObjectGrab(agent.Agent, agent.Session, state.LocalId), linked.Token).ConfigureAwait(false);
                try
                {
                    const int StepCount = 3;
                    for (var step = 1; step <= StepCount; step++)
                    {
                        // The viewer streams grab updates while the pointer moves; a grabbed root follows the target point.
                        var grabPosition = Vector3.Lerp(start, destination, step / (float)StepCount);
                        await send(MessageId.ObjectGrabUpdate,
                            SimMessages.ObjectGrabUpdate(agent.Agent, agent.Session, id, Vector3.Zero, grabPosition, 50), linked.Token).ConfigureAwait(false);
                        await Task.Delay(TimeSpan.FromMilliseconds(100), time, linked.Token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    await ReleaseGrabAsync(id, state.LocalId).ConfigureAwait(false);
                }

                const float ToleranceSquared = 0.25f * 0.25f;
                var confirmed = await ConfirmStateAsync(id, "Drag",
                    current => current.Position is { } position && Vector3.DistanceSquared(position, destination) <= ToleranceSquared, linked.Token).ConfigureAwait(false);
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
                var properties = await EnsureOwnedAsync(id, linked.Token, requireModify: true).ConfigureAwait(false);
                if (properties.TextureIds.Count == 0)
                {
                    throw new ObjectException("SurfaceTextureFacesUnavailable", id);
                }
                if (face >= properties.TextureIds.Count)
                {
                    throw new ObjectException("SurfaceTextureFaceOutOfRange", id);
                }

                var state = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (state.ParentLocalId != 0)
                {
                    throw new ObjectException("SurfaceTextureRequiresRootObject", id);
                }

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
                await send(MessageId.ObjectImage, SimMessages.ObjectImage(agent.Agent, agent.Session, state.LocalId, mediaUrl, encoded),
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
                await send(MessageId.ObjectDeGrab, SimMessages.ObjectDeGrab(agent.Agent, agent.Session, localId), cleanup.Token).ConfigureAwait(false);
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
                await EnsureOwnedAsync(id, linked.Token, requireModify: true).ConfigureAwait(false);
                var observed = await GetStateAsync(id, linked.Token).ConfigureAwait(false);
                if (observed.ParentLocalId != 0)
                {
                    throw new ObjectException("EditRequiresRootObject", id);
                }
                if (operation == "SetPrimitiveKind" && observed.Kind is null)
                {
                    throw new ObjectException("PrimitiveShapeNotSupported", id);
                }

                await send(message, encode(login(), observed), linked.Token).ConfigureAwait(false);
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
            try
            {
                var agent = login();
                selectionRequested = true;
                await send(MessageId.ObjectSelect, SimMessages.ObjectIds(agent.Agent, agent.Session, [observed.LocalId]), linked.Token).ConfigureAwait(false);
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

                if (selectionRequested == true && sessionToken.IsCancellationRequested == false)
                {
                    var agent = login();
                    try
                    {
                        await send(MessageId.ObjectDeselect, SimMessages.ObjectIds(agent.Agent, agent.Session, [observed.LocalId]), sessionToken).ConfigureAwait(false);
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
                var body = SimMessages.ObjectPermissions(agent.Agent, agent.Session, state.LocalId, (byte)change.Field, change.Enabled, mask);
                await send(MessageId.ObjectPermissions, body, linked.Token).ConfigureAwait(false);
                return await ConfirmPropertiesAsync(id, "SetPermissions", result => PermissionMask(result, change.Field) == expectedMask, linked.Token).ConfigureAwait(false);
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
                await EnsureOwnedAsync(id, linked.Token, requireModify: true).ConfigureAwait(false);
                var observed = Find(id);
                var agent = login();
                var message = description ? MessageId.ObjectDescription : MessageId.ObjectName;
                await send(message, SimMessages.ObjectText(agent.Agent, agent.Session, observed.LocalId, text), linked.Token).ConfigureAwait(false);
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

        public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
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
                await send(MessageId.ObjectDelete, SimMessages.ObjectIds(agent.Agent, agent.Session, [observed.LocalId], delete: true), linked.Token).ConfigureAwait(false);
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

        internal WorldObjectSnapshot? GetByLocalId(uint localId)
        {
            lock (_gate)
            {
                if (_localIds.TryGetValue(localId, out var id) == true && _objects.TryGetValue(id, out var found) == true && found.LocalId == localId)
                {
                    return found;
                }
                return null;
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
                        if (row.IsAvatar == true || row.Id == Guid.Empty || AcceptSequence(row.LocalId, packet.Sequence) == false)
                        {
                            continue;
                        }

                        var added = _objects.TryGetValue(row.Id, out var previous) == false;
                        if (previous is not null && previous.LocalId != row.LocalId)
                        {
                            _localIds.Remove(previous.LocalId);
                            _terseSequences.Remove(previous.LocalId);
                        }

                        if (_localIds.TryGetValue(row.LocalId, out var oldId) == true && oldId != row.Id)
                        {
                            Remove(oldId);
                        }

                        _localIds[row.LocalId] = row.Id;
                        _cachedRequests.Remove(row.LocalId);
                        if (row.TextureEntry.IsEmpty == false)
                        {
                            _textureEntries[row.Id] = row.TextureEntry.ToArray();
                        }
                        if (row.MediaUrl is not null)
                        {
                            _mediaUrls[row.Id] = row.MediaUrl;
                        }
                        var transformIsOlder = _terseSequences.TryGetValue(row.LocalId, out var lastTerse) == true && unchecked((int)(packet.Sequence - lastTerse)) <= 0;
                        var position = transformIsOlder ? previous?.Position : row.Position ?? previous?.Position;
                        var rotation = transformIsOlder ? previous?.Rotation : row.Rotation ?? previous?.Rotation;
                        var current = new WorldObjectSnapshot(row.Id, region, row.LocalId, row.ParentId, position,
                            rotation, row.Scale ?? previous?.Scale, (ObjectFlags)row.UpdateFlags, previous?.Properties)
                        {
                            Material = row.Material is { } material ? (ObjectMaterial)(material & MaterialTypeMask) : previous?.Material,
                            MaterialFlags = row.Material is { } code ? (byte)(code & MaterialFlagsMask) : previous?.MaterialFlags,
                            ClickAction = row.ClickAction is { } action ? (ObjectClickAction)action : previous?.ClickAction,
                            Kind = IdentifyShape(row.Shape),
                            Shape = row.ShapeIsPacked == false && row.Shape is { } shape ? ToShapeParameters(shape) : previous?.Shape,
                            ExtraParams = row.ExtraParams ?? previous?.ExtraParams,
                            // Compressed updates omit text unless FLAGS_TEXT is set, so keep the previous value then.
                            Text = row.HasText ? row.Text : previous?.Text,
                            TextColor = row.HasText ? row.TextColor : previous?.TextColor,
                            // Full updates carry no motion; the viewer keeps the last terse velocity and acceleration.
                            Velocity = previous?.Velocity,
                            Acceleration = previous?.Acceleration,
                            AngularVelocity = previous?.AngularVelocity,
                        };
                        _objects[row.Id] = current;
                        publish(new ObjectChangedEvent(added ? SceneChange.Added : SceneChange.Updated, current));
                        if (_states.TryGetValue(row.Id, out var stateRead) == true)
                        {
                            stateRead.TrySetResult(current);
                        }
                        if (added == true && (current.Flags & ObjectFlags.CreateSelected) != 0
                            && current.ParentLocalId == 0 && current.Position is { } createdPosition && NearCreationRay(createdPosition) == true)
                        {
                            _created?.TrySetResult(current);
                        }
                    }
                }
                else if (packet.Message == MessageId.ImprovedTerseObjectUpdate && SimMessages.TryReadSceneDeltas(packet.Body, region, out var deltas) == true)
                {
                    foreach (var row in deltas)
                    {
                        if (row.IsAvatar == true
                            || _localIds.TryGetValue(row.Id, out var id) == false
                            || (_sequences.TryGetValue(row.Id, out var lastFull) == true && unchecked((int)(packet.Sequence - lastFull)) <= 0)
                            || (_terseSequences.TryGetValue(row.Id, out var lastTerse) == true && unchecked((int)(packet.Sequence - lastTerse)) <= 0))
                        {
                            continue;
                        }

                        _terseSequences[row.Id] = packet.Sequence;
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
                else if (packet.Message == MessageId.ObjectUpdateCached && SimMessages.TryReadCachedObjectIds(packet.Body, region, out var cachedIds) == true)
                {
                    var requested = new List<uint>();
                    foreach (var localId in cachedIds)
                    {
                        if (_cachedRequests.Count >= MaximumCachedRequests)
                        {
                            break;
                        }
                        if (_localIds.ContainsKey(localId) == false && _cachedRequests.Add(localId) == true)
                        {
                            requested.Add(localId);
                        }
                    }

                    if (requested.Count > 0)
                    {
                        _ = RequestCachedObjectsAsync(requested.ToArray());
                    }
                }
                else if (packet.Message == MessageId.KillObject && SimMessages.TryReadKilledObjectIds(packet.Body, out var ids) == true)
                {
                    foreach (var localId in ids)
                    {
                        _cachedRequests.Remove(localId);
                        if (_localIds.TryGetValue(localId, out var id) == true)
                        {
                            // The viewer applies every KillObject; a newer update never resurrects a killed row.
                            Remove(id, confirmedRemoval: true);
                        }
                    }
                }
            }
        }

        private async Task RequestCachedObjectsAsync(uint[] localIds)
        {
            try
            {
                var agent = login();
                foreach (var batch in localIds.Chunk(MaximumCachedRequestBatch))
                {
                    await send(MessageId.RequestMultipleObjects, SimMessages.RequestObjects(agent.Agent, agent.Session, batch), sessionToken).ConfigureAwait(false);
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

        private bool AcceptSequence(uint localId, uint sequence)
        {
            if (_sequences.TryGetValue(localId, out var last) == true && unchecked((int)(sequence - last)) <= 0)
            {
                return false;
            }

            if (_sequences.Count >= 32768 && _sequences.ContainsKey(localId) == false)
            {
                publish(new ObjectOperationUnconfirmedEvent("Observe", null, "ObjectObservationCapacityExceeded"));
                return false;
            }

            _sequences[localId] = sequence;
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

            _localIds.Remove(removed.LocalId);
            _terseSequences.Remove(removed.LocalId);
            _propertySequences.Remove(id);
            _textureEntries.Remove(id);
            _mediaUrls.Remove(id);
            _cachedRequests.Remove(removed.LocalId);
            publish(new ObjectChangedEvent(SceneChange.Removed, removed));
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
