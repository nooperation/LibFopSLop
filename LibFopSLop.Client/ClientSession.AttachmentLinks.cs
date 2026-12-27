namespace LibFopSLop.Client
{
    /// <summary>
    /// The Current Outfit Folder changed: by an edit, or because it followed an object that arrived on the avatar or left it,
    /// some seconds after the request (or without one). Carries the folder as it now stands.
    /// </summary>
    public sealed record CurrentOutfitChangedEvent(InventoryContents CurrentOutfit) : ClientEvent;

    internal sealed partial class ClientSession
    {
        /// <summary>COF_LINK_BATCH_TIME-like wait for a requested attachment to arrive or leave before the link is touched.</summary>
        private static readonly TimeSpan AttachmentLinkWait = TimeSpan.FromSeconds(30);

        private static readonly TimeSpan AttachmentLinkPoll = TimeSpan.FromMilliseconds(500);

        /// <summary>
        /// How long a removed attachment must stay gone, with the avatar in the same region, before it counts as
        /// detached. A teleport or crossing drops the old region's objects, which is not a detach.
        /// </summary>
        private static readonly TimeSpan AttachmentRemovalConfirm = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Any removal of an own attachment unlinks it, not only this client's detach requests: a script's
        /// llDetachFromAvatar, a drop, or an object knocked off by a replace (LLVOAvatarSelf::detachObject calls
        /// LLAppearanceMgr::unregisterAttachment, llvoavatarself.cpp:1272). Otherwise the link wears it again at the next
        /// login.
        /// </summary>
        private void OnOwnAttachmentRemoved(WorldObjectSnapshot removed)
        {
            var itemId = removed.AttachmentItemId;
            if (CurrentLocation is not { } location || location.RegionHandle != removed.RegionHandle)
            {
                return;
            }

            var avatarLocalId = removed.ParentLocalId;
            var token = _stopToken;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(AttachmentRemovalConfirm, token).ConfigureAwait(false);
                    if (CurrentLocation?.RegionHandle != removed.RegionHandle
                        || SelfAvatarLocalId != avatarLocalId
                        || IsOwnAttachmentWorn(itemId) == true)
                    {
                        return;
                    }

                    UnlinkAttachmentWhenDetached(itemId);
                }
                catch (OperationCanceledException)
                {
                }
            }, token);
        }

        /// <summary>
        /// The simulator does not link an object worn from inventory into the Current Outfit Folder; the viewer does, once
        /// the attachment has arrived (llattachmentsmgr.cpp:231 LLAttachmentsMgr::linkRecentlyArrivedAttachments). Without
        /// the link the object is not worn again at the next login and an outfit edit cannot take it off.
        /// </summary>
        private void LinkAttachmentWhenWorn(Guid itemId)
        {
            var token = _stopToken;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (await WaitForOwnAttachmentAsync(itemId, true, token).ConfigureAwait(false) == false)
                    {
                        return;
                    }

                    var item = await FetchInventoryItemAsync(itemId, token).ConfigureAwait(false);
                    var addition = OutfitEntry.FromItem(item, item.Name, item.Description);
                    // Decided inside the edit, which runs after any unlink still in progress: an object that has left
                    // again is not linked (that would wear it again), and an existing link is kept
                    var result = await EditOutfitWithRetryAsync((_, current, _) => Task.FromResult(
                        IsOwnAttachmentWorn(itemId) == false || current.Any(entry => entry.TargetId == itemId && entry.IsFolder == false)
                            ? current
                            : OutfitComposition.Normalize(current.Append(addition))), token).ConfigureAwait(false);
                    if (result.LinksChanged == false)
                    {
                        // The object itself came or went, which a changed link has told already
                        _events.TryWrite(new CurrentOutfitChangedEvent(result.CurrentOutfit));
                    }
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // Best effort, like the viewer's batch: a failed link leaves the object worn but unlinked
                }
            }, token);
        }

        /// <summary>
        /// Removes a detached object's Current Outfit Folder link once it has left the avatar
        /// (llappearancemgr.cpp:4502 LLAppearanceMgr::unregisterAttachment).
        /// </summary>
        private void UnlinkAttachmentWhenDetached(Guid itemId)
        {
            var token = _stopToken;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (await WaitForOwnAttachmentAsync(itemId, false, token).ConfigureAwait(false) == false)
                    {
                        return;
                    }

                    var outfit = await FetchCurrentOutfitAsync(token).ConfigureAwait(false);
                    if (outfit.Links.Any(link => link.TargetId == itemId) == false)
                    {
                        _events.TryWrite(new CurrentOutfitChangedEvent(outfit));
                        return;
                    }

                    // Checked again inside the edit: removing the link of an object worn again would take it off
                    var result = await EditOutfitWithRetryAsync((_, current, _) => Task.FromResult(
                        IsOwnAttachmentWorn(itemId) == true ? current : OutfitComposition.RemoveItems(current, [itemId])), token).ConfigureAwait(false);
                    if (result.LinksChanged == false)
                    {
                        // The object itself came or went, which a changed link has told already
                        _events.TryWrite(new CurrentOutfitChangedEvent(result.CurrentOutfit));
                    }
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                }
            }, token);
        }

        /// <summary>An outfit edit retried twice when the folder changed under it (another edit, or the server).</summary>
        private async Task<OutfitChangeResult> EditOutfitWithRetryAsync(
            Func<InventoryContents, IReadOnlyList<OutfitEntry>, CancellationToken, Task<IReadOnlyList<OutfitEntry>>> compose,
            CancellationToken token)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await EditOutfitAsync(compose, token, origin: OutfitEditOrigin.Region).ConfigureAwait(false);
                }
                catch (InvalidOperationException) when (attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt), token).ConfigureAwait(false);
                }
            }
        }

        private async Task<bool> WaitForOwnAttachmentAsync(Guid itemId, bool worn, CancellationToken token)
        {
            var deadline = TrueTime.UtcNow.UtcDateTime + AttachmentLinkWait;
            while (TrueTime.UtcNow.UtcDateTime < deadline)
            {
                if (IsOwnAttachmentWorn(itemId) == worn)
                {
                    return true;
                }

                await Task.Delay(AttachmentLinkPoll, token).ConfigureAwait(false);
            }

            return false;
        }

        private IReadOnlyList<Guid> GetOwnAttachmentItemsAt(byte point)
        {
            if (CurrentLocation is not { } location || SelfAvatarLocalId == 0)
            {
                return [];
            }

            return Objects.GetChildrenOf(location.RegionHandle, SelfAvatarLocalId)
                .Where(child => child.AttachmentItemId != Guid.Empty && child.AttachmentState is { } state
                    && AttachmentStateCodec.IsAttachment(state) && AttachmentStateCodec.DecodePoint(state) == point)
                .Select(child => child.AttachmentItemId)
                .ToList();
        }

        /// <summary>The attached objects in the scene, then what only the appearance message names so far.</summary>
        internal IReadOnlyList<WornAttachment> GetOwnAttachments()
        {
            var worn = new List<WornAttachment>();
            var seen = new HashSet<Guid>();
            if (CurrentLocation is { } location && SelfAvatarLocalId != 0)
            {
                foreach (var child in Objects.GetChildrenOf(location.RegionHandle, SelfAvatarLocalId))
                {
                    if (child.AttachmentState is { } state && AttachmentStateCodec.IsAttachment(state) && seen.Add(child.Id))
                    {
                        worn.Add(new WornAttachment(child.Id, child.AttachmentItemId, AttachmentStateCodec.Decode(state)));
                    }
                }
            }

            foreach (var attachment in SelfAppearanceSnapshot?.Attachments ?? [])
            {
                if (seen.Add(attachment.ObjectId) == false)
                {
                    continue;
                }

                var itemId = Objects.TryGetObserved(attachment.ObjectId, out var observed) ? observed.AttachmentItemId : Guid.Empty;
                worn.Add(new WornAttachment(attachment.ObjectId, itemId, (AttachmentPoint)attachment.AttachmentPoint));
            }

            return worn;
        }

        /// <summary>Whether an object from this inventory item is attached to the agent, read from the object store.</summary>
        internal bool IsOwnAttachmentWorn(Guid itemId)
        {
            if (CurrentLocation is not { } location || SelfAvatarLocalId == 0)
            {
                return false;
            }

            return Objects.GetChildrenOf(location.RegionHandle, SelfAvatarLocalId)
                .Any(child => child.AttachmentItemId == itemId && child.AttachmentState is { } state && AttachmentStateCodec.IsAttachment(state));
        }
    }
}
