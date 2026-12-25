using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public partial class MainViewModel
    {
        /// <summary>Avatar > Take off > Clothes, in the official menu order (menu_viewer.xml "Clothes &gt;").</summary>
        public static readonly IReadOnlyList<int> TakeOffClothingTypes = [4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 16, 15];

        private const int ObjectAssetType = 6;

        /// <summary>
        /// The number of worn wearables of each type that can come off (the Edit.EnableTakeOff check), from the last
        /// composition.
        /// </summary>
        public int CountWornWearables(int type)
        {
            var count = 0;
            var locks = RlvOutfitLocks;
            foreach (var worn in WornWearables)
            {
                if (worn.Type == type && locks?.CanRemoveItem(worn.ItemId) != false)
                {
                    count++;
                }
            }

            return count;
        }

        public bool HasWornClothing()
        {
            var locks = RlvOutfitLocks;
            foreach (var worn in WornWearables)
            {
                if (SecondLifeWearableTypes.IsBodyPart(worn.Type) == false && locks?.CanRemoveItem(worn.ItemId) != false)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether something is attached that may be detached.</summary>
        public bool HasWornAttachments
        {
            get
            {
                var locks = RlvOutfitLocks;
                return Client?.Appearance.Self?.Attachments.Any(attachment => locks?.CanDetachObject(attachment.ObjectId) != false) == true;
            }
        }

        /// <summary>
        /// LLEditTakeOff (llviewermenu.cpp:9574-9597): one clothing type takes off its top layer; <c>all</c> removes every
        /// clothing link in one outfit rewrite (LLAppearanceMgr::removeAllClothesFromAvatar, llappearancemgr.cpp:3161-3181).
        /// </summary>
        public async Task TakeOffClothingAsync(string clothing)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            var itemIds = new List<Guid>();
            var worn = WornWearables;
            if (string.Equals(clothing, "all", StringComparison.Ordinal))
            {
                foreach (var wearable in worn)
                {
                    if (SecondLifeWearableTypes.IsBodyPart(wearable.Type) == false)
                    {
                        itemIds.Add(wearable.ItemId);
                    }
                }

                await KeepLockedAsync(itemIds).ConfigureAwait(true);
            }
            else
            {
                var type = SecondLifeWearableTypes.TypeFromName(clothing);
                var locks = RlvOutfitLocks;
                for (var index = worn.Count - 1; index >= 0; index--)
                {
                    // Body parts are replaced, never taken off (the official menu lists clothing only).
                    if (worn[index].Type == type && SecondLifeWearableTypes.IsBodyPart(type) == false
                        && locks?.CanRemoveItem(worn[index].ItemId) != false)
                    {
                        itemIds.Add(worn[index].ItemId);
                        break;
                    }
                }
            }

            await RemoveOutfitItemsAsync(client, itemIds, clothing).ConfigureAwait(true);
        }

        /// <summary>
        /// Avatar > Take off > Detach All (Self.RemoveAllAttachments → LLAppearanceMgr::removeAllAttachmentsFromAvatar,
        /// llappearancemgr.cpp:3183-3210): every worn object link leaves the outfit in one rewrite, which detaches them.
        /// Upstream walks the attached objects rather than the links, so attachments with no COF link (temporary or
        /// script-attached) are detached directly in one ObjectDetach, as userRemoveMultipleAttachments does.
        /// </summary>
        public async Task DetachAllAttachmentsAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var outfit = await client.Appearance.FetchCurrentOutfitAsync(_sessionLifetime.Token).ConfigureAwait(true);
                var itemIds = new List<Guid>();
                foreach (var link in outfit.Links)
                {
                    if (link.IsFolderLink == false && link.Item?.AssetType == ObjectAssetType)
                    {
                        itemIds.Add(link.TargetId);
                    }
                }

                // Snapshot the unlinked attachment roots before the rewrite starts detaching the linked ones.
                var unlinked = new List<Guid>();
                var selfLocalId = client.Avatar.LocalId;
                if (selfLocalId != 0)
                {
                    foreach (var observed in client.Objects.GetObserved())
                    {
                        if (observed.ParentLocalId == selfLocalId
                            && observed.AttachmentState is > 0
                            && itemIds.Contains(observed.AttachmentItemId) == false)
                        {
                            unlinked.Add(observed.Id);
                        }
                    }
                }

                await KeepLockedAsync(itemIds, unlinked).ConfigureAwait(true);
                await RemoveOutfitItemsAsync(client, itemIds, "attachments").ConfigureAwait(true);
                if (unlinked.Count > 0)
                {
                    await client.Objects.DetachAttachmentsAsync(unlinked, _sessionLifetime.Token).ConfigureAwait(true);
                    DiagnosticsHub.Record("take-off", "Detached unlinked attachments.", new { count = unlinked.Count, objectIds = unlinked });
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("take-off", "Detach all failed.", new { type = exception.GetType().Name, message = exception.Message });
                ReportError(exception);
            }
        }

        /// <summary>
        /// Attachment.PointFilled for every point at once: the points holding at least one worn object that may be detached.
        /// </summary>
        public HashSet<AttachmentPoint> ResolveFilledAttachPoints()
        {
            var filled = new HashSet<AttachmentPoint>();
            if (Client?.Appearance.Self?.Attachments is { } attachments)
            {
                var locks = RlvOutfitLocks;
                foreach (var attachment in attachments)
                {
                    if (locks?.CanDetachObject(attachment.ObjectId) != false)
                    {
                        filled.Add((AttachmentPoint)attachment.AttachmentPoint);
                    }
                }
            }

            return filled;
        }

        /// <summary>
        /// Attachment.DetachFromPoint (llviewermenu.cpp:7731-7753): every object at the point leaves the outfit through
        /// removeItemsFromAvatar; objects without an inventory item id are detached directly.
        /// </summary>
        public async Task DetachFromPointAsync(AttachmentPoint point)
        {
            var client = _session.Client;
            if (client?.Appearance.Self?.Attachments is not { } attachments)
            {
                return;
            }

            var itemIds = new List<Guid>();
            var unlinked = new List<Guid>();
            foreach (var attachment in attachments)
            {
                if ((AttachmentPoint)attachment.AttachmentPoint != point)
                {
                    continue;
                }

                if (client.Objects.TryGetObservedById(attachment.ObjectId, out var snapshot) && snapshot.AttachmentItemId != Guid.Empty)
                {
                    itemIds.Add(snapshot.AttachmentItemId);
                }
                else
                {
                    unlinked.Add(attachment.ObjectId);
                }
            }

            await KeepLockedAsync(itemIds, unlinked).ConfigureAwait(true);
            await RemoveOutfitItemsAsync(client, itemIds, $"point {point}").ConfigureAwait(true);
            if (unlinked.Count > 0)
            {
                try
                {
                    await client.Objects.DetachAttachmentsAsync(unlinked, _sessionLifetime.Token).ConfigureAwait(true);
                    DiagnosticsHub.Record("take-off", "Detached unlinked attachments.", new { point = point.ToString(), count = unlinked.Count, objectIds = unlinked });
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    ReportError(exception);
                }
            }
        }

        private async Task RemoveOutfitItemsAsync(SecondLifeClient client, List<Guid> itemIds, string what)
        {
            if (itemIds.Count == 0)
            {
                DiagnosticsHub.Record("take-off", "Nothing to take off.", new { what });
                return;
            }

            try
            {
                var result = await client.Appearance.RemoveItemsAsync(itemIds, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("take-off", "Took off outfit items.", new
                {
                    what,
                    count = itemIds.Count,
                    itemIds,
                    outfitVersion = result.CurrentOutfit.Folder.Version,
                    bake = result.BakeStage?.ToString(),
                });
                await RecomposeSelfFromOutfitAsync().ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("take-off", "Take off failed.", new { what, type = exception.GetType().Name, message = exception.Message });
                ReportError(exception);
            }
        }
    }
}
