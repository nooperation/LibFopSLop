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
        private TaskCompletionSource<WorldObjectSnapshot>? _created;
        private Vector3 _creationRayStart;
        private Vector3 _creationRayEnd;

        public IReadOnlyList<WorldObjectSnapshot> GetObserved()
        {
            lock (_gate)
            {
                return _objects.Values.ToArray();
            }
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
                "SetBehavior" => "ObjectBehaviorReadbackTimeout",
                "SetPrimitiveKind" => "ObjectShapeReadbackTimeout",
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
            const float PositionToleranceSquared = 0.02f * 0.02f;
            const float ScaleToleranceSquared = 0.001f * 0.001f;
            const float MinimumRotationDot = 0.999999f;
            if (requested.Position is { } position && (current.Position is not { } observedPosition || Vector3.DistanceSquared(position, observedPosition) > PositionToleranceSquared))
            {
                return false;
            }
            if (requested.Scale is { } scale && (current.Scale is not { } observedScale || Vector3.DistanceSquared(scale, observedScale) > ScaleToleranceSquared))
            {
                return false;
            }
            if (requested.Rotation is { } rotation
                && (current.Rotation is not { } observedRotation
                    || MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rotation), Quaternion.Normalize(observedRotation))) < MinimumRotationDot))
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

        private WorldObjectSnapshot Find(Guid id)
        {
            lock (_gate)
            {
                return _objects.TryGetValue(id, out var found) ? found : throw new ObjectException("ObjectNotObserved", id);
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
                        var current = previous with { Position = row.Position, Rotation = row.Rotation ?? previous.Rotation };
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
                else if (packet.Message == MessageId.KillObject && SimMessages.TryReadKilledObjectIds(packet.Body, out var ids) == true)
                {
                    foreach (var localId in ids)
                    {
                        if ((_terseSequences.TryGetValue(localId, out var lastTerse) == false || unchecked((int)(packet.Sequence - lastTerse)) > 0)
                            && AcceptSequence(localId, packet.Sequence) == true
                            && _localIds.TryGetValue(localId, out var id) == true)
                        {
                            Remove(id, confirmedRemoval: true);
                        }
                    }
                }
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
