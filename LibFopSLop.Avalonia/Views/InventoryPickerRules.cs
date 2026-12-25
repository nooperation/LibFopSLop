using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public enum InventoryPickKind
    {
        Texture,
        Material,
        Animation,
        Notecard,
        Sound,
        Landmark,
        Any,
    }

    /// <summary>
    /// Item filters for the inventory item pickers. The system folder type
    /// mirrors LLFolderType (FT_TEXTURE=0, FT_NOTECARD=7, FT_ANIMATION=20, FT_MATERIAL=57); asset/inventory types mirror
    /// LLAssetType::AT_TEXTURE=0, AT_MATERIAL=57 and LLInventoryType::IT_MATERIAL=26.
    /// </summary>
    public static class InventoryPickerRules
    {
        public const int TextureFolderType = 0;
        public const int MaterialFolderType = 57;
        public const int TextureAssetType = 0;
        public const int MaterialAssetType = 57;
        public const int MaterialInventoryType = 26;
        public const int NotecardType = 7;
        public const int AnimationType = 20;
        public const int SoundType = 1;
        public const int LandmarkType = 3;

        /// <summary>No folder has it, so the picker starts at the top of the inventory.</summary>
        private const int NoFolderType = -2;

        private const int TrashFolderType = 14;

        /// <summary>The Trash and every folder thrown into it.</summary>
        public static IReadOnlySet<Guid> FoldersInTrash(IEnumerable<InventoryFolder> folders)
        {
            ArgumentNullException.ThrowIfNull(folders);
            var all = folders.ToArray();
            var children = all.ToLookup(static folder => folder.ParentId, static folder => folder.Id);
            var found = all.Where(static folder => folder.PreferredType == TrashFolderType).Select(static folder => folder.Id).ToHashSet();
            var waiting = new Queue<Guid>(found);
            while (waiting.TryDequeue(out var id))
            {
                foreach (var child in children[id])
                {
                    if (found.Add(child))
                    {
                        waiting.Enqueue(child);
                    }
                }
            }

            return found;
        }

        public static int FolderType(InventoryPickKind kind)
        {
            return kind switch
            {
                InventoryPickKind.Material => MaterialFolderType,
                InventoryPickKind.Animation => AnimationType,
                InventoryPickKind.Notecard => NotecardType,
                InventoryPickKind.Sound => SoundType,
                InventoryPickKind.Landmark => LandmarkType,
                InventoryPickKind.Any => NoFolderType,
                _ => TextureFolderType,
            };
        }

        public static string Label(InventoryPickKind kind)
        {
            return kind == InventoryPickKind.Any ? "item" : kind.ToString().ToLowerInvariant();
        }

        public static bool IsPickable(InventoryPickKind kind, InventoryItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (kind == InventoryPickKind.Any)
            {
                return true;
            }

            if (item.AssetId is null || item.AssetId == Guid.Empty)
            {
                return false;
            }

            return kind switch
            {
                InventoryPickKind.Material => item.AssetType == MaterialAssetType || item.InventoryType == MaterialInventoryType,
                InventoryPickKind.Animation => item.AssetType == AnimationType,
                InventoryPickKind.Notecard => item.AssetType == NotecardType,
                InventoryPickKind.Sound => item.AssetType == SoundType,
                InventoryPickKind.Landmark => item.AssetType == LandmarkType,
                _ => item.AssetType == TextureAssetType || item.InventoryType == TextureAssetType,
            };
        }
    }
}
