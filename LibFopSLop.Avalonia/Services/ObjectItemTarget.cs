using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// An item in the contents of an object, for the windows that open items: they read and save it there
    /// (<c>LLPreview::setObjectID</c>, <c>LLMaterialEditor::setObjectID</c>).
    /// </summary>
    public sealed record ObjectItemTarget(Guid ObjectId, string ObjectName, InventoryItemDetails Details)
    {
        /// <summary>The permission bits you have on the item.</summary>
        public required uint Rights { get; init; }

        /// <summary>Whether the object may be changed, which saving in it needs as well.</summary>
        public required bool CanChangeObject { get; init; }

        public bool CanSave => CanChangeObject && ObjectContentsRules.AllowsModify(Rights);

        /// <summary>Called after the item got new content.</summary>
        public Action? Saved { get; init; }

        /// <summary>The item with the rights that count here, so that an editor that knows only items offers what is possible.</summary>
        public InventoryItem Item => Details.Item with
        {
            AssetId = Details.AssetId,
            OwnerMask = CanSave ? Rights : Rights & ~(uint)ObjectPermissionBits.Modify,
        };

        /// <summary>What the region says of the item now.</summary>
        public async Task<InventoryItemDetails> FetchAsync(SecondLifeClient client, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(client);
            var contents = await client.Objects.GetInventoryAsync(ObjectId, token).ConfigureAwait(false);
            return contents.Items.FirstOrDefault(entry => entry.Details.Item.Id == Details.Item.Id)?.Details
                ?? throw new InvalidOperationException($"{Details.Item.Name} is no longer in {ObjectName}.");
        }
    }
}
