using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private async Task<IReadOnlyList<OutfitPacket>> PrepareOutfitRuntimeChangesAsync(IReadOnlyList<OutfitEntry> current, IReadOnlyList<OutfitEntry> desired, CancellationToken token)
        {
            var login = _login!;
            var before = current.Where(IsRuntimeEntry).DistinctBy(entry => entry.TargetId).ToDictionary(entry => entry.TargetId);
            var after = desired.Where(IsRuntimeEntry).ToDictionary(entry => entry.TargetId);
            var removed = before.Values.Where(entry => after.ContainsKey(entry.TargetId) == false).ToArray();
            var added = after.Values.Where(entry => before.ContainsKey(entry.TargetId) == false).ToArray();
            if (removed.Length + added.Length > 64)
            {
                throw new InvalidOperationException("The outfit would change too many attachments or gestures at once.");
            }

            var changes = new List<OutfitPacket>();
            var removedGestures = new List<Guid>();
            foreach (var entry in removed)
            {
                if (entry.AssetType == InventoryAis.Gesture)
                {
                    removedGestures.Add(entry.TargetId);
                    continue;
                }

                changes.Add(new OutfitPacket(MessageId.DetachAttachmentIntoInv, SimMessages.DetachInventoryAttachment(login.Agent, entry.TargetId), entry.TargetId));
            }

            var addedGestures = new List<(Guid Item, Guid? Asset)>();
            var addedAttachments = new List<InventoryAttachment>();
            foreach (var entry in added)
            {
                var map = await FetchOutfitItemMapAsync(entry.TargetId, token).ConfigureAwait(false);
                if (InventoryAis.ReadItem(map).AssetType != entry.AssetType || InventoryAis.Field(map, "linked_id") is not null)
                {
                    throw InventoryAis.Invalid();
                }
                if (entry.AssetType == InventoryAis.Gesture)
                {
                    addedGestures.Add((entry.TargetId, InventoryAis.Id(map, "asset_id")));
                    continue;
                }

                var item = InventoryAis.ReadItem(map);
                var permissions = InventoryAis.Map(InventoryAis.Field(map, "permissions"));
                addedAttachments.Add(new InventoryAttachment(
                    item.Id,
                    InventoryAis.Id(permissions, "owner_id"),
                    item.Flags ?? throw InventoryAis.Invalid(),
                    ReadAttachmentMask(permissions, "group_mask"),
                    ReadAttachmentMask(permissions, "everyone_mask"),
                    ReadAttachmentMask(permissions, "next_owner_mask"),
                    item.Name,
                    item.Description));
            }

            foreach (var body in SimMessages.GestureStateBatches(login.Agent, login.Session, removedGestures.Select(item => (item, (Guid?)null)).ToArray()))
            {
                changes.Add(new OutfitPacket(MessageId.DeactivateGestures, body));
            }

            foreach (var body in SimMessages.GestureStateBatches(login.Agent, login.Session, addedGestures))
            {
                changes.Add(new OutfitPacket(MessageId.ActivateGestures, body));
            }

            // LLAttachmentsMgr::requestAttachments sends at most five attachments per idle request because larger
            // batches fail server-side; each batch is its own compound message (llattachmentsmgr.cpp:143-235). The bodies
            // are built at send time so items that are already attached are left alone.
            const int MaximumAttachmentsPerRequest = 5;
            foreach (var batch in addedAttachments.Chunk(MaximumAttachmentsPerRequest))
            {
                changes.Add(new OutfitPacket(MessageId.RezMultipleAttachmentsFromInv, [], AttachBatch: batch));
            }

            return changes;
        }

        private static bool IsRuntimeEntry(OutfitEntry entry)
        {
            return entry.AssetType is InventoryAis.Object or InventoryAis.Gesture;
        }

        private static int ReadAttachmentMask(Protocol.LlsdXml.Map permissions, string key)
        {
            return unchecked((int)(InventoryAis.Bits(permissions, key) ?? throw InventoryAis.Invalid()));
        }

        private Task QueueOutfitPacketAsync(OutfitPacket packet, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (WriteInbox(new OutfitRuntimeCommand(packet, token, queued)) == false)
            {
                throw new InvalidOperationException("The session closed before the outfit command could be sent.");
            }

            return queued.Task.WaitAsync(token);
        }

        private void HandleOutfitRuntimeCommand(OutfitRuntimeCommand command)
        {
            if (command.Token.IsCancellationRequested)
            {
                command.Queued.TrySetCanceled(command.Token);
                return;
            }
            if (_ready == false || _closing)
            {
                command.Queued.TrySetException(new InvalidOperationException("An active region is required to send an outfit command."));
                return;
            }

            var packet = command.Packet;
            if (packet.AttachBatch is { } batch && _login is { } attachLogin)
            {
                // LLAgentWearables::findAttachmentsAddRemoveInfo (llagentwearables.cpp:1299-1360): an item already worn
                // and still requested is left alone, so a COF rewrite that re-links a worn object never re-rezzes it.
                var pending = new List<InventoryAttachment>(batch.Count);
                foreach (var attachment in batch)
                {
                    if (FindAttachedLocalId(attachment.ItemId) is null)
                    {
                        pending.Add(attachment);
                        NoteAttachmentRequested(attachment.ItemId);
                    }
                }

                if (ClientTraceSwitches.Packets)
                {
                    Console.Error.WriteLine($"[outfit] attach batch {batch.Count}, sending {pending.Count}");
                }

                if (pending.Count != 0)
                {
                    foreach (var body in SimMessages.AttachInventoryObjects(attachLogin.Agent, attachLogin.Session, Guid.NewGuid(), pending))
                    {
                        _circuit.Send(MessageId.RezMultipleAttachmentsFromInv, body, true, true, Now);
                    }
                }

                command.Queued.TrySetResult();
                return;
            }

            if (packet.DetachItem is { } item && _login is { } login)
            {
                if (FindAttachedLocalId(item) is { } localId)
                {
                    packet = new OutfitPacket(MessageId.ObjectDetach, SimMessages.DetachObject(login.Agent, login.Session, localId));
                }
                else
                {
                    NoteAttachmentUnwanted(item);
                }
            }

            if (ClientTraceSwitches.Packets)
            {
                Console.Error.WriteLine($"[outfit] send {packet.Kind} item={packet.DetachItem}");
            }

            var zeroCoded = packet.Kind is MessageId.RezMultipleAttachmentsFromInv or MessageId.CopyInventoryItem or MessageId.MoveInventoryItem;
            _circuit.Send(packet.Kind, packet.Body, true, zeroCoded, Now);
            command.Queued.TrySetResult();
        }

        private sealed record OutfitPacket(MessageId Kind, byte[] Body, Guid? DetachItem = null, IReadOnlyList<InventoryAttachment>? AttachBatch = null);
        private sealed record OutfitRuntimeCommand(OutfitPacket Packet, CancellationToken Token, TaskCompletionSource Queued) : Input;
    }
}
