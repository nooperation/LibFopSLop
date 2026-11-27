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

    internal sealed partial class ClientSession
    {
        private const uint DuplicateCreateSelected = 1u << 1;

        public Task<WorldObjectSnapshot> DuplicateObjectAsync(Guid objectId, Vector3 offset, CancellationToken token)
        {
            ValidateDuplicateOffset(offset);
            return Objects.RunMutationAsync(objectId, "Duplicate", ct => DuplicateCoreAsync(objectId, offset, null, ct), token);
        }

        public Task<WorldObjectSnapshot> DuplicateObjectOnRayAsync(Guid objectId, ObjectDuplicateRay ray, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(ray);
            ValidateDuplicateOffset(ray.RayStart);
            ValidateDuplicateOffset(ray.RayEnd);
            ArgumentOutOfRangeException.ThrowIfEqual(ray.RayTargetId, Guid.Empty);
            return Objects.RunMutationAsync(objectId, "Duplicate", ct => DuplicateCoreAsync(objectId, null, ray, ct), token);
        }

        private async Task<WorldObjectSnapshot> DuplicateCoreAsync(Guid objectId, Vector3? offset, ObjectDuplicateRay? ray, CancellationToken token)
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
            var body = ray is null
                ? SimMessages.ObjectDuplicate(login.Agent, login.Session, Guid.Empty, offset ?? Vector3.Zero, DuplicateCreateSelected, [source.LocalId])
                : SimMessages.ObjectDuplicateOnRay(login.Agent, login.Session, Guid.Empty, ray.RayStart, ray.RayEnd,
                    ray.BypassRaycast, ray.RayEndIsIntersection, ray.CopyCenters, ray.CopyRotates, ray.RayTargetId, DuplicateCreateSelected, [source.LocalId]);
            using var copies = _events.Subscribe<ObjectChangedEvent>(256);
            await Objects.SendAsync(ray is null ? MessageId.ObjectDuplicate : MessageId.ObjectDuplicateOnRay, body, ct).ConfigureAwait(false);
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
