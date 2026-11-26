namespace LibFopSLop.Client
{
    public sealed partial class SecondLifeClient
    {
        public Task<InventoryItem> FetchInventoryItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(itemId);
            return GetConnectedSession().FetchInventoryItemAsync(itemId, cancellationToken);
        }

        /// <summary>Changes the stored outfit, queues simulator changes for attachments and gestures, and requests a bake.</summary>
        public Task<OutfitChangeResult> ApplyOutfitFolderAsync(Guid folderId, OutfitFolderMode mode, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(folderId);
            if (mode is not (OutfitFolderMode.Add or OutfitFolderMode.Replace))
            {
                throw new ArgumentOutOfRangeException(nameof(mode));
            }

            return GetConnectedSession().ApplyOutfitFolderAsync(folderId, mode, cancellationToken);
        }

        /// <summary>Adds a personal inventory item to the COF; with replace, replaces layers of the same clothing type.</summary>
        public Task<OutfitChangeResult> AddOutfitItemAsync(Guid itemId, bool replace = false, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(itemId);
            return GetConnectedSession().AddOutfitItemAsync(itemId, replace, cancellationToken);
        }

        /// <summary>Removes a COF link by its link ID, never deleting the target item.</summary>
        public Task<OutfitChangeResult> RemoveOutfitItemAsync(Guid linkId, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(linkId);
            return GetConnectedSession().RemoveOutfitItemAsync(linkId, cancellationToken);
        }

        /// <summary>Replaces the specified COF item link with a compatible personal inventory item.</summary>
        public Task<OutfitChangeResult> ReplaceOutfitItemAsync(Guid linkId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(linkId);
            ValidateOutfitId(itemId);
            return GetConnectedSession().ReplaceOutfitItemAsync(linkId, itemId, cancellationToken);
        }

        /// <summary>Moves a linked clothing layer to a zero-based index within the same wearable type.</summary>
        public Task<OutfitChangeResult> MoveOutfitClothingLayerAsync(Guid linkId, int index, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(linkId);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            return GetConnectedSession().MoveOutfitClothingLayerAsync(linkId, index, cancellationToken);
        }

        /// <summary>Toggles a gesture in the outfit and queues its simulator activation or deactivation on a change.</summary>
        public Task<OutfitChangeResult> SetOutfitGestureActiveAsync(Guid itemId, bool active, CancellationToken cancellationToken = default)
        {
            ValidateOutfitId(itemId);
            return GetConnectedSession().SetOutfitGestureActiveAsync(itemId, active, cancellationToken);
        }

        public Task<SavedOutfitResult> SaveCurrentOutfitAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SaveOutfitAsync(null, cancellationToken);
        }

        /// <summary>Creates a saved outfit in My Outfits and sets it as the base. The folder may remain if a later step fails.</summary>
        public Task<SavedOutfitResult> SaveCurrentOutfitAsAsync(string name, CancellationToken cancellationToken = default)
        {
            ValidateInventoryName(name);
            return GetConnectedSession().SaveOutfitAsync(name, cancellationToken);
        }

        private static void ValidateOutfitId(Guid id)
        {
            if (id == Guid.Empty)
            {
                throw new ArgumentException("A nonempty inventory ID is required.", nameof(id));
            }
        }
    }
}
