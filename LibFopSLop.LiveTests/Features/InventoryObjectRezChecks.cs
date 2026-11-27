using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class InventoryObjectRezChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid originalId, CancellationToken token)
        {
            await owner.Objects.SetTransformAsync(originalId, new ObjectTransform(Scale: new Vector3(1.1f, 0.6f, 0.8f)), token);
            await owner.Objects.SetMaterialAsync(originalId, ObjectMaterial.Glass, token);
            await ObjectInventoryCopyChecks.RunAsync(owner, observer, originalId, token, async (item, ct) =>
            {
                var source = await owner.Objects.GetStateAsync(originalId, ct);
                var properties = await owner.Objects.GetPropertiesAsync(originalId, ct);
                var position = source.Position ?? throw new LiveCheckException("SourceObjectPositionMissing");
                var target = position + new Vector3(2, 0, 0);
                var baseline = owner.Objects.GetObserved().Select(root => root.Id).ToHashSet();
                using var events = owner.Subscribe<InventoryObjectRezzedEvent>();
                Guid? rezzedId = null;
                try
                {
                    var root = await owner.Objects.RezInventoryAsync(item.Id, new InventoryObjectPlacement(target - new Vector3(0, 0, 10))
                    {
                        Placement = ObjectPlacement.Raycast,
                        RayStart = target + new Vector3(0, 0, 2),
                    }, ct);
                    rezzedId = root.Id;
                    if (baseline.Contains(root.Id) == true)
                    {
                        throw new LiveCheckException("InventoryRezRootNotNew");
                    }
                    var seen = await observer.Objects.GetStateAsync(root.Id, ct);
                    var peerProperties = await observer.Objects.GetPropertiesAsync(root.Id, ct);
                    if (peerProperties.OwnerId != owner.Avatar.Id
                        || peerProperties.CreatorId != properties.CreatorId
                        || peerProperties.Name != properties.Name
                        || peerProperties.Description != properties.Description
                        || seen.Kind != source.Kind
                        || seen.Material != source.Material
                        || seen.Scale is not { } scale
                        || source.Scale is not { } expectedScale
                        || Vector3.DistanceSquared(scale, expectedScale) > 0.0001f)
                    {
                        throw new LiveCheckException("InventoryRezObserverStoredObjectMismatch");
                    }
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
                    await using var reader = events.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    if (await reader.MoveNextAsync() == false || reader.Current.ItemId != item.Id || reader.Current.ObjectId != root.Id)
                    {
                        throw new LiveCheckException("InventoryRezEventUnconfirmed");
                    }
                    var retained = await owner.Inventory.FetchItemDetailsAsync(item.Id, cancellationToken: ct);
                    await observer.Objects.GetStateAsync(originalId, ct);
                    if (retained.OwnerId != owner.Avatar.Id || retained.Item.ParentId != item.ParentId)
                    {
                        throw new LiveCheckException("InventoryRezSourceRetentionUnconfirmed");
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-rez-inventory",
                        code = "ObserverStoredGeometryMaterialPropertiesAndInventoryRetentionConfirmed",
                        inventoryReferenceMatched = reader.Current.InventoryReferenceMatched,
                    }));
                }
                finally
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var candidates = owner.Objects.GetObserved().Where(root => root.Id == rezzedId
                        || (baseline.Contains(root.Id) == false && root.ParentLocalId == 0
                            && root.Position is { } location && Vector3.DistanceSquared(location, target) <= 25)).ToArray();
                    foreach (var candidate in candidates)
                    {
                        var metadata = await owner.Objects.GetPropertiesAsync(candidate.Id, cleanup.Token);
                        if (metadata.OwnerId != owner.Avatar.Id || metadata.CreatorId != properties.CreatorId || metadata.Name != properties.Name)
                        {
                            continue;
                        }
                        await owner.Objects.DeleteAsync(candidate.Id, cleanup.Token);
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-rez-inventory", code = "OnlyNewMatchingWorldCopiesRemoved" }));
                }
            });
        }
    }
}
