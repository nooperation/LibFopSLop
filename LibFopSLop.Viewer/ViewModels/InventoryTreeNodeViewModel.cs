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
        private static readonly IBrush OutfitBrush = new ImmutableSolidColorBrush(Color.Parse("#8A6B3D"));
        private static readonly IBrush FavoriteBrush = new ImmutableSolidColorBrush(Color.Parse("#B08A00"));
        private static readonly IBrush TrashBrush = new ImmutableSolidColorBrush(Color.Parse("#7A4A4A"));

        private bool _isExpanded;
        private bool _isLoaded;
        private bool _isLoading;
        private bool _isWorn;
        private string? _wornDetail;
        private bool _isVisible = true;
        private int _itemPage;
        private bool _isFavorite;
        private bool _hasFavorites;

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

        /// <summary>The category version from the login skeleton or the last AIS folder fetch.</summary>
        public int? Version { get; internal set; }

        public Guid LinkId { get; private init; }
        public Guid TargetId { get; private init; }
        public bool IsLink { get; private init; }
        public bool IsFolderLink { get; private init; }
        public InventoryItem? Item { get; private set; }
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

        private Guid? _folderThumbnailId;

        /// <summary>The thumbnail asset an item or folder carries (AIS thumbnail), null for none.</summary>
        public Guid? ThumbnailId => IsFolder ? _folderThumbnailId : Item?.ThumbnailId;

        /// <summary>True when the row has a thumbnail to show: combination view puts such items in the gallery.</summary>
        public bool HasThumbnail => ThumbnailId is { } id && id != Guid.Empty;

        /// <summary>Applies a thumbnail change made in the thumbnail editor (or a refetch) to the row.</summary>
        internal bool SetThumbnail(Guid? thumbnailId)
        {
            if (ThumbnailId == thumbnailId)
            {
                return false;
            }

            if (IsFolder)
            {
                _folderThumbnailId = thumbnailId;
            }
            else if (Item is { } item)
            {
                Item = item with { ThumbnailId = thumbnailId };
                if (IsLink == false)
                {
                    ParentFolder?.ReplaceLoadedItem(Item);
                }
            }

            OnPropertyChanged(nameof(ThumbnailId));
            OnPropertyChanged(nameof(HasThumbnail));
            return true;
        }
        public bool IsLoadMore => Kind == InventoryNodeKind.LoadMore;
        public bool IsPlaceholder => Kind == InventoryNodeKind.Placeholder;

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (SetProperty(ref _isExpanded, value) == false)
                {
                    return;
                }

                if (_hasFavorites)
                {
                    // The hollow star shows only on closed folders (LLFolderViewItem::drawFavoriteIcon).
                    NotifyFavoriteDisplayChanged();
                }

                if (value == true && IsFolder == true && _isLoaded == false)
                {
                    Owner.EnsureFolderLoaded(this);
                }
            }
        }

        /// <summary>The AIS favourite flag (a link shows its target's), ignored in the Trash like mIsFavorite.</summary>
        public bool IsFavorite => _isFavorite && IsInTrash == false;

        /// <summary>A folder holding a favourite somewhere below it (mHasFavorites); the root never does.</summary>
        public bool HasFavorites => _hasFavorites;

        /// <summary>The folders above a found item, from the top.</summary>
        public string FolderPathText
        {
            get
            {
                var names = new List<string>();
                for (var folder = ParentFolder; folder is not null; folder = folder.ParentFolder)
                {
                    names.Insert(0, folder.Name);
                }

                return string.Join(" › ", names);
            }
        }

        /// <summary>A folder with those above it, without "My Inventory" itself.</summary>
        public string PathText => ParentFolder is { ParentFolder: not null } above ? $"{above.PathText} › {Name}" : Name;

        /// <summary>When the item came into the inventory, in local time.</summary>
        public string CreatedText => Item?.CreatedAt is { } seconds
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture)
            : string.Empty;

        /// <summary>Why a search that reads the items found this one, such as the line with the phrase.</summary>
        public string SearchNote
        {
            get => _searchNote;
            set
            {
                if (SetProperty(ref _searchNote, value))
                {
                    OnPropertyChanged(nameof(HasSearchNote));
                    OnPropertyChanged(nameof(SearchAccessibleName));
                }
            }
        }

        private string _searchNote = string.Empty;

        public bool HasSearchNote => SearchNote.Length > 0;

        public string SearchAccessibleName => $"{AccessibleName}, in {FolderPathText}, {CreatedText}{(HasSearchNote ? $", {SearchNote}" : string.Empty)}";

        /// <summary>True inside the Trash folder or for the Trash itself.</summary>
        public bool IsInTrash
        {
            get
            {
                for (var node = IsFolder ? this : ParentFolder; node is not null; node = node.ParentFolder)
                {
                    if (node.IsTrash)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>A folder the user keeps from being moved or deleted.</summary>
        public bool IsProtected => IsFolder && Owner?.IsProtectedFolder(this) == true;

        internal void NotifyProtectionChanged()
        {
            OnPropertyChanged(nameof(IsProtected));
            OnPropertyChanged(nameof(AccessibleName));
        }

        /// <summary>
        /// The favourite icon: a full star on favourites (InventoryFavoritesUseStar), a hollow star on closed folders
        /// holding one (InventoryFavoritesUseHollowStar).
        /// </summary>
        public string FavoriteMark
        {
            get
            {
                if (IsFavorite && Owner.FavoritesUseStar)
                {
                    return "★";
                }

                return IsFolder && _hasFavorites && _isExpanded == false && Owner.FavoritesUseHollowStar && IsInTrash == false
                    ? "☆"
                    : string.Empty;
            }
        }

        public bool HasFavoriteMark => FavoriteMark.Length > 0;

        /// <summary>InventoryFavoritesColorText: favourites draw in the favourite colour.</summary>
        public bool IsFavoriteHighlighted => IsFavorite && Owner.FavoritesColorText;

        internal void SetFavorite(bool favorite)
        {
            if (_isFavorite == favorite)
            {
                return;
            }

            _isFavorite = favorite;
            if (Item is { } item && item.Favorite != favorite)
            {
                Item = item with { Favorite = favorite };
                if (IsLink == false)
                {
                    ParentFolder?.ReplaceLoadedItem(Item);
                }
            }

            OnPropertyChanged(nameof(IsFavorite));
            NotifyFavoriteDisplayChanged();
            ParentFolder?.RefreshFavoriteState();
        }

        /// <summary>Keeps the folder's fetched item record in step with an edited row.</summary>
        internal void ReplaceLoadedItem(InventoryItem item)
        {
            var index = AllItems.FindIndex(existing => existing.Id == item.Id);
            if (index >= 0)
            {
                AllItems[index] = item;
            }
        }

        internal void NotifyFavoriteDisplayChanged()
        {
            OnPropertyChanged(nameof(FavoriteMark));
            OnPropertyChanged(nameof(HasFavoriteMark));
            OnPropertyChanged(nameof(IsFavoriteHighlighted));
        }

        /// <summary>
        /// Recomputes mHasFavorites from the loaded items and subfolders and propagates a change upward, stopping at
        /// the root (LLFolderViewFolder::onIdleUpdateFavorites). Items not fetched yet cannot count.
        /// </summary>
        internal void RefreshFavoriteState()
        {
            if (IsFolder == false)
            {
                return;
            }

            var has = false;
            if (IsRoot == false && IsTrash == false)
            {
                foreach (var item in AllItems)
                {
                    if (item.Favorite)
                    {
                        has = true;
                        break;
                    }
                }

                if (has == false)
                {
                    foreach (var folder in Subfolders)
                    {
                        if (folder._isFavorite || folder._hasFavorites)
                        {
                            has = true;
                            break;
                        }
                    }
                }
            }

            if (has == _hasFavorites)
            {
                return;
            }

            _hasFavorites = has;
            OnPropertyChanged(nameof(HasFavorites));
            NotifyFavoriteDisplayChanged();
            ParentFolder?.RefreshFavoriteState();
        }

        public bool IsLoaded
        {
            get => _isLoaded;
            private set
            {
                if (SetProperty(ref _isLoaded, value))
                {
                    NotifyCountsChanged();
                }
            }
        }

        /// <summary>The latest load of this folder's contents; done when none is running.</summary>
        public Task LoadTask { get; set; } = Task.CompletedTask;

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

        public string WornText => IsWorn == true
            ? string.IsNullOrWhiteSpace(_wornDetail) ? "Worn" : _wornDetail
            : string.Empty;
        public string Glyph => Kind switch
        {
            InventoryNodeKind.Folder => FolderGlyph,
            InventoryNodeKind.LoadMore or InventoryNodeKind.Placeholder => "…",
            _ when IsFolderLink => "▣",
            _ => GlyphForItem(Item),
        };

        public IBrush GlyphBrush => Kind switch
        {
            InventoryNodeKind.LoadMore or InventoryNodeKind.Placeholder => LoadMoreBrush,
            InventoryNodeKind.Folder => FolderBrushForType(PreferredType),
            _ => BrushForItem(Item),
        };

        /// <summary>The top-level My Inventory or Library root keeps the ordinary folder icon.</summary>
        public bool IsRoot => IsFolder == true && ParentId == Guid.Empty;

        /// <summary>
        /// System folders carry a distinct type glyph (clothing, objects, outfits, and so on);
        /// ordinary folders keep the plain folder glyph. AIS preferred-type values are not the
        /// legacy LLFolderType numbers for clothing and scripts, so they are mapped explicitly.
        /// </summary>
        private string FolderGlyph => IsRoot
            ? "▣"
            : PreferredType switch
            {
                0 => "T",
                1 => "♪",
                2 => "@",
                3 => "L",
                5 => "C",
                6 => "O",
                7 => "N",
                10 => "S",
                11 => "?",
                13 => "B",
                14 => "X",
                20 => "▶",
                21 => "G",
                23 => "★",
                46 => "W",
                47 => "◈",
                56 => "⚙",
                57 => "M",
                _ => "▣",
            };

        private static IBrush FolderBrushForType(int preferredType)
        {
            return preferredType switch
            {
                0 => TextureBrush,
                1 => GestureBrush,
                2 or 3 => OtherBrush,
                5 or 13 => ClothingBrush,
                6 => ObjectBrush,
                7 => NotecardBrush,
                10 => ScriptBrush,
                14 => TrashBrush,
                20 => GestureBrush,
                21 => GestureBrush,
                23 => FavoriteBrush,
                46 or 47 => OutfitBrush,
                56 or 57 => OtherBrush,
                _ => FolderBrush,
            };
        }

        /// <summary>The compact type glyph shared with the current-outfit list.</summary>
        public static string GlyphForItem(InventoryItem? item)
        {
            if (item?.AssetType is { } asset)
            {
                return asset switch
                {
                    7 => "N",
                    10 => "S",
                    6 => "O",
                    21 => "G",
                    5 or 13 => "C",
                    20 => "A",
                    0 => "T",
                    3 => "L",
                    1 => "♪",
                    2 => "@",
                    56 => "⚙",
                    57 => "M",
                    _ => "•",
                };
            }

            return item?.InventoryType switch
            {
                7 => "N",
                10 => "S",
                6 or 17 => "O",
                20 => "G",
                5 or 13 or 18 => "C",
                19 => "A",
                0 or 15 => "T",
                3 => "L",
                1 => "♪",
                2 => "@",
                25 => "⚙",
                26 => "M",
                _ => "•",
            };
        }

        /// <summary>The item-type colour shared with the current-outfit list.</summary>
        public static IBrush BrushForItem(InventoryItem? item)
        {
            if (item?.AssetType is { } asset)
            {
                return asset switch
                {
                    10 => ScriptBrush,
                    7 => NotecardBrush,
                    6 => ObjectBrush,
                    21 => GestureBrush,
                    5 or 13 => ClothingBrush,
                    0 => TextureBrush,
                    _ => OtherBrush,
                };
            }

            return item?.InventoryType switch
            {
                10 => ScriptBrush,
                7 => NotecardBrush,
                6 or 17 => ObjectBrush,
                20 => GestureBrush,
                5 or 13 or 18 => ClothingBrush,
                0 or 15 => TextureBrush,
                _ => OtherBrush,
            };
        }

        public int ItemPage => _itemPage;

        /// <summary>Items and links directly in this folder, plus those in every loaded descendant folder.</summary>
        public int RecursiveItemCount => AllItems.Count
            + AllLinks.Count
            + Subfolders.Sum(folder => folder.RecursiveItemCount);

        /// <summary>Subfolders in the loaded skeleton below this folder.</summary>
        public int RecursiveFolderCount => Subfolders.Count
            + Subfolders.Sum(folder => folder.RecursiveFolderCount);

        public string SecondaryText
        {
            get
            {
                if (Kind == InventoryNodeKind.Folder)
                {
                    var itemCount = RecursiveItemCount;
                    var folderCount = RecursiveFolderCount;
                    var folderWord = folderCount == 1 ? "folder" : "folders";
                    var itemWord = itemCount == 1 ? "item" : "items";
                    return IsLoaded == false && AllItems.Count == 0 && AllLinks.Count == 0
                        ? $"{folderCount} {folderWord}"
                        : $"{folderCount} {folderWord}, {itemCount} {itemWord}";
                }

                if (Kind == InventoryNodeKind.LoadMore)
                {
                    return "Load the next page";
                }

                if (Kind == InventoryNodeKind.Placeholder)
                {
                    return "Loading items…";
                }

                return IsWorn == true ? $"{KindText}, {WornText}" : KindText;
            }
        }

        public string KindText => Kind switch
        {
            InventoryNodeKind.Folder => "Folder",
            InventoryNodeKind.LoadMore => "Load more",
            InventoryNodeKind.Placeholder => "Loading",
            _ when IsFolderLink => "Folder link",
            _ when IsLink => $"Link to {InventoryText.AssetKind(Item?.AssetType, Item?.InventoryType)}",
            _ => InventoryText.AssetKind(Item?.AssetType, Item?.InventoryType),
        };

        public string AccessibleName => Kind switch
        {
            InventoryNodeKind.Folder => $"{Name}, folder, {RecursiveFolderCount} subfolders, {RecursiveItemCount} items{(IsProtected ? ", protected" : string.Empty)}",
            InventoryNodeKind.LoadMore or InventoryNodeKind.Placeholder => Name,
            _ => $"{Name}, {KindText}{(IsWorn == true ? $", {WornText}" : string.Empty)}{(HasPermissionTags ? $", {PermissionTagsText}" : string.Empty)}",
        };

        public bool IsTrash => IsFolder == true && PreferredType == 14;

        public bool IsLostAndFound => IsFolder == true && PreferredType == 16;

        /// <summary>AIS folder types below zero are ordinary folders; the rest are system folders.</summary>
        public bool IsSystemFolder => IsFolder == true && PreferredType >= 0;

        private int? AssetTypeHint => Item?.AssetType is { } asset ? asset : Item?.InventoryType;

        public bool IsNotecard => AssetTypeHint == 7;
        public bool IsScript => AssetTypeHint == 10;
        public bool IsObject => Item?.AssetType is { } asset
            ? asset == 6
            : Item?.InventoryType is 6 or 17;
        public bool IsWearable => Item?.AssetType is { } asset
            ? asset is 5 or 13 or 21
            : Item?.InventoryType is 18 or 20;
        public bool IsGesture => Item?.AssetType is { } asset
            ? asset == 21
            : Item?.InventoryType == 20;
        public bool IsAnimation => Item?.AssetType is { } asset
            ? asset == 20
            : Item?.InventoryType == 19;
        public bool IsTexture => Item?.AssetType is { } asset
            ? asset == 0
            : Item?.InventoryType is 0 or 15;
        public bool IsLandmark => AssetTypeHint == 3;
        public bool IsSound => AssetTypeHint == 1;
        public bool IsCallingCard => AssetTypeHint == 2;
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
            InventoryTreeNodeViewModel? parentFolder = null,
            int? version = null,
            bool favorite = false,
            Guid? thumbnailId = null)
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
                Version = version,
                _isFavorite = favorite,
                _folderThumbnailId = thumbnailId,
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
                _isFavorite = item.Favorite,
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

        private void NotifyCountsChanged()
        {
            OnPropertyChanged(nameof(RecursiveItemCount));
            OnPropertyChanged(nameof(RecursiveFolderCount));
            OnPropertyChanged(nameof(SecondaryText));
            OnPropertyChanged(nameof(AccessibleName));
            ParentFolder?.NotifyCountsChanged();
        }

        /// <summary>Detaches a moved or purged subfolder row.</summary>
        internal void RemoveSubfolder(InventoryTreeNodeViewModel folder)
        {
            if (Subfolders.Remove(folder) == false)
            {
                return;
            }

            RebuildChildren();
            NotifyCountsChanged();
            if (folder._isFavorite || folder._hasFavorites)
            {
                RefreshFavoriteState();
            }
        }

        public void AddSubfolder(InventoryTreeNodeViewModel folder)
        {
            if (Subfolders.Any(existing => existing.Id == folder.Id) == true)
            {
                return;
            }

            Subfolders.Add(folder);
            Subfolders.Sort(CompareSubfolders);
            RebuildChildren();
            NotifyCountsChanged();
            if (folder._isFavorite || folder._hasFavorites)
            {
                RefreshFavoriteState();
            }
        }

        /// <summary>
        /// At the inventory roots, system folders come first as one alphabetical group, followed
        /// by ordinary folders as a second alphabetical group. Deeper folders sort alphabetically.
        /// </summary>
        private int CompareSubfolders(InventoryTreeNodeViewModel left, InventoryTreeNodeViewModel right)
        {
            if (IsRoot == true)
            {
                var leftRank = left.IsSystemFolder == true ? 0 : 1;
                var rightRank = right.IsSystemFolder == true ? 0 : 1;
                if (leftRank != rightRank)
                {
                    return leftRank.CompareTo(rightRank);
                }
            }

            return string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
        }

        public void AddItems(
            IReadOnlyList<InventoryItem> items,
            IReadOnlyList<InventoryLink> links,
            int pageSize,
            bool reset)
        {
            var visible = InventoryPaging.NextVisibleCount(ItemNodes.Count, int.MaxValue, pageSize);
            if (reset == true)
            {
                // A folder read again keeps as many rows as were shown, and the same row objects for what did not change.
                visible = Math.Max(ItemNodes.Count, pageSize);
                AllItems.Clear();
                AllLinks.Clear();
                _itemPage = 0;
            }

            AllItems.AddRange(items);
            AllLinks.AddRange(links);
            IsLoaded = true;
            RefreshFavoriteState();
            ShowItemRows(visible);
            NotifyCountsChanged();
        }

        /// <summary>
        /// Shows the next page of item rows (sorted by name). Rows already shown keep their node, with its worn, favourite
        /// and thumbnail state; only rows shown for the first time are built, and they get their worn mark here. (Every
        /// row used to be rebuilt per page, which dropped the worn marks of all of them past the first page.)
        /// </summary>
        public void AppendItemPage(int pageSize)
        {
            ShowItemRows(InventoryPaging.NextVisibleCount(ItemNodes.Count, int.MaxValue, pageSize));
        }

        private void ShowItemRows(int count)
        {
            var sources = SortedItemRowSources();
            var take = Math.Min(count, sources.Count);
            Dictionary<(Guid, Guid), InventoryTreeNodeViewModel>? shown = null;
            if (ItemNodes.Count > 0)
            {
                shown = new Dictionary<(Guid, Guid), InventoryTreeNodeViewModel>(ItemNodes.Count);
                foreach (var node in ItemNodes)
                {
                    shown.TryAdd((node.TargetId, node.LinkId), node);
                }
            }

            ItemNodes.Clear();
            for (var index = 0; index < take; index++)
            {
                var source = sources[index];
                var key = (source.Item.Id, source.Link?.Id ?? Guid.Empty);
                if (shown is null || shown.Remove(key, out var node) == false || node.Item != source.Item)
                {
                    node = source.Link is { } link
                        ? ItemNode(Owner, source.Item, Source, isLink: true, link.Id, this, link.IsFolderLink, link.ParentId)
                        : ItemNode(Owner, source.Item, Source, isLink: false, Guid.Empty, parentFolder: this);
                    if (Owner is { } owner)
                    {
                        owner.ApplyWornMark(node);
                    }
                }

                ItemNodes.Add(node);
            }

            _itemPage++;
            RebuildChildren();
            OnPropertyChanged(nameof(SecondaryText));
        }

        private readonly record struct ItemRowSource(InventoryItem Item, InventoryLink? Link);

        private List<ItemRowSource> SortedItemRowSources()
        {
            var rows = new List<ItemRowSource>(AllItems.Count + AllLinks.Count);
            foreach (var item in AllItems)
            {
                rows.Add(new ItemRowSource(item, null));
            }

            foreach (var link in AllLinks)
            {
                var target = link.Item ?? new InventoryItem(
                    link.TargetId,
                    link.ParentId,
                    link.Name,
                    link.Description,
                    null,
                    null,
                    null);
                rows.Add(new ItemRowSource(target, link));
            }

            rows.Sort(static (left, right) => string.Compare(left.Item.Name, right.Item.Name, StringComparison.CurrentCultureIgnoreCase));
            return rows;
        }

        private void RebuildChildren()
        {
            var rows = new List<InventoryTreeNodeViewModel>(Subfolders.Count + ItemNodes.Count + 1);
            rows.AddRange(Subfolders);
            rows.AddRange(ItemNodes);
            if (HasMoreItems == true)
            {
                rows.Add(LoadMoreNode(Owner, this));
            }

            // TreeView only draws an expander when ItemsSource has a child. An unloaded folder with
            // no subfolders has not yet discovered its items, so keep one placeholder row until the
            // folder is loaded. This makes every folder expandable from the first view.
            if (IsLoaded == false && Subfolders.Count == 0 && ItemNodes.Count == 0 && HasMoreItems == false)
            {
                rows.Add(PlaceholderNode(Owner, this));
            }

            CollectionSync.Apply(Children, rows);

            OnPropertyChanged(nameof(HasMoreItems));
        }

        public void SetWorn(bool worn, string? detail = null)
        {
            IsWorn = worn;
            if (_wornDetail != detail)
            {
                _wornDetail = detail;
                OnPropertyChanged(nameof(WornText));
                OnPropertyChanged(nameof(SecondaryText));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }

        /// <summary>Puts the folder rows back in order after one was renamed.</summary>
        internal void ResortSubfolders()
        {
            Subfolders.Sort(CompareSubfolders);
            RebuildChildren();
        }

        public void ApplyRename(string name)
        {
            Name = name;
            OnPropertyChanged(nameof(SecondaryText));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public void RefreshWornState(IReadOnlySet<Guid> wornIds, IReadOnlyDictionary<Guid, string>? details = null)
        {
            if (IsItem == true)
            {
                SetWorn(wornIds.Contains(TargetId), details?.GetValueOrDefault(TargetId));
            }

            foreach (var child in Subfolders)
            {
                child.RefreshWornState(wornIds, details);
            }

            foreach (var child in ItemNodes)
            {
                if (child.IsItem == true)
                {
                    child.SetWorn(wornIds.Contains(child.TargetId), details?.GetValueOrDefault(child.TargetId));
                }
            }
        }
    }

    public sealed class OutfitEntryViewModel
    {
        public OutfitEntryViewModel(
            Guid linkId,
            Guid itemId,
            string name,
            string kindText,
            InventoryItem? item,
            string wornDetail = "",
            Guid attachmentObjectId = default,
            AttachmentPoint? attachmentPoint = null,
            OutfitLayer? layer = null)
        {
            LinkId = linkId;
            Layer = layer;
            ItemId = itemId;
            Name = name;
            KindText = kindText;
            Item = item;
            WornDetail = wornDetail;
            AttachmentObjectId = attachmentObjectId;
            AttachmentPoint = attachmentPoint;
        }

        public Guid LinkId { get; }

        /// <summary>Where clothing lies among that of its kind; null for anything else.</summary>
        public OutfitLayer? Layer { get; }
        public Guid ItemId { get; }
        public Guid AttachmentObjectId { get; }
        public AttachmentPoint? AttachmentPoint { get; }
        public bool HasAttachmentPoint => AttachmentPoint is not null;
        public bool IsDetachOnlyAttachment => AttachmentObjectId != Guid.Empty;
        public string Name { get; }
        public string KindText { get; }
        public string WornDetail { get; }
        public bool HasWornDetail => string.IsNullOrWhiteSpace(WornDetail) == false;
        public InventoryItem? Item { get; }
        public bool IsGesture => Item?.AssetType == 21 || Item?.InventoryType == 21;
        public bool IsAttachment => Item?.InventoryType is 6 or 17
            || Item?.AssetType == 6
            || AttachmentObjectId != Guid.Empty;
        public bool IsClothing => Item is not null && (Item.AssetType == 5 || Item.InventoryType == 5);
        public bool IsBodyPart => Item is not null
            && (Item.AssetType is 13 or 18 || Item.InventoryType is 13 or 18);
        public string Glyph => InventoryTreeNodeViewModel.GlyphForItem(Item);
        public IBrush GlyphBrush => InventoryTreeNodeViewModel.BrushForItem(Item);
        public string AccessibleName => string.IsNullOrWhiteSpace(WornDetail)
            ? $"{Name}, {KindText}"
            : $"{Name}, {KindText}, {WornDetail}";
    }
}
