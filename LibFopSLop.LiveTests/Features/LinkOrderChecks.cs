using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Compares the link numbers a script sees (llGetLinkKey, shown as hover text) with what a viewer can go by: the
    /// local ids of the parts and the order their updates come in. Once for prims just linked, once for a copy of the
    /// linkset from the inventory. Run it where rezzing and scripts are allowed (Sandbox Island).
    /// </summary>
    internal static class LinkOrderChecks
    {
        private const string Source = """
            show()
            {
                string text = "keys";
                integer link;
                for (link = 1; link <= llGetNumberOfPrims(); link++)
                {
                    text += " " + llGetSubString(llGetLinkKey(link), 0, 5);
                }
                llSetText(text, <1.0, 1.0, 1.0>, 1.0);
            }
            default
            {
                state_entry()
                {
                    llSetTimerEvent(3.0);
                    show();
                }
                on_rez(integer start)
                {
                    llResetScript();
                }
                changed(integer change)
                {
                    show();
                }
                timer()
                {
                    show();
                }
            }
            """;

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var location = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var roots = new List<Guid>();
            InventoryItem? taken = null;
            try
            {
                var prims = new List<Guid>();
                for (var index = 0; index < 9; index++)
                {
                    var position = location.Position + new Vector3(2 + index / 5, index % 5 - 2, 0);
                    var cube = await owner.Objects.CreateAsync(new ObjectCreation(position - new Vector3(0, 0, 10))
                    {
                        Placement = ObjectPlacement.Raycast,
                        RayStart = position + new Vector3(0, 0, 2),
                    }, token);
                    roots.Add(cube.Id);
                    prims.Add(cube.Id);
                }

                var script = await ObjectScriptChecks.RunAsync(owner, prims[0], token);
                await owner.Objects.UploadScriptAsync(prims[0], script.Details.Item.Id, Source, running: true, token);

                using (var changes = observer.Subscribe<ObjectChangedEvent>())
                {
                    // Not the order they were made in
                    Guid[] children = [prims[2], prims[4], prims[1], prims[3]];
                    await owner.Objects.LinkAsync(prims[0], children, token);
                    roots.RemoveAll(children.Contains);
                    await ReportAsync("linked", owner, observer, changes, prims[0], children, token);
                }

                using (var changes = observer.Subscribe<ObjectChangedEvent>())
                {
                    // One more prim and a linkset of three join the five
                    await owner.Objects.LinkAsync(prims[5], [prims[7], prims[6]], token);
                    roots.RemoveAll(id => id == prims[6] || id == prims[7]);
                    Guid[] children = [prims[8], prims[5]];
                    Console.WriteLine($"joining {Short(prims[8])} and {Short(prims[5])} with {Short(prims[7])} {Short(prims[6])}");
                    await owner.Objects.LinkAsync(prims[0], children, token);
                    roots.RemoveAll(children.Contains);
                    await ReportAsync("joined", owner, observer, changes, prims[0], children, token);
                }

                using (var changes = observer.Subscribe<ObjectChangedEvent>())
                {
                    // The third part leaves, then the root: the second part is the root after that
                    var parts = owner.Objects.SortByLink(prims[0], owner.Objects.GetObserved()
                        .Where(part => part.ParentLocalId == owner.Objects.FindObserved(prims[0])!.LocalId)
                        .OrderBy(static part => part.LocalId).Select(static part => part.Id).ToArray());
                    await owner.Objects.UnlinkAsync([parts[1]], token);
                    roots.Add(parts[1]);
                    await ReportAsync("unlinked", owner, observer, changes, prims[0], null, token);
                }

                using (var changes = observer.Subscribe<ObjectChangedEvent>())
                {
                    // The script goes with the root, so the next part needs one of its own to tell the order
                    var parts = owner.Objects.SortByLink(prims[0], owner.Objects.GetObserved()
                        .Where(part => part.ParentLocalId == owner.Objects.FindObserved(prims[0])!.LocalId)
                        .OrderBy(static part => part.LocalId).Select(static part => part.Id).ToArray());
                    await owner.Objects.UnlinkAsync([prims[0]], token);
                    roots.Add(parts[0]);
                    var next = await ObjectScriptChecks.RunAsync(owner, parts[0], token);
                    await owner.Objects.UploadScriptAsync(parts[0], next.Details.Item.Id, Source, running: true, token);
                    await ReportAsync("root unlinked", owner, observer, changes, parts[0], null, token);
                    // Back together, for what follows
                    await owner.Objects.LinkAsync(prims[0], [parts[0]], token);
                    roots.Remove(parts[0]);
                }

                using (var changes = observer.Subscribe<ObjectChangedEvent>())
                {
                    var copy = await owner.Objects.DuplicateAsync(prims[0], new Vector3(0, 0, 3), cancellationToken: token);
                    roots.Add(copy.Id);
                    await ReportAsync("duplicated", owner, observer, changes, copy.Id, null, token);
                }

                var folder = owner.Inventory.GetSkeleton()?.Folders.FirstOrDefault(static candidate => candidate.PreferredType == 6)
                    ?? throw new LiveCheckException("ObjectsFolderMissing");
                taken = await owner.Objects.TakeCopyAsync(prims[0], folder.Id, token);
                using (var changes = observer.Subscribe<ObjectChangedEvent>())
                {
                    var target = location.Position + new Vector3(-3, 0, 0);
                    var copy = await owner.Objects.RezInventoryAsync(taken.Id, new InventoryObjectPlacement(target - new Vector3(0, 0, 10))
                    {
                        Placement = ObjectPlacement.Raycast,
                        RayStart = target + new Vector3(0, 0, 2),
                    }, token);
                    roots.Add(copy.Id);
                    await ReportAsync("rezzed", owner, observer, changes, copy.Id, null, token);
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                foreach (var id in roots)
                {
                    await owner.Objects.DeleteAsync(id, cleanup.Token);
                }

                if (taken is not null)
                {
                    await owner.Inventory.TrashItemAsync(taken.Id, cleanup.Token);
                    await owner.Inventory.DeleteTrashedItemAsync(taken.Id, cleanup.Token);
                }
            }
        }

        private static async Task ReportAsync(string phase, SecondLifeClient owner, SecondLifeClient observer, EventSubscription<ObjectChangedEvent> changes,
            Guid rootId, Guid[]? requested, CancellationToken token)
        {
            var arrived = new List<Guid>();
            string[] keys = [];
            uint rootLocalId = 0;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await foreach (var change in changes.ReadAllAsync(deadline.Token))
                {
                    var snapshot = change.Object;
                    if (snapshot.Id == rootId)
                    {
                        rootLocalId = snapshot.LocalId;
                        if (snapshot.Text?.StartsWith("keys ", StringComparison.Ordinal) == true)
                        {
                            keys = snapshot.Text[5..].Split(' ');
                        }
                    }
                    else if (snapshot.ParentLocalId != 0 && arrived.Contains(snapshot.Id) == false)
                    {
                        arrived.Add(snapshot.Id);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
            }

            var parts = observer.Objects.GetObserved().Where(part => part.ParentLocalId == rootLocalId && rootLocalId != 0).ToArray();
            var mine = parts.Select(static part => part.Id).ToHashSet();
            var here = owner.Objects.GetObserved().Where(part => part.ParentLocalId == rootLocalId).OrderBy(static part => part.LocalId).Select(static part => part.Id).ToArray();
            var library = owner.Objects.SortByLink(rootId, here).Select(Short).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "link-order",
                phase,
                library,
                script = keys.Skip(1).ToArray(),
                requested = requested?.Select(Short).ToArray(),
                byLocalId = parts.OrderBy(static part => part.LocalId).Select(static part => Short(part.Id)).ToArray(),
                byArrival = arrived.Where(mine.Contains).Select(Short).ToArray(),
                inTable = parts.Select(static part => Short(part.Id)).ToArray(),
            }));
            if (keys.Length < 2 || library.SequenceEqual(keys.Skip(1)) == false)
            {
                throw new LiveCheckException("LinkOrderMismatch");
            }
        }

        private static string Short(Guid id)
        {
            return id.ToString("D")[..6];
        }
    }
}
