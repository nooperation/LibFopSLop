namespace LibFopSLop.Client
{
    public sealed partial class SecondLifeClient
    {
        /// <summary>Updates a personal item's name and/or description and returns the item read back from AIS. Null leaves a field unchanged; an empty description clears it.</summary>
        /// <remarks>Links and items in special-purpose folders such as outfits and Trash are not editable here.</remarks>
        public Task<InventoryItem> UpdateInventoryItemMetadataAsync(Guid itemId, string? name = null, string? description = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            if (name is null && description is null)
            {
                throw new ArgumentException("Supply a name, a description, or both.");
            }

            if (name is not null)
            {
                ValidateInventoryName(name);
            }

            if (description is not null && (description.Length > 127 || description.Any(character => character is < ' ' or > '~' or '|')))
            {
                throw new ArgumentException("Use a description of up to 127 printable ASCII characters, without pipes.", nameof(description));
            }

            return GetConnectedSession().UpdateInventoryItemMetadataAsync(itemId, name, description, cancellationToken);
        }

        /// <summary>Creates a link to a linkable personal item, not a folder or another link, and returns the link read back from AIS.</summary>
        /// <remarks>Both folders must be in ordinary personal inventory. After an ambiguous failure, fetch the destination before retrying; duplicate links can be created.</remarks>
        public Task<InventoryLink> CreateInventoryItemLinkAsync(Guid destinationFolderId, Guid targetItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(targetItemId, Guid.Empty);

            return GetConnectedSession().CreateInventoryItemLinkAsync(destinationFolderId, targetItemId, cancellationToken);
        }

        /// <summary>Removes an item link, never its target, from an ordinary personal folder and verifies that the link is no longer listed there.</summary>
        /// <remarks>Pass the link's own ID and its current folder ID. Avoid concurrent moves or edits of the link while removing it.</remarks>
        public Task RemoveInventoryItemLinkAsync(Guid folderId, Guid linkId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(folderId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(linkId, Guid.Empty);

            return GetConnectedSession().RemoveInventoryItemLinkAsync(folderId, linkId, cancellationToken);
        }
    }
}
