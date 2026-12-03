using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum InventoryNodeKind
    {
        Folder,
        Item,
        LoadMore,
        Placeholder,
    }

    /// <summary>
    /// One row in the inventory tree. Folders keep their skeleton children immediately and load
    /// their items in pages when expanded; items are leaves with type-specific actions.
    /// </summary>
    public sealed class InventoryTreeNodeViewModel : ObservableObject
    {
        private static readonly IBrush FolderBrush = new ImmutableSolidColorBrush(Color.Parse("#3D7DD8"));
        private static readonly IBrush ScriptBrush = new ImmutableSolidColorBrush(Color.Parse("#8E6BC8"));
        private static readonly IBrush NotecardBrush = new ImmutableSolidColorBrush(Color.Parse("#A07800"));
        private static readonly IBrush ObjectBrush = new ImmutableSolidColorBrush(Color.Parse("#C0611F"));
        private static readonly IBrush ClothingBrush = new ImmutableSolidColorBrush(Color.Parse("#B64E86"));
        private static readonly IBrush GestureBrush = new ImmutableSolidColorBrush(Color.Parse("#2B8F98"));
        private static readonly IBrush TextureBrush = new ImmutableSolidColorBrush(Color.Parse("#25935F"));
        private static readonly IBrush OtherBrush = new ImmutableSolidColorBrush(Color.Parse("#5E6B7A"));
        private static readonly IBrush LoadMoreBrush = new ImmutableSolidColorBrush(Color.Parse("#6B7280"));

        private bool _isExpanded;
        private bool _isLoaded;
        private bool _isLoading;
        private bool _isWorn;
        private bool _isVisible = true;
        private int _itemPage;

        private InventoryTreeNodeViewModel(
            InventoryViewModel owner,
            InventoryNodeKind kind,
            Guid id,
            Guid parentId,
            string name,
            string description,
            InventorySource source,
            int preferredType)
        {
            Owner = owner;
            Kind = kind;
            Id = id;
            ParentId = parentId;
            _name = name;
            _description = description;
            Source = source;
            PreferredType = preferredType;
        }

        public InventoryViewModel Owner { get; }
        public InventoryNodeKind Kind { get; }
        public Guid Id { get; }
        public Guid ParentId { get; }
        public InventorySource Source { get; }
        public int PreferredType { get; }

        public Guid LinkId { get; private init; }
        public Guid TargetId { get; private init; }
        public bool IsLink { get; private init; }
        public bool IsFolderLink { get; private init; }
        public InventoryItem? Item { get; private init; }
        public InventoryTreeNodeViewModel? ParentFolder { get; private init; }

        public ObservableCollection<InventoryTreeNodeViewModel> Children { get; } = [];
        public IReadOnlyList<InventoryTreeNodeViewModel> FolderChildren => Subfolders;
        internal List<InventoryTreeNodeViewModel> Subfolders { get; } = [];
        internal List<InventoryTreeNodeViewModel> ItemNodes { get; } = [];
        internal List<InventoryItem> AllItems { get; } = [];
        internal List<InventoryLink> AllLinks { get; } = [];

        private string _name;
        private string _description;

        public string Name
        {
            get => _name;
            private set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string Description
        {
            get => _description;
            private set
            {
                if (SetProperty(ref _description, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public bool IsFolder => Kind == InventoryNodeKind.Folder;
        public bool IsItem => Kind == InventoryNodeKind.Item;
        public bool IsLoadMore => Kind == InventoryNodeKind.LoadMore;
        public bool IsPlaceholder => Kind == InventoryNodeKind.Placeholder;

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (SetProperty(ref _isExpanded, value) && value == true && IsFolder == true && _isLoaded == false)
                {
                    Owner.EnsureFolderLoaded(this);
                }
            }
        }

        public bool IsLoaded
        {
            get => _isLoaded;
            private set
            {
                if (SetProperty(ref _isLoaded, value))
                {
                    OnPropertyChanged(nameof(SecondaryText));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        public bool IsWorn
        {
            get => _isWorn;
            private set
            {
                if (SetProperty(ref _isWorn, value))
                {
                    OnPropertyChanged(nameof(WornText));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public bool IsVisible
        {
            get => _isVisible;
            set => SetProperty(ref _isVisible, value);
        }

        public string WornText => IsWorn == true ? "Worn" : string.Empty;
        public string Glyph => Kind switch
        {
            InventoryNodeKind.Folder => "▣",
            InventoryNodeKind.LoadMore or InventoryNodeKind.Placeholder => "…",
            _ when IsFolderLink => "▣",
            _ when IsNotecard => "N",
            _ when IsScript => "S",
            _ when IsObject => "O",
            _ when IsGesture => "G",
            _ when IsWearable => "C",
            _ when IsAnimation => "A",
            _ when IsTexture => "T",
            _ when IsLandmark => "L",
            _ when IsSound => "♪",
            _ => "•",
        };

        public IBrush GlyphBrush => Kind switch
        {
            InventoryNodeKind.LoadMore or InventoryNodeKind.Placeholder => LoadMoreBrush,
            InventoryNodeKind.Folder => FolderBrush,
            _ when IsScript == true => ScriptBrush,
            _ when IsNotecard == true => NotecardBrush,
            _ when IsObject == true => ObjectBrush,
            _ when IsGesture == true => GestureBrush,
            _ when IsWearable == true => ClothingBrush,
            _ when IsTexture == true => TextureBrush,
            _ => OtherBrush,
        };

        public int ItemPage => _itemPage;

        public string SecondaryText
        {
            get
            {
                if (Kind == InventoryNodeKind.Folder)
                {
                    var itemCount = AllItems.Count + AllLinks.Count;
                    var folderWord = Subfolders.Count == 1 ? "folder" : "folders";
                    var itemWord = itemCount == 1 ? "item" : "items";
                    return IsLoaded == false
                        ? $"{Subfolders.Count} {folderWord}"
                        : $"{Subfolders.Count} {folderWord}, {itemCount} {itemWord}";
                }

                if (Kind == InventoryNodeKind.LoadMore)
                {
                    return "Load the next page";
                }

                if (Kind == InventoryNodeKind.Placeholder)
                {
                    return "Loading items…";
                }

                return IsWorn == true ? $"{KindText}, worn" : KindText;
            }
        }

        public string KindText => Kind switch
        {
            InventoryNodeKind.Folder => "Folder",
            InventoryNodeKind.LoadMore => "Load more",
            InventoryNodeKind.Placeholder => "Loading",
            _ when IsFolderLink => "Folder link",
            _ => InventoryText.AssetKind(Item?.AssetType, Item?.InventoryType),
        };

        public string AccessibleName => Kind switch
        {
            InventoryNodeKind.Folder => $"{Name}, folder, {Subfolders.Count} subfolders{(IsLoaded == true ? $", {AllItems.Count + AllLinks.Count} items" : string.Empty)}",
            InventoryNodeKind.LoadMore or InventoryNodeKind.Placeholder => Name,
            _ => $"{Name}, {KindText}{(IsWorn == true ? ", worn" : string.Empty)}{(HasPermissionTags ? $", {PermissionTagsText}" : string.Empty)}",
        };

        public bool IsTrash => IsFolder == true && PreferredType == 3;

        public bool IsNotecard => Item?.AssetType == 7 || Item?.InventoryType == 7;
        public bool IsScript => Item?.AssetType == 10 || Item?.InventoryType == 10;
        public bool IsObject => Item?.AssetType == 6 || Item?.InventoryType == 6;
        public bool IsWearable => Item?.AssetType is 5 or 13 or 18 or 20 or 21
            || Item?.InventoryType is 5 or 13 or 18 or 20 or 21;
        public bool IsGesture => Item?.AssetType == 21 || Item?.InventoryType == 21;
        public bool IsAnimation => Item?.AssetType == 20 || Item?.InventoryType == 20;
        public bool IsTexture => Item?.AssetType == 0 || Item?.InventoryType == 0;
        public bool IsLandmark => Item?.AssetType == 3 || Item?.InventoryType == 3;
        public bool IsSound => Item?.AssetType == 1 || Item?.InventoryType == 1;
        public bool HasMoreItems => IsLoaded == true
            && InventoryPaging.HasMore(AllItems.Count + AllLinks.Count, ItemNodes.Count);

        /// <summary>Permission restrictions shown beside item rows, e.g. (No Copy) (No Transfer).</summary>
        public string PermissionTagsText
        {
            get
            {
                if (IsItem == false || Item is null)
                {
                    return string.Empty;
                }

                var mask = Item.OwnerMask ?? Item.BaseMask;
                if (mask is not { } value)
                {
                    return string.Empty;
                }

                var tags = new List<string>(3);
                if ((value & (uint)ObjectPermissionBits.Copy) == 0)
                {
                    tags.Add("(No Copy)");
                }

                if ((value & (uint)ObjectPermissionBits.Transfer) == 0)
                {
                    tags.Add("(No Transfer)");
                }

                if ((value & (uint)ObjectPermissionBits.Modify) == 0)
                {
                    tags.Add("(No Modify)");
                }

                return string.Join(' ', tags);
            }
        }

        public bool HasPermissionTags => PermissionTagsText.Length > 0;

        public static InventoryTreeNodeViewModel Folder(
            InventoryViewModel owner,
            Guid folderId,
            Guid parentId,
            string name,
            InventorySource source,
            int preferredType,
            InventoryTreeNodeViewModel? parentFolder = null)
        {
            var node = new InventoryTreeNodeViewModel(
                owner,
                InventoryNodeKind.Folder,
                folderId,
                parentId,
                name,
                string.Empty,
                source,
                preferredType)
            {
                ParentFolder = parentFolder,
            };
            node.RebuildChildren();
            return node;
        }

        public static InventoryTreeNodeViewModel ItemNode(
            InventoryViewModel owner,
            InventoryItem item,
            InventorySource source,
            bool isLink,
            Guid linkId,
            InventoryTreeNodeViewModel? parentFolder = null,
            bool isFolderLink = false,
            Guid? linkParentId = null)
        {
            return new InventoryTreeNodeViewModel(
                owner,
                InventoryNodeKind.Item,
                isLink ? linkId : item.Id,
                isLink == true && linkParentId is { } parent ? parent : item.ParentId,
                item.Name,
                item.Description,
                source,
                0)
            {
                Item = item,
                IsLink = isLink,
                LinkId = linkId,
                TargetId = item.Id,
                IsFolderLink = isFolderLink,
                ParentFolder = parentFolder,
            };
        }

        public static InventoryTreeNodeViewModel LoadMoreNode(InventoryViewModel owner, InventoryTreeNodeViewModel folder)
        {
            return new InventoryTreeNodeViewModel(
                owner,
                InventoryNodeKind.LoadMore,
                Guid.Empty,
                folder.Id,
                $"Load more items ({InventoryPaging.Remaining(folder.AllItems.Count + folder.AllLinks.Count, folder.ItemNodes.Count)} remaining)…",
                string.Empty,
                folder.Source,
                0)
            {
                ParentFolder = folder,
                IsLoaded = true,
            };
        }

        private static InventoryTreeNodeViewModel PlaceholderNode(InventoryViewModel owner, InventoryTreeNodeViewModel folder)
        {
            return new InventoryTreeNodeViewModel(
                owner,
                InventoryNodeKind.Placeholder,
                Guid.Empty,
                folder.Id,
                "Loading items…",
                string.Empty,
                folder.Source,
                0)
            {
                ParentFolder = folder,
            };
        }

        public void AddSubfolder(InventoryTreeNodeViewModel folder)
        {
            if (Subfolders.Any(existing => existing.Id == folder.Id) == true)
            {
                return;
            }

            Subfolders.Add(folder);
            Subfolders.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
            RebuildChildren();
        }

        public void AddItems(
            IReadOnlyList<InventoryItem> items,
            IReadOnlyList<InventoryLink> links,
            int pageSize,
            bool reset)
        {
            if (reset == true)
            {
                AllItems.Clear();
                AllLinks.Clear();
                ItemNodes.Clear();
                _itemPage = 0;
            }

            AllItems.AddRange(items);
            AllLinks.AddRange(links);
            IsLoaded = true;
            AppendItemPage(pageSize);
        }

        public void AppendItemPage(int pageSize)
        {
            var combined = BuildItemRows();
            var take = InventoryPaging.NextVisibleCount(ItemNodes.Count, combined.Count, pageSize);
            ItemNodes.Clear();
            for (var index = 0; index < take; index++)
            {
                ItemNodes.Add(combined[index]);
            }

            _itemPage++;
            RebuildChildren();
            OnPropertyChanged(nameof(SecondaryText));
        }

        private List<InventoryTreeNodeViewModel> BuildItemRows()
        {
            var rows = new List<InventoryTreeNodeViewModel>(AllItems.Count + AllLinks.Count);
            foreach (var item in AllItems)
            {
                rows.Add(ItemNode(Owner, item, Source, isLink: false, Guid.Empty, parentFolder: this));
            }

            foreach (var link in AllLinks)
            {
                if (link.Item is { } linkedItem)
                {
                    rows.Add(ItemNode(Owner, linkedItem, Source, isLink: true, link.Id, this, link.IsFolderLink, link.ParentId));
                }
                else
                {
                    var synthetic = new InventoryItem(
                        link.TargetId,
                        link.ParentId,
                        link.Name,
                        link.Description,
                        null,
                        null,
                        null);
                    rows.Add(ItemNode(Owner, synthetic, Source, isLink: true, link.Id, this, link.IsFolderLink, link.ParentId));
                }
            }

            rows.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
            return rows;
        }

        private void RebuildChildren()
        {
            Children.Clear();
            foreach (var folder in Subfolders)
            {
                Children.Add(folder);
            }

            foreach (var item in ItemNodes)
            {
                Children.Add(item);
            }

            if (HasMoreItems == true)
            {
                Children.Add(LoadMoreNode(Owner, this));
            }

            // TreeView only draws an expander when ItemsSource has a child. An unloaded folder with
            // no subfolders has not yet discovered its items, so keep one placeholder row until the
            // folder is loaded. This makes every folder expandable from the first view.
            if (IsLoaded == false && Subfolders.Count == 0 && ItemNodes.Count == 0 && HasMoreItems == false)
            {
                Children.Add(PlaceholderNode(Owner, this));
            }

            OnPropertyChanged(nameof(HasMoreItems));
        }

        public void SetWorn(bool worn)
        {
            IsWorn = worn;
        }

        public void ApplyRename(string name)
        {
            Name = name;
            OnPropertyChanged(nameof(SecondaryText));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public void RefreshWornState(IReadOnlySet<Guid> wornIds)
        {
            if (IsItem == true)
            {
                SetWorn(wornIds.Contains(TargetId));
            }

            foreach (var child in Subfolders)
            {
                child.RefreshWornState(wornIds);
            }

            foreach (var child in ItemNodes)
            {
                if (child.IsItem == true)
                {
                    child.SetWorn(wornIds.Contains(child.TargetId));
                }
            }
        }
    }

    public sealed class OutfitEntryViewModel
    {
        public OutfitEntryViewModel(Guid linkId, Guid itemId, string name, string kindText, InventoryItem? item)
        {
            LinkId = linkId;
            ItemId = itemId;
            Name = name;
            KindText = kindText;
            Item = item;
        }

        public Guid LinkId { get; }
        public Guid ItemId { get; }
        public string Name { get; }
        public string KindText { get; }
        public InventoryItem? Item { get; }
        public bool IsGesture => Item?.AssetType == 21 || Item?.InventoryType == 21;
        public bool IsAttachment => Item?.InventoryType == 6;
        public string AccessibleName => $"{Name}, {KindText}";
    }
}
