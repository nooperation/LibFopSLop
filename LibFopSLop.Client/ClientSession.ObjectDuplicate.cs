using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Ray duplicate placement as the viewer's create tool builds it.</summary>
    public sealed record ObjectDuplicateRay(Vector3 RayStart, Vector3 RayEnd)
    {
        public bool BypassRaycast { get; init; }
        public bool RayEndIsIntersection { get; init; }
        public bool CopyCenters { get; init; }
        public bool CopyRotates { get; init; }
        public Guid RayTargetId { get; init; }
    }

    public sealed record ObjectDuplicatedEvent(Guid SourceId, WorldObjectSnapshot Copy) : ClientEvent;

    /// <summary>Published when a batched duplication returned every new copy.</summary>
    public sealed record ObjectsDuplicatedEvent(IReadOnlyList<Guid> SourceIds, IReadOnlyList<WorldObjectSnapshot> Copies) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private const uint DuplicateCreateSelected = 1u << 1;

        public Task<WorldObjectSnapshot> DuplicateObjectAsync(Guid objectId, Vector3 offset, CancellationToken token)
        {
            return DuplicateObjectAsync(objectId, offset, selectCopy: true, token);
        }

        public Task<WorldObjectSnapshot> DuplicateObjectAsync(Guid objectId, Vector3 offset, bool selectCopy, CancellationToken token)
        {
            ValidateDuplicateOffset(offset);
            return Objects.RunMutationAsync(objectId, "Duplicate", ct => DuplicateCoreAsync(objectId, offset, null, selectCopy, ct), token);
        }

        public Task<WorldObjectSnapshot> DuplicateObjectOnRayAsync(Guid objectId, ObjectDuplicateRay ray, CancellationToken token)
        {
            return DuplicateObjectOnRayAsync(objectId, ray, selectCopy: true, token);
        }

        public Task<WorldObjectSnapshot> DuplicateObjectOnRayAsync(Guid objectId, ObjectDuplicateRay ray, bool selectCopy, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(ray);
            ValidateDuplicateOffset(ray.RayStart);
            ValidateDuplicateOffset(ray.RayEnd);
            return Objects.RunMutationAsync(objectId, "Duplicate", ct => DuplicateCoreAsync(objectId, null, ray, selectCopy, ct), token);
        }

        public Task<IReadOnlyList<WorldObjectSnapshot>> DuplicateObjectsAsync(IReadOnlyList<Guid> objectIds, Vector3 offset, bool selectCopy, CancellationToken token)
        {
            ValidateDuplicateOffset(offset);
            return DuplicateObjectsCoreAsync(objectIds, offset, null, selectCopy, token);
        }

        public Task<IReadOnlyList<WorldObjectSnapshot>> DuplicateObjectsOnRayAsync(IReadOnlyList<Guid> objectIds, ObjectDuplicateRay ray, bool selectCopy, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(ray);
            ValidateDuplicateOffset(ray.RayStart);
            ValidateDuplicateOffset(ray.RayEnd);
            return DuplicateObjectsCoreAsync(objectIds, null, ray, selectCopy, token);
        }

        private async Task<IReadOnlyList<WorldObjectSnapshot>> DuplicateObjectsCoreAsync(IReadOnlyList<Guid> objectIds,
            Vector3? offset, ObjectDuplicateRay? ray, bool selectCopy, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = regionStop.Token;
            var sources = new WorldObjectSnapshot[objectIds.Count];
            var properties = new ObjectProperties[objectIds.Count];
            for (var index = 0; index < sources.Length; index++)
            {
                sources[index] = Objects.GetStateSnapshot(objectIds[index]);
                if (sources[index].ParentLocalId != 0)
                {
                    throw new ObjectException("ObjectDuplicateRequiresRootObject", objectIds[index]);
                }
                properties[index] = await Objects.EnsureOwnedAsync(objectIds[index], ct).ConfigureAwait(false);
                if ((properties[index].OwnerMask & (uint)ObjectPermissionBits.Copy) == 0)
                {
                    throw new ObjectException("ObjectNotCopyable", objectIds[index]);
                }
            }

            var baseline = Objects.GetObserved().Select(item => item.Id).ToHashSet();
            using var copies = _events.Subscribe<ObjectChangedEvent>(512);
            var login = _login!;
            var flags = selectCopy == true ? DuplicateCreateSelected : 0u;
            var groupId = _activeGroup?.GroupId ?? Guid.Empty;
            foreach (var region in sources.Select((source, index) => (source, index)).GroupBy(item => item.source.RegionHandle))
            {
                foreach (var batch in region.Chunk(254))
                {
                    var localIds = batch.Select(item => item.source.LocalId).ToArray();
                    var body = ray is null
                        ? SimMessages.ObjectDuplicate(login.Agent, login.Session, groupId, offset ?? Vector3.Zero, flags, localIds)
                        : SimMessages.ObjectDuplicateOnRay(
                            login.Agent,
                            login.Session,
                            groupId,
                            ray.RayStart,
                            ray.RayEnd,
                            ray.BypassRaycast,
                            ray.RayEndIsIntersection,
                            ray.CopyCenters,
                            ray.CopyRotates,
                            ray.RayTargetId,
                            flags,
                            localIds);
                    var firstId = batch.First().source.Id;
                    await QueueObjectPacketToRegionAsync(firstId, ray is null ? MessageId.ObjectDuplicate : MessageId.ObjectDuplicateOnRay, body, ct).ConfigureAwait(false);
                }
            }

            var expectedPositions = offset is { } duplicateOffset
                ? sources.Where(source => source.Position is not null)
                    .Select(source => source.Position!.Value + duplicateOffset).ToArray()
                : [];
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            var found = new List<WorldObjectSnapshot>(objectIds.Count);
            try
            {
                await foreach (var change in copies.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    if (change.Change != SceneChange.Added || change.Object.ParentLocalId != 0
                        || baseline.Contains(change.Object.Id) == true || objectIds.Contains(change.Object.Id) == true
                        || found.Any(item => item.Id == change.Object.Id) == true)
                    {
                        continue;
                    }
                    if (offset is not null)
                    {
                        if (change.Object.Position is not { } copyPosition
                            || expectedPositions.Any(position => Vector3.DistanceSquared(position, copyPosition) <= 4) == false)
                        {
                            continue;
                        }
                    }
                    try
                    {
                        await Objects.EnsureOwnedAsync(change.Object.Id, stop.Token).ConfigureAwait(false);
                    }
                    catch (ObjectException)
                    {
                        continue;
                    }

                    found.Add(Objects.GetStateSnapshot(change.Object.Id));
                    if (found.Count == objectIds.Count)
                    {
                        var result = Array.AsReadOnly(found.ToArray());
                        _events.TryWrite(new ObjectsDuplicatedEvent(Array.AsReadOnly(objectIds.ToArray()), result));
                        return result;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && ct.IsCancellationRequested == false)
            {
                throw new ObjectException("ObjectDuplicateTimedOut", objectIds[0]);
            }

            throw new ObjectException("ObjectDuplicateTimedOut", objectIds[0]);
        }

        private async Task<WorldObjectSnapshot> DuplicateCoreAsync(Guid objectId, Vector3? offset, ObjectDuplicateRay? ray, bool selectCopy, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = regionStop.Token;
            var source = Objects.GetStateSnapshot(objectId);
            if (source.ParentLocalId != 0)
            {
                throw new ObjectException("ObjectDuplicateRequiresRootObject", objectId);
            }
            var properties = await Objects.EnsureOwnedAsync(objectId, ct).ConfigureAwait(false);
            if ((properties.OwnerMask & (1u << 15)) == 0)
            {
                throw new ObjectException("ObjectNotCopyable", objectId);
            }

            var login = _login!;
            var flags = selectCopy == true ? DuplicateCreateSelected : 0u;
            var groupId = _activeGroup?.GroupId ?? Guid.Empty;
            var body = ray is null
                ? SimMessages.ObjectDuplicate(login.Agent, login.Session, groupId, offset ?? Vector3.Zero, flags, [source.LocalId])
                : SimMessages.ObjectDuplicateOnRay(login.Agent, login.Session, groupId, ray.RayStart, ray.RayEnd,
                    ray.BypassRaycast, ray.RayEndIsIntersection, ray.CopyCenters, ray.CopyRotates, ray.RayTargetId, flags, [source.LocalId]);
            using var copies = _events.Subscribe<ObjectChangedEvent>(256);
            await QueueObjectPacketToRegionAsync(objectId, ray is null ? MessageId.ObjectDuplicate : MessageId.ObjectDuplicateOnRay, body, ct).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            try
            {
                await foreach (var change in copies.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    if (change.Change != SceneChange.Added || change.Object.Id == objectId || change.Object.ParentLocalId != 0)
                    {
                        continue;
                    }

                    // The server owns final placement, so a copy is identified by its new root identity and owner.
                    await Objects.EnsureOwnedAsync(change.Object.Id, stop.Token).ConfigureAwait(false);
                    _events.TryWrite(new ObjectDuplicatedEvent(objectId, change.Object));
                    return change.Object;
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && ct.IsCancellationRequested == false)
            {
                throw new ObjectException("ObjectDuplicateTimedOut", objectId);
            }

            throw new ObjectException("ObjectDuplicateTimedOut", objectId);
        }

        private static void ValidateDuplicateOffset(Vector3 value)
        {
            if (float.IsFinite(value.X) == false || float.IsFinite(value.Y) == false || float.IsFinite(value.Z) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The duplicate offset must be finite.");
            }
        }
    }
}
