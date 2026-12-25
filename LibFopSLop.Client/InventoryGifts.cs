namespace LibFopSLop.Client
{
    /// <summary>What may be given to another resident (LLGiveable and LLUncopyableItems, llgiveinventory.cpp:56-130).</summary>
    public static class InventoryGifts
    {
        private const uint Transfer = 0x2000;
        private const uint Copy = 0x8000;

        /// <summary>Whether the item can be transferred and is not worn. Links and folders are not items to give.</summary>
        public static bool CanGive(InventoryItem item, IReadOnlyCollection<Guid>? wornItemIds = null)
        {
            ArgumentNullException.ThrowIfNull(item);
            return item.OwnerMask is { } mask && (mask & Transfer) != 0
                && item.AssetType is >= 0 and <= 127 and not (24 or 25)
                && (item.AssetType is 5 or 6 or 13 && wornItemIds?.Contains(item.Id) == true) == false;
        }

        /// <summary>Whether a gift takes the item out of the giver's inventory, as it cannot be copied.</summary>
        public static bool LeavesInventory(InventoryItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            return item.OwnerMask is { } mask && (mask & Copy) == 0;
        }
    }
}
