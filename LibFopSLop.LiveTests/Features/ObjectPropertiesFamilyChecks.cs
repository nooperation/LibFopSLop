using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectPropertiesFamilyChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var ownerProperties = await owner.Objects.GetPropertiesAsync(objectId, token);
            var family = await owner.Objects.GetPropertiesFamilyAsync(objectId, token);
            if (family.ObjectId != objectId
                || family.OwnerId != ownerProperties.OwnerId
                || family.GroupId != ownerProperties.GroupId
                || family.OwnerMask != ownerProperties.OwnerMask
                || family.NextOwnerMask != ownerProperties.NextOwnerMask
                || family.SaleType != ownerProperties.SaleType
                || family.Category != ownerProperties.Category)
            {
                throw new LiveCheckException("PropertiesFamilyDiffersFromProperties");
            }

            if (family.Name != ownerProperties.Name)
            {
                throw new LiveCheckException("PropertiesFamilyNameMismatch");
            }

            var peerFamily = await observer.Objects.GetPropertiesFamilyAsync(objectId, token);
            if (peerFamily.ObjectId != objectId || peerFamily.OwnerId != family.OwnerId || peerFamily.Name != family.Name)
            {
                throw new LiveCheckException("PropertiesFamilyPeerMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-properties-family",
                code = "HoverIdentityConfirmedByBothBots",
                objectId,
                ownerId = family.OwnerId,
                saleType = family.SaleType,
                ownershipCost = family.OwnershipCost,
                nextOwnerMask = family.NextOwnerMask,
                nameLength = family.Name.Length,
            }));
        }
    }
}
