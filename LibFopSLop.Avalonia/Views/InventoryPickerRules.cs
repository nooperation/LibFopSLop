using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public enum InventoryPickKind
    {
        Texture,
        Material,
    }

    /// <summary>
    /// Item filters for the material editor's texture/material pickers. The system folder type
    /// mirrors LLFolderType (FT_TEXTURE=0, FT_MATERIAL=57); asset/inventory types mirror
    /// LLAssetType::AT_TEXTURE=0, AT_MATERIAL=57 and LLInventoryType::IT_MATERIAL=26.
    /// </summary>
    public static class InventoryPickerRules
    {
        public const int TextureFolderType = 0;
        public const int MaterialFolderType = 57;
        public const int TextureAssetType = 0;
        public const int MaterialAssetType = 57;
        public const int MaterialInventoryType = 26;

        public static int FolderType(InventoryPickKind kind)
        {
            return kind == InventoryPickKind.Material ? MaterialFolderType : TextureFolderType;
        }

        public static bool IsPickable(InventoryPickKind kind, InventoryItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item.AssetId is null || item.AssetId == Guid.Empty)
            {
                return false;
            }

            return kind == InventoryPickKind.Material
                ? item.AssetType == MaterialAssetType || item.InventoryType == MaterialInventoryType
                : item.AssetType == TextureAssetType || item.InventoryType == TextureAssetType;
        }
    }
}
