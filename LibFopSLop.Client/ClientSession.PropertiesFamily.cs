using System.Collections.Concurrent;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>RequestObjectPropertiesFamily flag values from llfloaterreporter.h.</summary>
    public static class ObjectRequestFlags
    {
        public const uint ComplaintReport = 0x01 << 1;
        public const uint Pay = 0x01 << 2;
    }

    /// <summary>Hover/pay identity from ObjectPropertiesFamily: owner, group, masks, sale data and names without task inventory.</summary>
    public sealed record ObjectPropertiesFamily(
        Guid ObjectId,
        Guid OwnerId,
        Guid GroupId,
        uint BaseMask,
        uint OwnerMask,
        uint GroupMask,
        uint EveryoneMask,
        uint NextOwnerMask,
        int OwnershipCost,
        byte SaleType,
        int SalePrice,
        uint Category,
        Guid LastOwnerId,
        string Name,
        string Description)
    {
        public uint RequestFlags { get; init; }

        public override string ToString()
        {
            return nameof(ObjectPropertiesFamily);
        }
    }

    public sealed record ObjectPropertiesFamilyReceivedEvent(ObjectPropertiesFamily Family) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<ObjectPropertiesFamily>> _familyRequests = new();

        public Task<ObjectPropertiesFamily> GetObjectPropertiesFamilyAsync(Guid objectId, CancellationToken token)
        {
            return GetObjectPropertiesFamilyAsync(objectId, 0, token);
        }

        public async Task<ObjectPropertiesFamily> GetObjectPropertiesFamilyAsync(Guid objectId, uint requestFlags, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            var received = new TaskCompletionSource<ObjectPropertiesFamily>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_familyRequests.TryAdd(objectId, received) == false)
            {
                throw new ObjectException("ObjectPropertiesFamilyRequestInProgress", objectId);
            }

            try
            {
                var login = _login!;
                await Objects.SendToObjectRegionAsync(
                    objectId,
                    MessageId.RequestObjectPropertiesFamily,
                    SimMessages.RequestObjectPropertiesFamily(login.Agent, login.Session, objectId, requestFlags),
                    stop.Token)
                    .ConfigureAwait(false);
                return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ObjectException("ObjectPropertiesFamilyTimeout", objectId);
            }
            finally
            {
                _familyRequests.TryRemove(objectId, out _);
            }
        }

        private void ObserveObjectPropertiesFamily(Packet packet)
        {
            // The request carries a single object block, so the reply has no block count to read.
            if (SimMessages.TryReadObjectPropertiesFamily(packet.Body, out var family) == false)
            {
                return;
            }

            if ((family.RequestFlags & ObjectRequestFlags.Pay) != 0)
            {
                _ = AutoRemoveMuteAsync(family.OwnerId, MuteAutoRemoval.Money);
            }

            if (_familyRequests.TryGetValue(family.ObjectId, out var waiting) == true)
            {
                waiting.TrySetResult(new ObjectPropertiesFamily(
                    family.ObjectId,
                    family.OwnerId,
                    family.GroupId,
                    family.BaseMask,
                    family.OwnerMask,
                    family.GroupMask,
                    family.EveryoneMask,
                    family.NextOwnerMask,
                    family.OwnershipCost,
                    family.SaleType,
                    family.SalePrice,
                    family.Category,
                    family.LastOwnerId,
                    family.Name,
                    family.Description)
                { RequestFlags = family.RequestFlags });
                return;
            }

            _events.TryWrite(new ObjectPropertiesFamilyReceivedEvent(new ObjectPropertiesFamily(
                family.ObjectId,
                family.OwnerId,
                family.GroupId,
                family.BaseMask,
                family.OwnerMask,
                family.GroupMask,
                family.EveryoneMask,
                family.NextOwnerMask,
                family.OwnershipCost,
                family.SaleType,
                family.SalePrice,
                family.Category,
                family.LastOwnerId,
                family.Name,
                family.Description)
            { RequestFlags = family.RequestFlags }));
        }
    }
}
