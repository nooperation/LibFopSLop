using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private async Task<IReadOnlyList<OutfitPacket>> PrepareOutfitRuntimeChangesAsync(
            IReadOnlyList<OutfitEntry> current,
            IReadOnlyList<OutfitEntry> desired,
            CancellationToken token)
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
            foreach (var entry in removed)
            {
                var change = entry.AssetType switch
                {
                    InventoryAis.Gesture => new OutfitPacket(MessageId.DeactivateGestures, SimMessages.GestureState(login.Agent, login.Session, entry.TargetId, null)),
                    _ => new OutfitPacket(MessageId.DetachAttachmentIntoInv, SimMessages.DetachInventoryAttachment(login.Agent, entry.TargetId), entry.TargetId),
                };
                changes.Add(change);
            }

            foreach (var entry in added)
            {
                var map = await FetchOutfitItemMapAsync(entry.TargetId, token).ConfigureAwait(false);
                if (InventoryAis.ReadItem(map).AssetType != entry.AssetType || InventoryAis.Field(map, "linked_id") is not null)
                {
                    throw InventoryAis.Invalid();
                }
                if (entry.AssetType == InventoryAis.Gesture)
                {
                    var asset = InventoryAis.Id(map, "asset_id");
                    changes.Add(new OutfitPacket(MessageId.ActivateGestures, SimMessages.GestureState(login.Agent, login.Session, entry.TargetId, asset)));
                    continue;
                }

                var item = InventoryAis.ReadItem(map);
                var permissions = InventoryAis.Map(InventoryAis.Field(map, "permissions"));
                var attachment = new InventoryAttachment(item.Id, InventoryAis.Id(permissions, "owner_id"),
                    item.Flags ?? throw InventoryAis.Invalid(), ReadAttachmentMask(permissions, "group_mask"), ReadAttachmentMask(permissions, "everyone_mask"),
                    ReadAttachmentMask(permissions, "next_owner_mask"), item.Name, item.Description);
                changes.Add(new OutfitPacket(MessageId.RezMultipleAttachmentsFromInv, SimMessages.AttachInventoryObject(login.Agent, login.Session, Guid.NewGuid(), attachment)));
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
            if (_inbox.Writer.TryWrite(new OutfitRuntimeCommand(packet, token, queued)) == false)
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
            if (packet.DetachItem is { } item && FindAttachedLocalId(item) is { } localId && _login is { } login)
            {
                packet = new OutfitPacket(MessageId.ObjectDetach, SimMessages.DetachObject(login.Agent, login.Session, localId));
            }

            var zeroCoded = packet.Kind is MessageId.RezMultipleAttachmentsFromInv or MessageId.CopyInventoryItem or MessageId.MoveInventoryItem;
            _circuit.Send(packet.Kind, packet.Body, true, zeroCoded, Now);
            command.Queued.TrySetResult();
        }

        private sealed record OutfitPacket(MessageId Kind, byte[] Body, Guid? DetachItem = null);
        private sealed record OutfitRuntimeCommand(OutfitPacket Packet, CancellationToken Token, TaskCompletionSource Queued) : Input;
    }
}
