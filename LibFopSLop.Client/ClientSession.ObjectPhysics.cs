using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        public async Task<ObjectPhysicsSnapshot> GetObjectPhysicsAsync(Guid objectId, CancellationToken token)
        {
            await Objects.GetStateAsync(objectId, token).ConfigureAwait(false);
            return await ReadObjectPhysicsAsync(objectId, token).ConfigureAwait(false);
        }

        private async Task<ObjectPhysicsSnapshot> ReadObjectPhysicsAsync(Guid objectId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var data = await _services.CapabilitiesHttp!.GetObjectPhysicsAsync(context.Grants, objectId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            var result = PhysicsSnapshot(objectId, data);
            _events.TryWrite(new ObjectPhysicsPropertiesChangedEvent(result));
            return result;
        }

        public Task<ObjectPhysicsSnapshot> SetObjectPhysicsAsync(Guid objectId, ObjectPhysicsChange change, CancellationToken token)
        {
            return Objects.RunMutationAsync(objectId, "SetPhysics", ct => SetObjectPhysicsCoreAsync(objectId, change, ct), token);
        }

        private async Task<ObjectPhysicsSnapshot> SetObjectPhysicsCoreAsync(Guid objectId, ObjectPhysicsChange change, CancellationToken token)
        {
            var context = GetRegionContext();
            if (change.ShapeType == ObjectPhysicsShapeType.ConvexHull
                && _simulatorFeatures is { PhysicsShapeTypesReported: true } features
                && features.SupportsPhysicsShapeType("Convex") == false
                && features.SupportsPhysicsShapeType("ConvexHull") == false)
            {
                throw new ObjectException("ObjectPhysicsShapeUnsupportedByRegion", objectId);
            }

            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = regionStop.Token;
            await Objects.EnsureOwnedAsync(objectId, ct, requireModify: true).ConfigureAwait(false);
            var state = await Objects.GetStateAsync(objectId, ct).ConfigureAwait(false);
            if (state.ParentLocalId != 0)
            {
                throw new ObjectException("WorldRootPhysicsRequired", objectId);
            }
            var baseline = await ReadObjectPhysicsAsync(objectId, ct).ConfigureAwait(false);
            var expected = baseline with
            {
                ShapeType = change.ShapeType ?? baseline.ShapeType,
                Density = change.Density ?? baseline.Density,
                Friction = change.Friction ?? baseline.Friction,
                Restitution = change.Restitution ?? baseline.Restitution,
                GravityMultiplier = change.GravityMultiplier ?? baseline.GravityMultiplier,
            };
            if (expected.Density is not { } density || expected.Friction is not { } friction || expected.Restitution is not { } restitution || expected.GravityMultiplier is not { } gravity)
            {
                throw new ObjectException("ObjectPhysicsMaterialFieldsUnavailable", objectId);
            }
            if (expected.ShapeType == ObjectPhysicsShapeType.None)
            {
                throw new ObjectException("WorldRootCannotUseNoneShape", objectId);
            }
            if (expected == baseline)
            {
                return baseline;
            }
            var flags = state.Flags;
            var physics = (flags & ObjectFlags.Physics) != 0;
            var temporary = (flags & ObjectFlags.Temporary) != 0;
            var phantom = (flags & ObjectFlags.Phantom) != 0;
            var login = _login!;
            var body = SimMessages.ObjectPhysics(login.Agent, login.Session, state.LocalId, physics, temporary, phantom,
                (byte)expected.ShapeType, density, friction, restitution, gravity);
            await QueueObjectPacketAsync(MessageId.ObjectFlagUpdate, body, ct).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            try
            {
                while (true)
                {
                    var actual = await ReadObjectPhysicsAsync(objectId, stop.Token).ConfigureAwait(false);
                    if (PhysicsMatches(expected, actual) == true)
                    {
                        var fresh = await Objects.GetStateAsync(objectId, stop.Token).ConfigureAwait(false);
                        const ObjectFlags PreservedFlags = ObjectFlags.Physics | ObjectFlags.Temporary | ObjectFlags.Phantom;
                        if ((fresh.Flags & PreservedFlags) != (flags & PreservedFlags))
                        {
                            throw new ObjectException("ObjectPhysicsBehaviorPreservationUnconfirmed", objectId);
                        }
                        return actual;
                    }
                    await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && ct.IsCancellationRequested == false)
            {
                throw new ObjectException("ObjectPhysicsReadbackTimeout", objectId);
            }
        }

        private static ObjectPhysicsSnapshot PhysicsSnapshot(Guid objectId, ObjectPhysicsData data)
        {
            return new ObjectPhysicsSnapshot(objectId, (ObjectPhysicsShapeType)data.ShapeType, data.Density, data.Friction, data.Restitution, data.GravityMultiplier);
        }

        private static bool PhysicsMatches(ObjectPhysicsSnapshot expected, ObjectPhysicsSnapshot actual)
        {
            return expected.ShapeType == actual.ShapeType
                && PhysicsValueMatches(expected.Density, actual.Density) == true
                && PhysicsValueMatches(expected.Friction, actual.Friction) == true
                && PhysicsValueMatches(expected.Restitution, actual.Restitution) == true
                && PhysicsValueMatches(expected.GravityMultiplier, actual.GravityMultiplier) == true;
        }

        private static bool PhysicsValueMatches(float? expected, float? actual)
        {
            return expected is { } first && actual is { } second && Math.Abs(first - second) <= Math.Max(0.00001f, Math.Abs(first) * 0.000001f);
        }

        private void ObserveObjectPhysics(SimulatorQueueMessage message, RegionContext context)
        {
            if (message.Name != "ObjectPhysicsProperties" || ReferenceEquals(context, _regionContext) == false)
            {
                return;
            }
            if (message.Body is not LlsdXml.Map body || InventoryAis.Field(body, "ObjectData") is not LlsdXml.Array objects)
            {
                _events.TryWrite(new EventQueueDiagnosticEvent("MalformedObjectPhysicsProperties"));
                return;
            }
            foreach (var entry in objects.Items)
            {
                if (entry is not LlsdXml.Map map)
                {
                    _events.TryWrite(new EventQueueDiagnosticEvent("MalformedObjectPhysicsProperties"));
                    continue;
                }
                var localId = InventoryAis.Field(map, "LocalID") switch
                {
                    LlsdXml.Scalar<int> number => unchecked((uint)number.Data),
                    LlsdXml.Scalar<uint> number => number.Data,
                    _ => 0u,
                };
                if (localId == 0)
                {
                    _events.TryWrite(new EventQueueDiagnosticEvent("MalformedObjectPhysicsProperties"));
                    continue;
                }
                var root = Objects.GetByLocalId(localId);
                if (root is null)
                {
                    continue;
                }
                try
                {
                    var data = GridHttp.ReadObjectPhysicsData(map, null);
                    _events.TryWrite(new ObjectPhysicsPropertiesChangedEvent(PhysicsSnapshot(root.Id, data)));
                }
                catch (GridException error) when (error.Code == GridErrorCode.InvalidCapabilityResponse)
                {
                    _events.TryWrite(new EventQueueDiagnosticEvent("MalformedObjectPhysicsProperties"));
                }
            }
        }
    }
}
