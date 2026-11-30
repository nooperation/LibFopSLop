using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectInventoryItemMetadataChangedEvent(Guid ObjectId, Guid ItemId, short InventorySerial, InventoryItem Previous, InventoryItem Item) : ClientEvent;

    /// <summary>
    /// Editable task-inventory fields; null leaves the current value alone. Task permissions are sent as the
    /// viewer's LLViewerInventoryItem does, with the simulator remaining the authority (llviewerobject.cpp:3733-3763;
    /// llfloaterbulkpermission.cpp:330-425).
    /// </summary>
    public sealed record ObjectInventoryItemEdit
    {
        public string? Name { get; init; }
        public string? Description { get; init; }
        public uint? GroupMask { get; init; }
        public uint? EveryoneMask { get; init; }
        public uint? NextOwnerMask { get; init; }
        public uint? Flags { get; init; }
        public ObjectSaleType? SaleType { get; init; }
        public int? SalePrice { get; init; }
    }

    internal sealed partial class ClientSession
    {
        public Task<ObjectInventoryItem> UpdateObjectInventoryMetadataAsync(Guid objectId, Guid itemId, string? name, string? description, CancellationToken token)
        {
            return UpdateObjectInventoryItemAsync(objectId, itemId, new ObjectInventoryItemEdit { Name = name, Description = description }, token);
        }

        public Task<ObjectInventoryItem> UpdateObjectInventoryItemAsync(Guid objectId, Guid itemId, ObjectInventoryItemEdit edit, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(edit);
            return Objects.RunInventoryMutationAsync(objectId, "UpdateInventoryMetadata",
                ct => UpdateObjectInventoryMetadataCoreAsync(objectId, itemId, edit, ct), token);
        }

        private async Task<ObjectInventoryItem> UpdateObjectInventoryMetadataCoreAsync(Guid objectId, Guid itemId,
            ObjectInventoryItemEdit edit, CancellationToken token)
        {
            await Objects.EnsureCanModifyAsync(objectId, token).ConfigureAwait(false);
            var inventory = await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            var original = inventory.Items.SingleOrDefault(item => item.Details.Item.Id == itemId)
                ?? throw new ObjectException("ObjectInventoryItemNotFound", objectId);
            var details = original.Details;
            if (details.OwnerId != AgentId || details.IsGroupOwned == true || details.OwnerMask is not { } mask || (mask & (uint)ObjectPermissionBits.Modify) == 0)
            {
                throw new ObjectException("OwnedModifiableTaskInventoryItemRequired", objectId);
            }
            if (details.Item.AssetType is 24 or 25)
            {
                throw new ObjectException("TaskInventoryLinkMetadataUnsupported", objectId);
            }
            var newName = edit.Name ?? details.Item.Name;
            var newDescription = edit.Description ?? details.Item.Description;
            if (ObjectsClient.IsCanonicalTaskInventoryText(newName, isName: true) == false || ObjectsClient.IsCanonicalTaskInventoryText(newDescription, isName: false) == false)
            {
                throw new ObjectException("TaskInventoryMetadataContainsUnsupportedText", objectId);
            }
            if (edit.SalePrice is < 0)
            {
                throw new ObjectException("TaskInventorySalePriceInvalid", objectId);
            }

            var baseWire = ToWireInventoryItem(details, "TaskInventoryMetadata");
            var expected = baseWire with
            {
                Name = newName,
                Description = newDescription,
                GroupMask = edit.GroupMask ?? baseWire.GroupMask,
                EveryoneMask = edit.EveryoneMask ?? baseWire.EveryoneMask,
                NextOwnerMask = edit.NextOwnerMask ?? baseWire.NextOwnerMask,
                Flags = edit.Flags ?? baseWire.Flags,
                SaleType = edit.SaleType is { } saleType ? (byte)saleType : baseWire.SaleType,
                SalePrice = edit.SalePrice ?? baseWire.SalePrice,
            };
            if (expected == baseWire)
            {
                return original;
            }

            // The simulator applies LLPermissions::fix/fixFairUse when it stores an inventory item: a changed
            // next-owner mask gains PERM_MOVE and changed group/everyone masks are intersected with the owner mask.
            // Untouched masks round-trip as already-normalized values (llpermissions.cpp:153-188).
            var accepted = ApplyInventoryPermissionFixes(expected, edit);
            var state = await Objects.GetStateAsync(objectId, token).ConfigureAwait(false);
            var login = _login!;
            await QueueObjectPacketToRegionAsync(objectId, MessageId.UpdateTaskInventory, SimMessages.UpdateTaskInventory(login.Agent, login.Session, state.LocalId, expected), token).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var readback = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
                    var result = readback.Items.SingleOrDefault(item => item.Details.Item.Id == itemId)
                        ?? throw new ObjectException("TaskInventoryMetadataItemDisappeared", objectId);
                    var actual = ToWireInventoryItem(result.Details, "TaskInventoryMetadata");
                    if (UneditedTaskInventoryFieldsMatch(actual, expected, edit) == false)
                    {
                        throw new ObjectException("TaskInventoryMetadataPreservationUnconfirmed", objectId);
                    }
                    if (EditedTaskInventoryFieldsMatch(actual, accepted, edit))
                    {
                        if (original.Running is { } running && result.Running != running)
                        {
                            throw new ObjectException("TaskInventoryMetadataPreservationUnconfirmed", objectId);
                        }
                        _events.TryWrite(new ObjectInventoryItemMetadataChangedEvent(objectId, itemId, readback.Serial, details.Item, result.Details.Item));
                        return result;
                    }
                    await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new ObjectException("TaskInventoryMetadataReadbackTimeout", objectId);
            }
        }

        private static SimInventoryItem ApplyInventoryPermissionFixes(SimInventoryItem item, ObjectInventoryItemEdit edit)
        {
            const uint Move = 1u << 19;
            const uint Modify = 1u << 14;
            const uint Copy = 1u << 15;
            const uint Transfer = 1u << 13;
            var accepted = item;
            if (edit.GroupMask is not null)
            {
                accepted = accepted with { GroupMask = accepted.GroupMask & accepted.OwnerMask };
            }
            if (edit.EveryoneMask is not null)
            {
                accepted = accepted with { EveryoneMask = accepted.EveryoneMask & accepted.OwnerMask & ~Modify };
            }
            if (edit.NextOwnerMask is not null)
            {
                accepted = accepted with
                {
                    NextOwnerMask = (accepted.NextOwnerMask & accepted.BaseMask) is var next && next != 0 ? next | Move : next,
                };
            }
            if ((item.BaseMask & Transfer) == 0 && item.GroupId == Guid.Empty)
            {
                if (edit.GroupMask is not null)
                {
                    accepted = accepted with { GroupMask = accepted.GroupMask & ~Copy };
                }
                if (edit.EveryoneMask is not null)
                {
                    accepted = accepted with { EveryoneMask = accepted.EveryoneMask & ~Copy };
                }
            }

            return accepted;
        }

        /// <summary>
        /// Fields the caller did not edit must round-trip exactly; a changed one means the simulator stored
        /// something other than the viewer body it was sent.
        /// </summary>
        private static bool UneditedTaskInventoryFieldsMatch(SimInventoryItem actual, SimInventoryItem expected, ObjectInventoryItemEdit edit)
        {
            return (edit.Name is not null || actual.Name == expected.Name)
                && (edit.Description is not null || actual.Description == expected.Description)
                && (edit.GroupMask is not null || actual.GroupMask == expected.GroupMask)
                && (edit.EveryoneMask is not null || actual.EveryoneMask == expected.EveryoneMask)
                && (edit.NextOwnerMask is not null || actual.NextOwnerMask == expected.NextOwnerMask)
                && (edit.Flags is not null || actual.Flags == expected.Flags)
                && (edit.SaleType is not null || actual.SaleType == expected.SaleType)
                && (edit.SalePrice is not null || actual.SalePrice == expected.SalePrice)
                && actual.ItemId == expected.ItemId && actual.FolderId == expected.FolderId
                && actual.CreatorId == expected.CreatorId && actual.OwnerId == expected.OwnerId
                && actual.GroupId == expected.GroupId && actual.LastOwnerId == expected.LastOwnerId
                && (expected.AssetId == Guid.Empty || actual.AssetId == expected.AssetId)
                && actual.ThumbnailId == expected.ThumbnailId
                && actual.BaseMask == expected.BaseMask && actual.OwnerMask == expected.OwnerMask
                && actual.AssetType == expected.AssetType && actual.InventoryType == expected.InventoryType
                && actual.CreationDate == expected.CreationDate;
        }

        /// <summary>The edited fields match the effective (permission-fixed) values the server stored.</summary>
        private static bool EditedTaskInventoryFieldsMatch(SimInventoryItem actual, SimInventoryItem accepted, ObjectInventoryItemEdit edit)
        {
            return (edit.Name is null || actual.Name == accepted.Name)
                && (edit.Description is null || actual.Description == accepted.Description)
                && (edit.GroupMask is null || actual.GroupMask == accepted.GroupMask)
                && (edit.EveryoneMask is null || actual.EveryoneMask == accepted.EveryoneMask)
                && (edit.NextOwnerMask is null || actual.NextOwnerMask == accepted.NextOwnerMask)
                && (edit.Flags is null || actual.Flags == accepted.Flags)
                && (edit.SaleType is null || actual.SaleType == accepted.SaleType)
                && (edit.SalePrice is null || actual.SalePrice == accepted.SalePrice)
                && (accepted.AssetId == Guid.Empty || actual.AssetId == accepted.AssetId);
        }
    }
}
