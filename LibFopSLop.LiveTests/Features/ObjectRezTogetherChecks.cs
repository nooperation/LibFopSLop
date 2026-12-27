using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Two objects copied into one item ("Take copy as combined item") and rezzed again: both have to come, arranged and
    /// turned as they were.
    /// </summary>
    internal static class ObjectRezTogetherChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, Guid originalId, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("InventorySkeletonMissing");
            var objects = skeleton.Folders.First(folder => folder.PreferredType == 6 && folder.ParentId == skeleton.RootId).Id;
            var first = await owner.Objects.GetStateAsync(originalId, token);
            var place = first.Position ?? throw new LiveCheckException("SourceObjectPositionMissing");
            var made = new List<Guid>();
            var before = (await owner.Inventory.FetchFolderAsync(objects, InventorySource.Personal, token)).Items.Select(item => item.Id).ToHashSet();
            try
            {
                var target = place + new Vector3(2, 1, 0);
                var second = await owner.Objects.CreateAsync(new ObjectCreation(target - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = target + new Vector3(0, 0, 2),
                }, token);
                made.Add(second.Id);
                var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
                await owner.Objects.SetTransformAsync(second.Id, new ObjectTransform(Rotation: turned), token);
                await owner.Objects.SetTransformAsync(originalId, new ObjectTransform(Rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.8f)), token);
                await Task.Delay(1500, token);
                Guid[] roots = [originalId, second.Id];
                Write("Original", roots.Select(id => owner.Objects.FindObserved(id)!), place);

                await owner.Objects.DeRezAsync(roots, ObjectDeRezDestination.AcquireToAgentInventory, cancellationToken: token);
                InventoryItem? item = null;
                for (var attempt = 0; attempt < 12 && item is null; attempt++)
                {
                    await Task.Delay(1500, token);
                    item = (await owner.Inventory.FetchFolderAsync(objects, InventorySource.Personal, token)).Items.FirstOrDefault(found => before.Contains(found.Id) == false);
                }

                if (item is null)
                {
                    throw new LiveCheckException("CombinedItemMissing");
                }

                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-rez-together", code = "Item", combined = (item.Flags & 0x200000) != 0, item.Name }));
                var arrangement = Between(owner, roots);
                foreach (var (label, placement) in new (string, InventoryObjectPlacement)[]
                {
                    ("AtRay", new(place + new Vector3(0, 4, -10)) { Placement = ObjectPlacement.Raycast, RayStart = place + new Vector3(0, 4, 3) }),
                    ("OnGround", new(place + new Vector3(0, -4, -0.25f)) { RayStart = place + new Vector3(3, -7, 3) }),
                })
                {
                    var rezzed = await owner.Objects.RezInventoryObjectsAsync(item.Id, placement, token);
                    made.AddRange(rezzed.Select(root => root.Id));
                    await Task.Delay(1500, token);
                    Write(label, rezzed.Select(root => owner.Objects.FindObserved(root.Id) ?? root), place);
                    if (rezzed.Count != 2)
                    {
                        throw new LiveCheckException("CombinedItemIncomplete");
                    }

                    // They come in any order
                    var between = Between(owner, [.. rezzed.Select(root => root.Id)]);
                    if (Math.Min(Vector3.Distance(between, arrangement), Vector3.Distance(-between, arrangement)) > 0.05f)
                    {
                        throw new LiveCheckException("CombinedItemArrangedDifferently");
                    }
                }

                // Nothing is there to put it on, and the region says so at once
                var asked = DateTimeOffset.UtcNow;
                var refusal = "none";
                try
                {
                    made.AddRange((await owner.Objects.RezInventoryObjectsAsync(item.Id, new InventoryObjectPlacement(place + new Vector3(-4, 0, 3)), token)).Select(root => root.Id));
                }
                catch (ObjectException error)
                {
                    refusal = error.Code;
                }

                var seconds = Math.Round((DateTimeOffset.UtcNow - asked).TotalSeconds, 1);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-rez-together", code = "InTheAir", refusal, seconds }));
                if (refusal != "ObjectRezRefused")
                {
                    throw new LiveCheckException("RefusalNotNoticed");
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                foreach (var id in made.Where(id => owner.Objects.FindObserved(id) is not null))
                {
                    await owner.Objects.DeleteAsync(id, cleanup.Token);
                }

                foreach (var item in (await owner.Inventory.FetchFolderAsync(objects, InventorySource.Personal, cleanup.Token)).Items.Where(item => before.Contains(item.Id) == false))
                {
                    await owner.Inventory.TrashItemAsync(item.Id, cleanup.Token);
                }
            }
        }

        private static Vector3 Between(SecondLifeClient owner, Guid[] roots)
        {
            return (owner.Objects.FindObserved(roots[1])?.Position ?? default) - (owner.Objects.FindObserved(roots[0])?.Position ?? default);
        }

        private static void Write(string step, IEnumerable<WorldObjectSnapshot> roots, Vector3 spot)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-rez-together",
                code = step,
                spot = spot.ToString("0.00"),
                roots = roots.Select(root => $"{root.Kind} at {(root.Position ?? default) - spot:0.00} turned {root.Rotation:0.00}").ToArray(),
            }));
        }
    }
}
