using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Take, Take copy and Delete. As in the official viewer a copy is never asked about, and the others only when there is
    /// something to point out (handle_take, llviewermenu.cpp:5376; LLSelectMgr::selectDelete, llselectmgr.cpp:4155). Deleting
    /// several objects always asks: there it does not. What is said afterwards is what came into the inventory.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan s_objectArrivalWait = TimeSpan.FromSeconds(15);

        private readonly ObjectArrivalWatch _objectArrivals = new();

        public Task TakeObjectAsync(Guid objectId, string displayName)
        {
            // What is worn cannot be taken; taking it off brings it into the inventory
            return _session.Client?.Objects.FindObserved(objectId) is { } found && _session.Client.Appearance.GetWornAttachments().Any(worn => worn.ObjectId == found.Id)
                ? DetachAttachmentAsync(objectId, displayName)
                : RemoveObjectsAsync([objectId], ObjectDeRezDestination.TakeIntoAgentInventory, separate: false, displayName);
        }

        public Task TakeObjectCopyAsync(Guid objectId, string displayName)
        {
            return RemoveObjectsAsync([objectId], ObjectDeRezDestination.AcquireToAgentInventory, separate: false, displayName);
        }

        /// <summary>
        /// Several objects: together they become a single item, <paramref name="separate"/> gives one for each
        /// (derez_objects_separate, llviewermenu.cpp:5220-5236).
        /// </summary>
        public Task TakeObjectsAsync(IReadOnlyList<Guid> objectIds, bool copy, bool separate)
        {
            return RemoveObjectsAsync(objectIds, copy ? ObjectDeRezDestination.AcquireToAgentInventory : ObjectDeRezDestination.TakeIntoAgentInventory, separate);
        }

        public Task DeleteObjectAsync(Guid objectId, string displayName) => RemoveObjectsAsync([objectId], ObjectDeRezDestination.Trash, separate: false, displayName);

        public Task DeleteObjectsAsync(IReadOnlyList<Guid> objectIds) => RemoveObjectsAsync(objectIds, ObjectDeRezDestination.Trash, separate: false);

        private async Task RemoveObjectsAsync(IReadOnlyList<Guid> objectIds, ObjectDeRezDestination destination, bool separate, string? displayName = null)
        {
            var ids = objectIds.Where(static id => id != Guid.Empty).Distinct().ToArray();
            if (_session.Client is not { } client || ids.Length == 0)
            {
                return;
            }

            var what = ids.Length == 1 ? NameOrThis(displayName ?? string.Empty) : $"{ids.Length} objects";
            if (DescribeRemovalQuestion(RootFlagsOf(client, ids), destination, what) is { } question
                && (ConfirmAsync is null || await ConfirmAsync(question.Title, question.Text).ConfigureAwait(true) == false))
            {
                return;
            }

            // Only names that are really known may tell the items apart
            var roots = ids.Select(id => client.Objects.FindObserved(id)).ToArray();
            var names = roots.Select(static root => root?.Properties?.Name).ToArray();
            string[] known = names.Any(string.IsNullOrEmpty) ? [] : [.. names.Select(static name => name!).Distinct()];
            var order = _objectArrivals.Expect(known, separate ? ids.Length : 1, destination == ObjectDeRezDestination.Trash);
            Exception? refused = null;
            var ordered = 0;
            foreach (var batch in separate ? ids.Select(static id => new[] { id }) : [ids])
            {
                try
                {
                    EmitDeRezEffects(batch, destination);
                    await client.Objects.DeRezAsync(batch, destination, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                    ordered += batch.Length;
                }
                catch (Exception exception)
                {
                    refused ??= exception;
                }
            }

            if (refused is not null)
            {
                ReportError(refused);
            }

            if (ordered > 0)
            {
                await ReportMissingObjectsAsync(client, order, ids, destination, what).ConfigureAwait(true);
                if (destination != ObjectDeRezDestination.AcquireToAgentInventory)
                {
                    RememberRemoved(order, roots, what, separate, wasTaken: destination == ObjectDeRezDestination.TakeIntoAgentInventory);
                }
            }

            _objectArrivals.Forget(order);
        }

        /// <summary>What to ask before the order goes out, or null when nothing speaks against it.</summary>
        internal static (string Title, string Text)? DescribeRemovalQuestion(IReadOnlyCollection<ObjectFlags?> roots, ObjectDeRezDestination destination, string what)
        {
            if (destination == ObjectDeRezDestination.AcquireToAgentInventory)
            {
                return null;
            }

            var deleting = destination == ObjectDeRezDestination.Trash;
            var warning = deleting ? ObjectRemovalWarning.ForDeleting(roots) : ObjectRemovalWarning.ForTaking(roots);
            if (warning.Length == 0 && roots.Contains(null) == false && (deleting == false || roots.Count == 1))
            {
                return null;
            }

            var them = roots.Count == 1 ? "it" : "them";
            return deleting
                ? ($"Delete {what}?", ObjectRemovalWarning.Above(warning, $"Deleting moves {them} to your Trash."))
                : ($"Take {what}?", ObjectRemovalWarning.Above(warning, $"Taking moves {them} from the region into your inventory."));
        }

        /// <summary>The items tell of themselves as they come; this tells of what did not come.</summary>
        private async Task ReportMissingObjectsAsync(SecondLifeClient client, ObjectArrivalWatch.Order order, Guid[] ids, ObjectDeRezDestination destination, string what)
        {
            var until = TrueTime.UtcNow + s_objectArrivalWait;
            try
            {
                while (order.Missing > 0 && TrueTime.UtcNow < until)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), _sessionLifetime.Token).ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            var left = ids.Count(id => client.Objects.FindObserved(id) is not null);
            DiagnosticsHub.Record("object-removal", "Objects taken, copied or deleted.", new { ids, destination = destination.ToString(), order.Items, order.Missing, left });
            if (order.Missing > 0 && DescribeMissing(destination, what, order.Items, order.Missing, left) is { } text)
            {
                AddSystemMessage(text, ChatMessageKind.Notice);
            }
        }

        /// <param name="left">How many of the objects still stand in the region.</param>
        internal static string? DescribeMissing(ObjectDeRezDestination destination, string what, int items, int missing, int left)
        {
            var some = missing < items ? $"{missing} of {items} items" : null;
            return destination switch
            {
                ObjectDeRezDestination.AcquireToAgentInventory => $"No copy of {what} has come into your inventory{(some is null ? string.Empty : $" for {some}")}. You may not be allowed to copy it.",
                _ when left > 0 => $"The region has not {(destination == ObjectDeRezDestination.Trash ? "deleted" : "given you")} {what}. You may not be allowed to do that here.",

                // Gone is what was wanted; where it went shows later in the Trash
                ObjectDeRezDestination.Trash => null,
                _ => $"{Capitalize(what)} left the region, but {some ?? "nothing"} {(some is null ? "has come" : "did not come")} into your inventory yet. Look there again in a while.",
            };
        }

        private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

        private void NoteObjectArrival(InventoryItemNotifiedEvent item)
        {
            var folders = _session.Client?.Inventory.GetSkeleton()?.Folders;
            var folder = folders?.FirstOrDefault(candidate => candidate.Id == item.FolderId);
            if (_objectArrivals.Arrive(item, folder?.PreferredType == TrashFolderType) is null)
            {
                return;
            }

            var shown = string.IsNullOrWhiteSpace(item.Name) ? "Object" : item.Name.Trim();
            AddSystemMessage($"secondlife:///app/inventory/{item.ItemId:D}/select?name={Uri.EscapeDataString(shown)} is in the folder {folder?.Name ?? "Inventory"}.", ChatMessageKind.Notice);
        }
    }
}
