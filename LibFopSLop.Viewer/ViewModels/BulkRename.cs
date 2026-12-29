using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// How several names are changed at once. The steps run in this order: a new name for all (# counts), words replaced,
    /// words put before and after.
    /// </summary>
    public sealed record BulkRename(string NewName = "", string Find = "", string Replacement = "", string Before = "", string After = "", int FirstNumber = 1)
    {
        private const uint ModifyRight = 0x4000;

        /// <summary>The new name of the row at <paramref name="index"/>, counted from 0.</summary>
        public string Apply(string name, int index)
        {
            var changed = NewName.Trim().Length > 0 ? PartNames.For(NewName.Trim(), FirstNumber + index) : name;
            if (Find.Length > 0)
            {
                changed = changed.Replace(Find, Replacement, StringComparison.OrdinalIgnoreCase);
            }

            changed = $"{Before}{changed}{After}";
            return changed == name ? name : InventoryNames.Plain(changed).Trim();
        }

        /// <summary>
        /// Whether a row can have another name: the rights to change it, and not a calling card, a link or a system folder
        /// (LLItemBridge::isItemRenameable, llinventorybridge.cpp:2159; get_is_category_renameable).
        /// </summary>
        public static bool CanRename(InventoryTreeNodeViewModel? node)
        {
            return node switch
            {
                { IsFolder: true, IsFolderLink: false, IsRoot: false, Source: InventorySource.Personal } folder => InventoryViewModel.IsProtectedFolderType(folder.PreferredType) == false,
                { IsItem: true, IsLink: false, IsCallingCard: false, Source: InventorySource.Personal } item => item.Item?.OwnerMask is not { } mask || (mask & ModifyRight) != 0,
                _ => false,
            };
        }

        /// <summary>The rows from top to bottom as the folders show them. Rows of a search keep the order they came in.</summary>
        public static IReadOnlyList<InventoryTreeNodeViewModel> InShownOrder(IReadOnlyList<InventoryTreeNodeViewModel> rows)
        {
            var places = rows.Select(static row => (Row: row, Place: PlaceOf(row))).ToList();
            return places.Any(static entry => entry.Place.Contains(-1))
                ? rows
                : places.OrderBy(static entry => entry.Place, Comparer<List<int>>.Create(ComparePlaces)).Select(static entry => entry.Row).ToList();
        }

        private static List<int> PlaceOf(InventoryTreeNodeViewModel row)
        {
            var place = new List<int>();
            for (var node = row; node.ParentFolder is { } above; node = above)
            {
                place.Insert(0, above.Children.IndexOf(node));
            }

            return place;
        }

        private static int ComparePlaces(List<int> left, List<int> right)
        {
            for (var level = 0; level < Math.Min(left.Count, right.Count); level++)
            {
                if (left[level] != right[level])
                {
                    return left[level].CompareTo(right[level]);
                }
            }

            return left.Count.CompareTo(right.Count);
        }
    }

    /// <summary>One line of the preview.</summary>
    public sealed record BulkRenameRow(InventoryTreeNodeViewModel Node, string OldName, string NewName, string? Problem)
    {
        public bool IsChanged => NewName != OldName;

        public bool HasProblem => Problem is not null;

        public string Shown => IsChanged ? NewName : "(stays)";

        public override string ToString() => $"{OldName}: {(IsChanged ? NewName : "stays the same")}{(HasProblem ? $". {Problem}" : string.Empty)}";
    }
}
