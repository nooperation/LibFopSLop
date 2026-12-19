namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The single-folder view's modes (LLPanelMainInventory::EViewModeType). The official default is combination.</summary>
    public enum InventoryFolderViewMode
    {
        List,
        Gallery,
        Combination,
    }

    /// <summary>
    /// How a folder's rows divide between the list and the gallery in each mode, and the gallery's order.
    /// <list type="bullet">
    /// <item>List: every row in the list (FILTER_INCLUDE_THUMBNAILS).</item>
    /// <item>Gallery: every row as a tile.</item>
    /// <item>Combination: rows with a thumbnail as tiles (FILTER_ONLY_THUMBNAILS), the rest in the list
    /// (FILTER_EXCLUDE_THUMBNAILS); llpanelmaininventory.cpp:2468-2499, llinventoryfilter.cpp:626-638.</item>
    /// </list>
    /// </summary>
    public static class InventoryGalleryLayout
    {
        /// <summary>Which rows go to the list and which become tiles, the tiles in gallery order.</summary>
        public static void Split(
            IReadOnlyList<InventoryTreeNodeViewModel> rows,
            InventoryFolderViewMode mode,
            List<InventoryTreeNodeViewModel> listRows,
            List<InventoryTreeNodeViewModel> tileRows)
        {
            listRows.Clear();
            tileRows.Clear();
            foreach (var row in rows)
            {
                var tile = mode switch
                {
                    InventoryFolderViewMode.Gallery => true,
                    InventoryFolderViewMode.Combination => row.HasThumbnail && (row.IsFolder || row.IsItem),
                    _ => false,
                };
                (tile ? tileRows : listRows).Add(row);
            }

            tileRows.Sort(CompareTiles);
        }

        /// <summary>
        /// compareGalleryItem (llinventorygallery.cpp:405-438): system folders, then Trash, then other folders, then items;
        /// folders by name (SO_FOLDERS_BY_NAME); items with a thumbnail before those showing the default image, then by
        /// the list's order (by name here, the sort order the view carries across modes). The load-more and loading rows
        /// stay last.
        /// </summary>
        public static int CompareTiles(InventoryTreeNodeViewModel left, InventoryTreeNodeViewModel right)
        {
            var group = SortGroup(left).CompareTo(SortGroup(right));
            if (group != 0)
            {
                return group;
            }

            if (left.IsItem && left.HasThumbnail != right.HasThumbnail)
            {
                return left.HasThumbnail ? -1 : 1;
            }

            return string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
        }

        private static int SortGroup(InventoryTreeNodeViewModel row)
        {
            if (row.IsFolder)
            {
                return row.IsTrash ? 1 : row.IsSystemFolder ? 0 : 2;
            }

            return row.IsItem ? 3 : 4;
        }
    }
}
