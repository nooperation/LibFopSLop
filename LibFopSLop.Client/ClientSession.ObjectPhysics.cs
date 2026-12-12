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

        /// <summary>Reads physics flags for several objects, batched at the viewer's 256-id request limit.</summary>
        public async Task<IReadOnlyList<ObjectPhysicsFetch>> GetObjectPhysicsResultsAsync(IReadOnlyList<Guid> objectIds, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var rows = await _services.CapabilitiesHttp!.GetObjectPhysicsResultsAsync(context.Grants, objectIds, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return rows;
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
            // Each simulator advertises its own supported physics shape types; a neighbour object is checked
            // against the document of the region that owns it, falling back to the active region when the
            // child has not reported features yet.
            if (change.ShapeType == ObjectPhysicsShapeType.ConvexHull
                && (GetObjectRegionFeatures(objectId) ?? _simulatorFeatures) is { PhysicsShapeTypesReported: true } features
                && features.SupportsPhysicsShapeType("Convex") == false
                && features.SupportsPhysicsShapeType("ConvexHull") == false)
            {
                throw new ObjectException("ObjectPhysicsShapeUnsupportedByRegion", objectId);
            }

            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = regionStop.Token;
            await Objects.EnsureCanModifyAsync(objectId, ct).ConfigureAwait(false);
            var state = await Objects.GetStateAsync(objectId, ct).ConfigureAwait(false);
            var baseline = await ReadObjectPhysicsAsync(objectId, ct).ConfigureAwait(false);
            var expected = baseline with
            {
                ShapeType = change.ShapeType ?? baseline.ShapeType,
                Density = change.Density ?? baseline.Density,
                Friction = change.Friction ?? baseline.Friction,
                Restitution = change.Restitution ?? baseline.Restitution,
                GravityMultiplier = change.GravityMultiplier ?? baseline.GravityMultiplier,
            };
            // The capability may omit material fields for a linked part; the viewer keeps its cached zeroes for those
            // and still sends the full ExtraPhysics block (llviewerobject.cpp:262-266,7270-7278).
            var density = change.Density ?? baseline.Density ?? 0;
            var friction = change.Friction ?? baseline.Friction ?? 0;
            var restitution = change.Restitution ?? baseline.Restitution ?? 0;
            var gravity = change.GravityMultiplier ?? baseline.GravityMultiplier ?? 0;
            if (expected.ShapeType == ObjectPhysicsShapeType.None && state.ParentLocalId == 0)
            {
                throw new ObjectException("WorldRootCannotUseNoneShape", objectId);
            }
            if (IsUnchanged(change, baseline) == true)
            {
                return baseline;
            }
            var flags = state.Flags;
            var physics = (flags & ObjectFlags.Physics) != 0;
            var temporary = (flags & ObjectFlags.Temporary) != 0;
            var phantom = (flags & ObjectFlags.Phantom) != 0;
            var login = _login!;
            var body = SimMessages.ObjectPhysics(login.Agent, login.Session, state.LocalId, physics, temporary, phantom, (byte)expected.ShapeType, density, friction, restitution, gravity);
            await QueueObjectPacketToRegionAsync(objectId, MessageId.ObjectFlagUpdate, body, ct).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            try
            {
                while (true)
                {
                    var actual = await ReadObjectPhysicsAsync(objectId, stop.Token).ConfigureAwait(false);
                    if (PhysicsMatches(change, baseline, actual) == true)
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

        private static bool IsUnchanged(ObjectPhysicsChange change, ObjectPhysicsSnapshot baseline)
        {
            return (change.ShapeType is null || change.ShapeType == baseline.ShapeType)
                && (change.Density is null || (baseline.Density is { } density && PhysicsValueMatches(change.Density, density)))
                && (change.Friction is null || (baseline.Friction is { } friction && PhysicsValueMatches(change.Friction, friction)))
                && (change.Restitution is null || (baseline.Restitution is { } restitution && PhysicsValueMatches(change.Restitution, restitution)))
                && (change.GravityMultiplier is null || (baseline.GravityMultiplier is { } gravity && PhysicsValueMatches(change.GravityMultiplier, gravity)));
        }

        /// <summary>
        /// Compares only values the caller asked for or the baseline already had; a capability answer without material
        /// fields proves the shape but cannot confirm material values.
        /// </summary>
        private static bool PhysicsMatches(ObjectPhysicsChange change, ObjectPhysicsSnapshot baseline, ObjectPhysicsSnapshot actual)
        {
            if ((change.ShapeType ?? baseline.ShapeType) != actual.ShapeType)
            {
                return false;
            }

            return MatchesMaterial(change.Density, baseline.Density, actual.Density)
                && MatchesMaterial(change.Friction, baseline.Friction, actual.Friction)
                && MatchesMaterial(change.Restitution, baseline.Restitution, actual.Restitution)
                && MatchesMaterial(change.GravityMultiplier, baseline.GravityMultiplier, actual.GravityMultiplier);
        }

        private static bool MatchesMaterial(float? requested, float? baseline, float? actual)
        {
            if (requested is { } value)
            {
                return PhysicsValueMatches(value, actual);
            }

            return baseline is not { } known || PhysicsValueMatches(known, actual);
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
                var root = Objects.GetByLocalId(_login!.RegionHandle, localId);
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
