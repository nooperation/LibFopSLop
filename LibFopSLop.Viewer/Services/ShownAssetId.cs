using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Who may see the asset id of an item: whoever knows an id can use the thing it belongs to, so it takes every permission
    /// (LLItemBridge::isItemPermissive, llinventorybridge.cpp:942). Library items are everybody's.
    /// </summary>
    public static class ShownAssetId
    {
        public const string HiddenText = "Hidden: shown only with full permissions";
        private const uint Full = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer);

        public static bool Allows(uint? rights) => ((rights ?? 0) & Full) == Full;

        /// <param name="rights">The permissions you have on the item, or null while they are not known.</param>
        public static bool MayCopy(Guid? assetId, uint? rights, bool isLibrary)
            => assetId is { } id && id != Guid.Empty && (isLibrary || Allows(rights));

        public static string Text(Guid? assetId, uint? rights, bool isLibrary)
        {
            if (assetId is not { } id || id == Guid.Empty)
            {
                return "Not reported";
            }

            return MayCopy(assetId, rights, isLibrary) ? id.ToString("D") : HiddenText;
        }

        /// <summary>The permissions this resident has: the owner's on things of their own, otherwise everyone's.</summary>
        public static uint? RightsOf(InventoryItemDetails? details, Guid selfId)
        {
            if (details is null)
            {
                return null;
            }

            return details.OwnerId is null || details.OwnerId == selfId ? details.OwnerMask : details.EveryoneMask;
        }
    }
}
