using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    public static class InventoryText
    {
        public static string AttachmentPointName(AttachmentPoint point)
        {
            if (point == AttachmentPoint.Default)
            {
                return "the default point";
            }

            var name = point.ToString();
            return name.StartsWith("Hud", StringComparison.Ordinal)
                ? "HUD " + SplitPascal(name[3..])
                : SplitPascal(name);
        }

        public static string WearableLayerName(int layer)
        {
            return layer switch
            {
                0 => "shape",
                1 => "skin",
                2 => "hair",
                3 => "eyes",
                4 => "shirt",
                5 => "pants",
                6 => "shoes",
                7 => "socks",
                8 => "jacket",
                9 => "gloves",
                10 => "undershirt",
                11 => "underpants",
                12 => "skirt",
                13 => "alpha",
                14 => "tattoo",
                15 => "physics",
                16 => "universal",
                _ => $"layer {layer}",
            };
        }

        private static string SplitPascal(string value)
        {
            var builder = new System.Text.StringBuilder(value.Length + 4);
            foreach (var character in value)
            {
                if (char.IsUpper(character) && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(char.ToLowerInvariant(character));
            }

            return builder.ToString();
        }

        public static string AssetKind(int? assetType, int? inventoryType)
        {
            if (assetType is { } asset)
            {
                var kind = asset switch
                {
                    0 => "Texture",
                    1 => "Sound",
                    2 => "Calling card",
                    3 => "Landmark",
                    5 => "Clothing",
                    6 => "Object",
                    7 => "Notecard",
                    10 => "Script",
                    13 => "Body part",
                    20 => "Animation",
                    21 => "Gesture",
                    49 => "Mesh",
                    56 => "Settings",
                    57 => "Material",
                    _ => null,
                };
                if (kind is not null)
                {
                    return kind;
                }
            }

            if (inventoryType is { } inventory)
            {
                var kind = inventory switch
                {
                    0 or 15 => "Texture",
                    1 => "Sound",
                    2 => "Calling card",
                    3 => "Landmark",
                    5 or 18 => "Clothing",
                    6 or 17 => "Object",
                    7 => "Notecard",
                    10 => "Script",
                    13 => "Body part",
                    19 => "Animation",
                    20 => "Gesture",
                    22 => "Mesh",
                    25 => "Settings",
                    26 => "Material",
                    _ => null,
                };
                if (kind is not null)
                {
                    return kind;
                }
            }

            var type = assetType ?? inventoryType;
            return $"Item ({type?.ToString() ?? "unknown"})";
        }
    }

    public sealed record InventoryEditorRequest(Guid ItemId, string Name, EditorKind Kind, InventorySource Source);
    public sealed record InventoryPropertiesRequest(Guid ItemId, string Name, InventorySource Source);
    public sealed record InventoryItemOpenRequest(
        Guid ItemId,
        string Name,
        InventorySource Source,
        Guid? AssetId,
        int? AssetType,
        int? InventoryType)
    {
        /// <summary>The object the item is in, or null for one of the inventory.</summary>
        public ObjectItemTarget? InObject { get; init; }
    }

    /// <summary>
    /// Second Life style inventory: one tree containing folders and their items, lazy folder loading with
    /// paged item rows for huge inventories, and a Current Outfit tab with wear, replace, attach, and gesture state.
    /// </summary>
    public sealed partial class InventoryViewModel : ObservableObject, IDisposable
    {
        public const int ItemPageSize = 200;

        private sealed record OutfitAttachmentInfo(
            Guid ObjectId,
            Guid ItemId,
            string Name,
            AttachmentPoint Point,
            InventoryItem? Item);

        private sealed record InventoryClipboardEntry(
            InventorySource Source,
            Guid TargetId,
            string Name,
            bool IsFolder);

        private readonly MainViewModel _owner;
        private readonly InventoryFolderIndex _folderIndex = new();
        private readonly object _pendingFolderUpdateGate = new();
        private readonly HashSet<Guid> _pendingFolderUpdates = [];
        private bool _folderUpdateDrainPosted;
        private readonly HashSet<Guid> _wornItemIds = [];
        private InventoryFolder? _shownOutfit;
        private readonly Dictionary<Guid, string> _wornDetails = [];
        private InventoryTreeNodeViewModel? _selectedNode;
        private OutfitEntryViewModel? _selectedOutfitEntry;
        private IReadOnlyList<InventoryClipboardEntry> _clipboard = [];
        private IReadOnlyList<InventoryTreeNodeViewModel> _cutNodes = [];
        private Guid? _linkFilterTargetId;
        private bool _linkFilterTargetIsFolder;
        private string _linkFilterName = string.Empty;
        private int _linkFilterMatchCount;
        private string _status = "Loading inventory…";
        private string _outfitStatus = "Current outfit has not loaded yet.";
        private string _outfitFilterText = string.Empty;
        private int _filterMatches;
        private int _outfitTypeFilterIndex;
        private string _filterText = string.Empty;
        private int _typeFilterIndex;
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private bool _isOutfitBusy;

        public IReadOnlyList<string> TypeFilters { get; } =
        [
            "All types",
            "Folders",
            "Objects",
            "Clothing and body parts",
            "Notecards",
            "Scripts",
            "Gestures",
            "Animations",
            "Sounds",
            "Textures",
            "Landmarks",
            "Other items",
            "Materials",
            "Settings",
        ];

        public IReadOnlyList<string> OutfitTypeFilters { get; } =
        [
            "All types",
            "Attachments",
            "Clothing",
            "Body parts",
            "Gestures",
            "Other",
        ];

        public InventoryViewModel(MainViewModel owner)
        {
            _owner = owner;
            SelectedNodes.CollectionChanged += (_, _) => OnSelectedNodesChanged();
            RefreshCommand = new AsyncRelayCommand(InitializeAsync, () => !IsBusy, ReportError);
            NewFolderCommand = new AsyncRelayCommand(NewFolderAsync, () => IsFolderCreateDestination(SelectedFolderForCreate), ReportError);
            NewNotecardCommand = new AsyncRelayCommand(NewNotecardAsync, () => CanCreateInSelectedFolder, ReportError);
            NewScriptCommand = new AsyncRelayCommand(NewScriptAsync, () => CanCreateInSelectedFolder, ReportError);
            PurgeTrashCommand = new AsyncRelayCommand(PurgeTrashAsync, () => _owner.IsConnected && !IsBusy, ReportError);
            OpenSelectedCommand = new AsyncRelayCommand(OpenSelectedAsync, () => SelectedNode is not null, ReportError);
            WearSelectedCommand = new AsyncRelayCommand(WearSelectedAsync, CanWearSelected, ReportError);
            AddSelectedCommand = new AsyncRelayCommand(AddSelectedAsync, CanAddSelected, ReportError);
            AttachSelectedCommand = new AsyncRelayCommand(AttachSelectedAsync, CanAttachSelected, ReportError);
            CopyClipboardCommand = new RelayCommand(CopySelectionToClipboard, CanCopySelectionToClipboard);
            CutClipboardCommand = new RelayCommand(CutSelectionToClipboard, () => SelectionTargets().Any(IsCutTarget));
            PasteCommand = new AsyncRelayCommand(() => PasteAsync(asLink: false), () => CanPaste, ReportError);
            PasteLinkCommand = new AsyncRelayCommand(() => PasteAsync(asLink: true), () => CanPasteAsLink, ReportError);
            ClearLinkFilterCommand = new RelayCommand(() => ClearLinkFilter(), () => IsLinkFilterActive);
            FindOriginalCommand = new AsyncRelayCommand(FindOriginalSelectedAsync, () => SelectedNode is { IsLink: true }, ReportError);
            AddFavoriteCommand = new AsyncRelayCommand(() => SetSelectedFavoriteAsync(true), () => FavoriteTargets(true).Any(), ReportError);
            RemoveFavoriteCommand = new AsyncRelayCommand(() => SetSelectedFavoriteAsync(false), () => FavoriteTargets(false).Any(), ReportError);
            FindAllLinksCommand = new AsyncRelayCommand(FindAllLinksSelectedAsync, () => SelectedNode is { IsPlaceholder: false, IsLoadMore: false }, ReportError);
            RezSelectedCommand = new AsyncRelayCommand(RezSelectedAsync, () => SelectedNode is { IsItem: true, IsObject: true, Source: InventorySource.Personal or InventorySource.Library }, ReportError);
            CopyToInventoryCommand = new AsyncRelayCommand(CopyToInventoryAsync, CanCopyToInventory, ReportError);
            ToggleGestureSelectedCommand = new AsyncRelayCommand(ToggleGestureSelectedAsync, () => SelectedNode is { IsItem: true, IsGesture: true, Source: InventorySource.Personal }, ReportError);
            RenameSelectedCommand = new AsyncRelayCommand(RenameSelectedAsync, CanRenameSelected, ReportError);
            TrashSelectedCommand = new AsyncRelayCommand(TrashSelectedAsync, () => TrashTargets().Count > 0, ReportError);
            PurgeSelectedCommand = new AsyncRelayCommand(PurgeSelectedAsync, () => PurgeTargets().Count > 0, ReportError);
            RestoreSelectedCommand = new AsyncRelayCommand(RestoreSelectedAsync, () => RestoreTargets().Count > 0, ReportError);
            PurgeLostAndFoundCommand = new AsyncRelayCommand(PurgeLostAndFoundAsync, () => _owner.IsConnected && !IsBusy, ReportError);
            TakeOffSelectedCommand = new AsyncRelayCommand(TakeOffSelectedAsync, () => TakeOffTargets().Count > 0, ReportError);
            MoveSelectedCommand = new AsyncRelayCommand(MoveSelectedAsync, CanMoveSelected, ReportError);
            CopySelectedCommand = new AsyncRelayCommand(CopySelectedAsync, CanMoveSelected, ReportError);
            OfferSelectedCommand = new AsyncRelayCommand(OfferSelectedAsync, () => _owner.RlvAllowsGiving && RowsToGive().Count > 0, ReportError);
            LoadMoreSelectedCommand = new AsyncRelayCommand(LoadMoreSelectedAsync, () => SelectedNode is { IsLoadMore: true }, ReportError);
            PropertiesSelectedCommand = new AsyncRelayCommand(PropertiesSelectedAsync, () => SelectedNode is { IsItem: true }, ReportError);
            ExpandLoadedCommand = new RelayCommand(ExpandLoaded);
            CollapseAllCommand = new RelayCommand(CollapseAll);
            WearFolderReplaceCommand = new AsyncRelayCommand(WearFolderReplaceAsync, () => IsOutfitSource(SelectedNode), ReportError);
            WearFolderAddCommand = new AsyncRelayCommand(WearFolderAddAsync, () => IsOutfitSource(SelectedNode) && SelectedNode!.PreferredType != SavedOutfitFolderType, ReportError);
            TakeOffFolderCommand = new AsyncRelayCommand(TakeOffFolderAsync, () => CanTakeOffFolder(SelectedNode), ReportError);
            NewOutfitFolderCommand = new AsyncRelayCommand(NewOutfitFolderAsync, () => _owner.IsConnected, ReportError);
            SaveOutfitAsCommand = new AsyncRelayCommand(SaveOutfitAsAsync, () => _owner.IsConnected, ReportError);

            RefreshOutfitCommand = new AsyncRelayCommand(RefreshOutfitAsync, () => _owner.IsConnected && !IsOutfitBusy, ReportError);
            TakeOffOutfitCommand = new AsyncRelayCommand(TakeOffOutfitAsync, () => SelectedOutfitEntry is { } worn && !IsOutfitBusy
                && _owner.RlvOutfitLocks?.CanRemoveItem(worn.ItemId) != false, ReportError);
            ReplaceOutfitCommand = new AsyncRelayCommand(ReplaceOutfitAsync, () => SelectedOutfitEntry is { } worn && CanReplaceWithSelectedItem && !IsOutfitBusy
                && _owner.RlvOutfitLocks?.CanRemoveItem(worn.ItemId) != false, ReportError);
            MoveLayerOutCommand = new AsyncRelayCommand(() => MoveLayerAsync(1), () => CanMoveLayer(1), ReportError);
            MoveLayerInCommand = new AsyncRelayCommand(() => MoveLayerAsync(-1), () => CanMoveLayer(-1), ReportError);
            DeactivateOutfitGestureCommand = new AsyncRelayCommand(DeactivateOutfitGestureAsync, () => SelectedOutfitEntry?.IsGesture == true && !IsOutfitBusy, ReportError);
            _owner.InventoryCache.FolderUpdated += OnCacheFolderUpdated;
            _owner.InventoryCache.SyncCompleted += OnCacheSyncCompleted;
            _owner.InventoryFoldersChanged += OnInventoryFoldersChanged;
            _owner.ItemNotesChanged += OnItemNotesChanged;
            _searchTimer.Tick += (_, _) => RunSearch();
            _owner.RlvOutfitChanged += OnRlvOutfitChanged;
            _owner.CurrentOutfitChanged += OnCurrentOutfitChanged;
            _owner.RlvOutfitLocksChanged += OnRlvOutfitLocksChanged;
            // Any change to the root set invalidates the folder lookup; it is rebuilt on the next miss.
            Roots.CollectionChanged += (_, _) => _folderIndex.Clear();
        }

        public ObservableCollection<InventoryTreeNodeViewModel> Roots { get; } = [];
        public ObservableCollection<OutfitEntryViewModel> CurrentOutfit { get; } = [];
        public ObservableCollection<OutfitEntryViewModel> FilteredCurrentOutfit { get; } = [];

        public InventoryTreeNodeViewModel? SelectedNode
        {
            get => _selectedNode;
            set
            {
                if (SetProperty(ref _selectedNode, value))
                {
                    if (value is { IsFolder: true, IsExpanded: true } and { IsLoaded: false })
                    {
                        EnsureFolderLoaded(value);
                    }

                    OnPropertyChanged(nameof(HasSelection));
                    OnPropertyChanged(nameof(SelectedSummary));
                    OnPropertyChanged(nameof(CanCreateInSelectedFolder));
                    OnPropertyChanged(nameof(IsSelectedSavedOutfit));
                    OnPropertyChanged(nameof(CanReplaceWithSelectedItem));
                    RaiseNodeCommands();
                    RaiseClipboardCommands();
                }
            }
        }

        public OutfitEntryViewModel? SelectedOutfitEntry
        {
            get => _selectedOutfitEntry;
            set
            {
                if (SetProperty(ref _selectedOutfitEntry, value))
                {
                    OnPropertyChanged(nameof(SelectedOutfitSummary));
                    OnPropertyChanged(nameof(HasSelectedOutfitEntry));
                    RaiseOutfitCommands();
                }
            }
        }

        public bool HasSelection => SelectedNode is not null;
        public bool HasSelectedOutfitEntry => SelectedOutfitEntry is not null;

        public string SelectedSummary => HasMultipleSelection
            ? $"{SelectionTargets().Count} items selected."
            : SelectedNode is null
            ? "No item selected."
            : $"{SelectedNode.Name}. {SelectedNode.KindText}.{(SelectedNode.IsWorn == true ? " Worn." : string.Empty)} {SelectedNode.Description}";

        public string SelectedOutfitSummary => SelectedOutfitEntry is null
            ? "Select a worn item to take it off or replace it."
            : string.IsNullOrWhiteSpace(SelectedOutfitEntry.WornDetail)
                ? $"{SelectedOutfitEntry.Name}. {SelectedOutfitEntry.KindText}."
                : $"{SelectedOutfitEntry.Name}. {SelectedOutfitEntry.KindText}, {SelectedOutfitEntry.WornDetail}.";

        public bool CanCreateInSelectedFolder => IsCreateDestination(SelectedFolderForCreate);

        public bool IsSelectedSavedOutfit => SelectedNode is
        {
            IsFolder: true,
            Source: InventorySource.Personal,
            PreferredType: 47,
        };

        public bool CanReplaceWithSelectedItem => SelectedOutfitEntry is { IsDetachOnlyAttachment: false }
            && SelectedNode is { IsItem: true, IsLink: false, IsFolderLink: false, Source: InventorySource.Personal };

        private InventoryTreeNodeViewModel? SelectedFolderForCreate => SelectedNode switch
        {
            { IsFolder: true } folder => folder,
            { IsItem: true } item => item.ParentFolder,
            _ => null,
        };

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string OutfitStatus
        {
            get => _outfitStatus;
            private set => SetProperty(ref _outfitStatus, value);
        }

        public string OutfitFilterText
        {
            get => _outfitFilterText;
            set
            {
                if (SetProperty(ref _outfitFilterText, value))
                {
                    ApplyOutfitFilter();
                }
            }
        }

        public int OutfitTypeFilterIndex
        {
            get => _outfitTypeFilterIndex;
            set
            {
                if (SetProperty(ref _outfitTypeFilterIndex, Math.Clamp(value, 0, OutfitTypeFilters.Count - 1)))
                {
                    ApplyOutfitFilter();
                }
            }
        }

        public bool HasOutfitFilter => OutfitFilterText.Trim().Length > 0 || OutfitTypeFilterIndex > 0;

        public string OutfitFilterStatus
        {
            get
            {
                var text = OutfitFilterText.Trim();
                var type = OutfitTypeFilterIndex > 0 ? OutfitTypeFilters[OutfitTypeFilterIndex] : string.Empty;
                if (text.Length > 0 && type.Length > 0)
                {
                    return $"Showing {FilteredCurrentOutfit.Count} of {CurrentOutfit.Count} worn items matching \"{text}\" and {type}.";
                }

                if (text.Length > 0)
                {
                    return $"Showing {FilteredCurrentOutfit.Count} of {CurrentOutfit.Count} worn items matching \"{text}\".";
                }

                if (type.Length > 0)
                {
                    return $"Showing {FilteredCurrentOutfit.Count} of {CurrentOutfit.Count} worn items of type {type}.";
                }

                return $"Showing all {CurrentOutfit.Count} worn items.";
            }
        }

        public string FilterText
        {
            get => _filterText;
            set
            {
                if (SetProperty(ref _filterText, value))
                {
                    ApplyFilter();
                    OnPropertyChanged(nameof(HasFilter));
                    OnPropertyChanged(nameof(FilterStatus));
                }
            }
        }

        public int TypeFilterIndex
        {
            get => _typeFilterIndex;
            set
            {
                if (SetProperty(ref _typeFilterIndex, Math.Clamp(value, 0, TypeFilters.Count - 1)))
                {
                    ApplyFilter();
                    OnPropertyChanged(nameof(HasFilter));
                    OnPropertyChanged(nameof(FilterStatus));
                }
            }
        }

        public bool HasFilter => FilterText.Trim().Length > 0 || TypeFilterIndex > 0 || IsLinkFilterActive;

        public string FilterStatus
        {
            get
            {
                if (IsLinkFilterActive)
                {
                    return LinkFilterStatus;
                }

                var text = FilterText.Trim();
                return text.Length > 0 || TypeFilterIndex > 0
                    ? DescribeFilter(_filterMatches, text, TypeFilterIndex > 0 ? TypeFilters[TypeFilterIndex] : string.Empty)
                    : string.Empty;
            }
        }

        /// <summary>How much the filter found, and that it knows only the folders that were opened.</summary>
        internal static string DescribeFilter(int found, string text, string type)
        {
            var what = (text.Length > 0, type.Length > 0) switch
            {
                (true, true) => $"with \"{text}\" ({type})",
                (true, false) => $"with \"{text}\"",
                _ => $"of the kind {type}",
            };
            return $"{(found == 0 ? "Nothing" : $"{found:N0} found")} {what} in the folders opened so far. The Search tab looks in all of them.";
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => ErrorMessage.Length > 0;

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    RefreshCommand.RaiseCanExecuteChanged();
                    PurgeTrashCommand.RaiseCanExecuteChanged();
                    PurgeLostAndFoundCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool IsOutfitBusy
        {
            get => _isOutfitBusy;
            private set
            {
                if (SetProperty(ref _isOutfitBusy, value))
                {
                    RefreshOutfitCommand.RaiseCanExecuteChanged();
                    RaiseOutfitCommands();
                }
            }
        }

        public AsyncRelayCommand RefreshCommand { get; }
        public AsyncRelayCommand NewFolderCommand { get; }
        public AsyncRelayCommand NewNotecardCommand { get; }
        public AsyncRelayCommand NewScriptCommand { get; }
        public AsyncRelayCommand PurgeTrashCommand { get; }
        public AsyncRelayCommand OpenSelectedCommand { get; }
        public AsyncRelayCommand WearSelectedCommand { get; }
        public AsyncRelayCommand AddSelectedCommand { get; }
        public AsyncRelayCommand AttachSelectedCommand { get; }
        public RelayCommand CopyClipboardCommand { get; }

        /// <summary>LLFolderView::cut (llfolderview.cpp:990): the next paste moves the rows instead of copying them.</summary>
        public RelayCommand CutClipboardCommand { get; }

        public bool IsClipboardCut => _cutNodes.Count > 0;
        public AsyncRelayCommand PasteCommand { get; }
        public AsyncRelayCommand PasteLinkCommand { get; }
        public RelayCommand ClearLinkFilterCommand { get; }
        public AsyncRelayCommand FindOriginalCommand { get; }
        public AsyncRelayCommand AddFavoriteCommand { get; }
        public AsyncRelayCommand RemoveFavoriteCommand { get; }

        /// <summary>InventoryFavoritesUseStar (official default on).</summary>
        public bool FavoritesUseStar => _owner.Settings.InventoryFavoritesUseStar;

        /// <summary>InventoryFavoritesUseHollowStar (official default on).</summary>
        public bool FavoritesUseHollowStar => _owner.Settings.InventoryFavoritesUseHollowStar;

        /// <summary>InventoryFavoritesColorText (official default on).</summary>
        public bool FavoritesColorText => _owner.Settings.InventoryFavoritesColorText;

        /// <summary>Re-reads the favourite display settings on every realised row.</summary>
        public void RefreshFavoriteDisplay()
        {
            foreach (var root in Roots)
            {
                RefreshFavoriteDisplay(root);
            }
        }

        private static void RefreshFavoriteDisplay(InventoryTreeNodeViewModel node)
        {
            node.NotifyFavoriteDisplayChanged();
            foreach (var child in node.Children)
            {
                RefreshFavoriteDisplay(child);
            }
        }

        /// <summary>
        /// The Add to / Remove from Favorites rules (LLFolderBridge/LLItemBridge::buildContextMenu): personal objects
        /// outside the Trash, never the root; a link toggles its original.
        /// </summary>
        public static bool CanSetFavorite(InventoryTreeNodeViewModel? node, bool favorite)
        {
            if (node is null || node.Source != InventorySource.Personal || node.IsFolderLink
                || (node.IsFolder == false && node.IsItem == false))
            {
                return false;
            }

            return favorite
                ? node.IsFavorite == false && node.IsRoot == false && node.IsInTrash == false
                : node.IsFavorite;
        }

        /// <summary>
        /// The rows a command acts on: the whole multi-selection when the focused row belongs to it
        /// (LLFolderView::getSelectionList), otherwise the focused row.
        /// </summary>
        public IReadOnlyList<InventoryTreeNodeViewModel> SelectionTargets() => ResolveTargets(SelectedSet, SelectedNode);

        public static IReadOnlyList<InventoryTreeNodeViewModel> ResolveTargets(
            IReadOnlyList<InventoryTreeNodeViewModel> set,
            InventoryTreeNodeViewModel? focused)
        {
            if (set.Count > 1 && (focused is null || set.Contains(focused)))
            {
                return set;
            }

            return focused is { IsPlaceholder: false, IsLoadMore: false } node ? [node] : [];
        }

        /// <summary>The tree's selected rows (TreeView.SelectedItems), real rows only.</summary>
        public ObservableCollection<object> SelectedNodes { get; } = [];

        public IReadOnlyList<InventoryTreeNodeViewModel> SelectedSet => SelectedNodes
            .OfType<InventoryTreeNodeViewModel>()
            .Where(node => node.IsPlaceholder == false && node.IsLoadMore == false)
            .ToList();

        public bool HasMultipleSelection => SelectionTargets().Count > 1;

        private void OnSelectedNodesChanged()
        {
            OnPropertyChanged(nameof(HasMultipleSelection));
            OnPropertyChanged(nameof(SelectedSummary));
            AddFavoriteCommand.RaiseCanExecuteChanged();
            RemoveFavoriteCommand.RaiseCanExecuteChanged();
            TrashSelectedCommand.RaiseCanExecuteChanged();
            RenameSelectedCommand.RaiseCanExecuteChanged();
            PurgeSelectedCommand.RaiseCanExecuteChanged();
            RestoreSelectedCommand.RaiseCanExecuteChanged();
            CopyClipboardCommand.RaiseCanExecuteChanged();
            CutClipboardCommand.RaiseCanExecuteChanged();
            TakeOffSelectedCommand.RaiseCanExecuteChanged();
            WearSelectedCommand.RaiseCanExecuteChanged();
            AddSelectedCommand.RaiseCanExecuteChanged();
        }

        /// <summary>Worn personal rows except body parts, which can only be replaced (LLWearableBridge::canRemoveFromAvatar).</summary>
        public IReadOnlyList<InventoryTreeNodeViewModel> TakeOffTargets() =>
            SelectionTargets().Where(IsTakeOffTarget).Where(node => _owner.RlvOutfitLocks?.CanRemoveItem(node.TargetId) != false).ToList();

        public static bool IsTakeOffTarget(InventoryTreeNodeViewModel node) =>
            node is { IsItem: true, IsWorn: true, IsFolderLink: false, Source: InventorySource.Personal } && node.Item?.AssetType != 13;

        private async Task TakeOffSelectedAsync()
        {
            var targets = TakeOffTargets();
            if (_owner.Client is not { } client || targets.Count == 0)
            {
                return;
            }

            // One COF rewrite for all link-backed entries and one detach message for all attachment objects, instead of a
            // bake request per row.
            var itemIds = targets.Select(node => node.TargetId).ToHashSet();
            var entries = CurrentOutfit.Where(entry => itemIds.Contains(entry.ItemId)).ToList();
            var attachmentObjects = entries.Where(entry => entry.AttachmentObjectId != Guid.Empty).Select(entry => entry.AttachmentObjectId).ToList();
            var linkedItems = entries.Where(entry => entry.AttachmentObjectId == Guid.Empty).Select(entry => entry.ItemId).ToHashSet();
            foreach (var observed in client.Objects.GetObserved())
            {
                if (observed.AttachmentState is > 0 && itemIds.Contains(observed.AttachmentItemId)
                    && entries.Any(entry => entry.ItemId == observed.AttachmentItemId) == false)
                {
                    attachmentObjects.Add(observed.Id);
                }
            }

            try
            {
                if (attachmentObjects.Count > 0)
                {
                    await client.Objects.DetachAttachmentsAsync(attachmentObjects, _owner.SessionToken).ConfigureAwait(true);
                    foreach (var objectId in attachmentObjects)
                    {
                        await WaitForAttachmentRemovalAsync(client, objectId, _owner.SessionToken).ConfigureAwait(true);
                    }
                }

                if (linkedItems.Count > 0)
                {
                    var result = await client.Appearance.RemoveItemsAsync(linkedItems, _owner.SessionToken).ConfigureAwait(true);
                    await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                }
                else
                {
                    await RefreshOutfitAsync().ConfigureAwait(true);
                }

                Status = targets.Count == 1 ? $"Took off {targets[0].Name}." : $"Took off {targets.Count} items.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Wear/Add for a multi-selection (wear_multiple, llinventorybridge.cpp): clothing and body parts in one COF rewrite,
        /// objects attached in turn (only the first replaces when wearing), gestures activated; Library rows keep their
        /// copy-then-wear path one by one.
        /// </summary>
        private async Task WearTargetsAsync(IReadOnlyList<InventoryTreeNodeViewModel> targets, bool replace)
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            var wearables = targets.Where(node => node is { Source: InventorySource.Personal, IsWearable: true, IsGesture: false }).Select(node => node.TargetId).ToList();
            var objects = targets.Where(node => node is { Source: InventorySource.Personal, IsObject: true }).ToList();
            var gestures = targets.Where(node => node is { Source: InventorySource.Personal, IsGesture: true }).ToList();
            var library = targets.Where(node => node.Source == InventorySource.Library).ToList();
            try
            {
                OutfitChangeResult? outfit = null;
                if (wearables.Count > 0)
                {
                    outfit = await client.Appearance.AddItemsAsync(wearables, replace, _owner.SessionToken).ConfigureAwait(true);
                }

                for (var index = 0; index < objects.Count; index++)
                {
                    await client.Appearance
                        .AttachItemAsync(objects[index].TargetId, AttachmentPoint.Default, add: replace == false || index > 0, _owner.SessionToken)
                        .ConfigureAwait(true);
                }

                foreach (var gesture in gestures)
                {
                    outfit = await client.Appearance.SetGestureActiveAsync(gesture.TargetId, true, _owner.SessionToken).ConfigureAwait(true);
                }

                if (outfit is not null && objects.Count == 0)
                {
                    await ApplyOutfitWithResolutionAsync(outfit.CurrentOutfit).ConfigureAwait(true);
                }
                else
                {
                    await RefreshOutfitAsync().ConfigureAwait(true);
                }

                Status = $"{(replace ? "Wearing" : "Added")} {Counted.Of(wearables.Count + objects.Count + gestures.Count, "item")}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }

            foreach (var node in library)
            {
                await WearNodeAsync(node, replace).ConfigureAwait(true);
            }
        }

        private IEnumerable<InventoryTreeNodeViewModel> FavoriteTargets(bool favorite) =>
            SelectionTargets().Where(node => CanSetFavorite(node, favorite));

        private async Task SetSelectedFavoriteAsync(bool favorite)
        {
            // Materialised first: each change re-raises the selection-dependent state.
            foreach (var node in FavoriteTargets(favorite).ToArray())
            {
                await SetFavoriteAsync(node, favorite).ConfigureAwait(true);
            }
        }

        /// <summary>Personal items and links in the selection; folders keep their own delete path.</summary>
        public IReadOnlyList<InventoryTreeNodeViewModel> TrashTargets() => SelectionTargets().Where(IsTrashTarget).ToList();

        /// <summary>
        /// Personal items, links and unprotected folders outside Trash (LLFolderBridge::isItemRemovable: protected system
        /// folders and the root never go to Trash).
        /// </summary>
        public static bool IsTrashTarget(InventoryTreeNodeViewModel node) =>
            node.Source == InventorySource.Personal && node.IsInTrash == false && IsKeptInPlace(node) == false
            && (node.IsItem || (node.IsFolder && node.IsRoot == false && IsProtectedFolderType(node.PreferredType) == false));

        /// <summary>Rows already inside Trash (not the Trash itself): Purge deletes them permanently.</summary>
        public IReadOnlyList<InventoryTreeNodeViewModel> PurgeTargets() => SelectionTargets().Where(IsPurgeTarget).ToList();

        public static bool IsPurgeTarget(InventoryTreeNodeViewModel node) =>
            node.Source == InventorySource.Personal && node.IsInTrash && node.IsTrash == false && (node.IsItem || node.IsFolder);

        public AsyncRelayCommand PurgeSelectedCommand { get; }

        private async Task PurgeSelectedAsync()
        {
            var targets = PurgeTargets();
            if (_owner.Client is not { } client || _owner.ConfirmAsync is null || targets.Count == 0)
            {
                return;
            }

            // Rows below a purged folder in the same set go with it.
            var folderIds = targets.Where(node => node.IsFolder).Select(node => node.Id).ToHashSet();
            targets = targets.Where(node => HasAncestorIn(node, folderIds) == false).ToList();
            var confirmed = await _owner.ConfirmAsync(
                targets.Count == 1 ? $"Permanently delete {targets[0].Name}?" : $"Permanently delete {targets.Count} items?",
                "Purged items cannot be recovered.").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            var purged = 0;
            var parents = new List<InventoryTreeNodeViewModel>();
            var next = RowAfter(targets)?.Id;
            try
            {
                foreach (var node in targets)
                {
                    if (node.IsFolder)
                    {
                        await client.Inventory.DeleteTrashedFolderAsync(node.Id, _owner.SessionToken).ConfigureAwait(true);
                        RemoveFolderNode(node);
                    }
                    else
                    {
                        await client.Inventory.DeleteTrashedItemAsync(node.Id, _owner.SessionToken).ConfigureAwait(true);
                    }

                    purged++;
                    if (node.ParentFolder is { } parent && parents.Contains(parent) == false)
                    {
                        parents.Add(parent);
                    }
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }

            if (purged > 0)
            {
                var status = targets.Count == 1 ? $"Purged {targets[0].Name}." : $"Purged {purged} of {targets.Count} items.";
                SelectedNodes.Clear();
                if (parents.Count > 0)
                {
                    SelectedNode = parents[0];
                }

                foreach (var parent in parents)
                {
                    await ReloadFolderAsync(parent).ConfigureAwait(true);
                }

                SelectNext(next, parents);
                Status = status;
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
        }

        /// <summary>Chooses the row next to those that are gone, unless the user has chosen something else meanwhile.</summary>
        private void SelectNext(Guid? next, List<InventoryTreeNodeViewModel> parents)
        {
            if (next is not null && parents.Count > 0 && ReferenceEquals(SelectedNode, parents[0])
                && parents[0].Children.FirstOrDefault(row => row.Id == next) is { } neighbour)
            {
                SelectedNode = neighbour;
            }
        }

        /// <summary>Trashed items and folders Restore Item can move back (links excluded: Trash removes them outright).</summary>
        public IReadOnlyList<InventoryTreeNodeViewModel> RestoreTargets() =>
            SelectionTargets().Where(node => IsPurgeTarget(node) && node.IsLink == false && node.IsFolderLink == false).ToList();

        public AsyncRelayCommand RestoreSelectedCommand { get; }

        /// <summary>
        /// The system folder Restore Item sends a row to. An item goes to the folder for its asset type, and a snapshot to the
        /// Photo Album (LLItemBridge::restoreItem, llinventorybridge.cpp:1955-1969; assetTypeToFolderType is the identity,
        /// llfoldertype.cpp:209-216). A folder's type is AT_CATEGORY, which maps to FT_ROOT_INVENTORY, so it goes to the root
        /// (LLFolderBridge::restoreItem, :3886-3897). A missing system folder also falls back to the root.
        /// </summary>
        public static int RestoreFolderType(InventoryTreeNodeViewModel node)
        {
            if (node.IsFolder)
            {
                return RootFolderType;
            }

            return RestoreFolderType(node.Item?.AssetType, node.Item?.InventoryType);
        }

        internal static int RestoreFolderType(int? assetType, int? inventoryType) => inventoryType == SnapshotInventoryType ? SnapshotFolderType : assetType ?? RootFolderType;

        private const int RootFolderType = 8;
        private const int SnapshotInventoryType = 15;
        private const int SnapshotFolderType = 15;
        private const int LostAndFoundFolderType = 16;

        private InventoryTreeNodeViewModel? FindRestoreDestination(InventoryTreeNodeViewModel node)
        {
            if (Roots.FirstOrDefault(root => root.Source == InventorySource.Personal) is not { } root)
            {
                return null;
            }

            var type = RestoreFolderType(node);
            return type == RootFolderType || type == 14
                ? root
                : root.Subfolders.FirstOrDefault(folder => folder.PreferredType == type) ?? root;
        }

        private async Task RestoreSelectedAsync()
        {
            var targets = RestoreTargets();
            if (_owner.Client is not { } client || targets.Count == 0)
            {
                return;
            }

            // Rows below a restored folder in the same set travel with it.
            var folderIds = targets.Where(node => node.IsFolder).Select(node => node.Id).ToHashSet();
            targets = targets.Where(node => HasAncestorIn(node, folderIds) == false).ToList();
            var restored = 0;
            var touched = new List<InventoryTreeNodeViewModel>();
            string? lastDestination = null;
            try
            {
                foreach (var node in targets)
                {
                    if (FindRestoreDestination(node) is not { } destination)
                    {
                        continue;
                    }

                    var parent = node.ParentFolder;
                    if (node.IsFolder)
                    {
                        // Do not restamp children on restore.
                        await client.Inventory.MoveFolderAsync(node.Id, destination.Id, stamp: false, _owner.SessionToken).ConfigureAwait(true);
                        MoveFolderNode(node, destination);
                    }
                    else
                    {
                        // MoveInventoryItem restamps only when the destination is Trash.
                        await client.Inventory.MoveItemAsync(node.Id, destination.Id, _owner.SessionToken).ConfigureAwait(true);
                    }

                    restored++;
                    lastDestination = destination.Name;
                    foreach (var folder in new[] { parent, destination })
                    {
                        if (folder is not null && touched.Contains(folder) == false)
                        {
                            touched.Add(folder);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }

            if (restored > 0)
            {
                var status = targets.Count == 1 ? $"Restored {targets[0].Name} to {lastDestination}." : $"Restored {restored} of {targets.Count} items.";
                SelectedNodes.Clear();
                SelectedNode = touched[0];
                foreach (var folder in touched)
                {
                    if (folder.IsLoaded == true)
                    {
                        await ReloadFolderAsync(folder).ConfigureAwait(true);
                    }
                }

                Status = status;
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
        }

        public AsyncRelayCommand PurgeLostAndFoundCommand { get; }

        /// <summary>Inventory.EmptyLostAndFound with the ConfirmEmptyLostAndFound question (llinventorypanel.cpp:184).</summary>
        private async Task PurgeLostAndFoundAsync()
        {
            if (_owner.Client is not { } client || _owner.ConfirmAsync is null)
            {
                return;
            }

            var folder = Roots.FirstOrDefault(root => root.Source == InventorySource.Personal)?
                .Subfolders.FirstOrDefault(child => child.PreferredType == LostAndFoundFolderType);
            if (folder is null)
            {
                Status = "The Lost And Found folder was not found.";
                return;
            }

            var confirmed = await _owner.ConfirmAsync(
                "Empty Lost And Found?",
                "Are you sure you want to permanently delete the contents of your Lost And Found folder?").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Inventory.PurgeLostAndFoundAsync(_owner.SessionToken).ConfigureAwait(true);
                foreach (var child in folder.Subfolders.ToArray())
                {
                    RemoveFolderNode(child);
                }

                Status = "Lost And Found emptied.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                if (folder.IsLoaded == true)
                {
                    await ReloadFolderAsync(folder).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private static bool HasAncestorIn(InventoryTreeNodeViewModel node, HashSet<Guid> folderIds)
        {
            for (var parent = node.ParentFolder; parent is not null; parent = parent.ParentFolder)
            {
                if (folderIds.Contains(parent.Id))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>LLFloaterChangeItemThumbnail targets: personal items and non-root folders, at most 50.</summary>
        public IReadOnlyList<InventoryTreeNodeViewModel> ThumbnailTargets() => SelectionTargets().Where(IsThumbnailTarget).ToList();

        public static bool IsThumbnailTarget(InventoryTreeNodeViewModel node) =>
            node.Source == InventorySource.Personal && (node.IsItem || (node.IsFolder && node.IsRoot == false && node.IsFolderLink == false));

        /// <summary>set_favorite (llinventoryfunctions.cpp:2555-2575): the AIS favourite flag on the item or folder.</summary>
        public async Task<bool> SetFavoriteAsync(InventoryTreeNodeViewModel node, bool favorite)
        {
            if (_owner.Client is not { } client || CanSetFavorite(node, favorite) == false)
            {
                return false;
            }

            var targetId = node.IsFolder ? node.Id : node.TargetId;
            bool confirmed;
            if (node.IsFolder)
            {
                confirmed = (await client.Inventory.UpdateFolderFavoriteAsync(targetId, favorite, _owner.SessionToken).ConfigureAwait(true)).Favorite;
            }
            else
            {
                confirmed = (await client.Inventory.UpdateObjectFavoriteAsync(targetId, favorite, _owner.SessionToken).ConfigureAwait(true)).Favorite;
            }

            foreach (var root in Roots)
            {
                ApplyFavorite(root, targetId, confirmed);
            }

            AddFavoriteCommand.RaiseCanExecuteChanged();
            RemoveFavoriteCommand.RaiseCanExecuteChanged();
            Status = confirmed ? $"Added {node.Name} to Favorites." : $"Removed {node.Name} from Favorites.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            DiagnosticsHub.Record("inventory-favorite", Status, new { id = targetId, favorite = confirmed, folder = node.IsFolder });
            return confirmed == favorite;
        }

        /// <summary>Diagnostics (IN4): a plain throwaway folder inside Notecards, loaded and expanded.</summary>
        internal async Task<Guid?> CreateDropProbeFolderAsync()
        {
            if (_owner.Client is not { } client
                || Roots.FirstOrDefault(root => root.Source == InventorySource.Personal) is not { } root
                || root.Subfolders.FirstOrDefault(folder => folder.PreferredType == 7) is not { } notecards)
            {
                return null;
            }

            var stamp = TrueTime.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var created = await client.Inventory.CreateFolderAsync(notecards.Id, $"LibFopSLop drop probe {stamp}", _owner.SessionToken).ConfigureAwait(true);
            AddSubfolderIndexed(notecards, InventoryTreeNodeViewModel.Folder(
                this, created.Id, notecards.Id, created.Name, notecards.Source, created.PreferredType, notecards, created.Version));
            notecards.IsExpanded = true;
            ApplyFilter();
            return created.Id;
        }

        /// <summary>
        /// Diagnostics (IN5): drops the current selection set on a folder through the drag rules; null targets the Current
        /// Outfit folder. Returns the accept result (null refused, true copy/wear, false move).
        /// </summary>
        internal async Task<bool?> DropSelectionForDiagnosticsAsync(Guid? folderId)
        {
            var dragged = SelectionTargets();
            InventoryTreeNodeViewModel? destination;
            if (folderId is { } id)
            {
                destination = await RevealForDiagnosticsAsync(id, isFolder: true).ConfigureAwait(true) ? SelectedNode : null;
            }
            else
            {
                destination = Roots.FirstOrDefault(root => root.Source == InventorySource.Personal)?
                    .Subfolders.FirstOrDefault(folder => folder.PreferredType == CurrentOutfitFolderType);
            }

            var effect = DropEffect(dragged, destination);
            if (effect is not null && destination is not null)
            {
                await DropAsync(dragged, destination).ConfigureAwait(true);
            }

            return effect;
        }

        /// <summary>Diagnostics: selects exactly one folder row (revealing it first).</summary>
        internal async Task<bool> SelectFolderForDiagnosticsAsync(Guid folderId)
        {
            if (await RevealForDiagnosticsAsync(folderId, isFolder: true).ConfigureAwait(true) == false || SelectedNode is not { } node)
            {
                return false;
            }

            SelectedNodes.Clear();
            SelectedNodes.Add(node);
            return true;
        }

        /// <summary>Diagnostics (IN2): makes the loaded rows for these item ids the tree's selection set.</summary>
        internal void SelectForDiagnostics(IReadOnlyCollection<Guid> itemIds)
        {
            var found = new List<InventoryTreeNodeViewModel>();
            foreach (var root in Roots)
            {
                CollectItemRows(root, itemIds, found);
            }

            found.AddRange(itemIds.Select(FindFolder).OfType<InventoryTreeNodeViewModel>());
            SelectedNodes.Clear();
            if (found.Count > 0)
            {
                SelectedNode = found[0];
                SelectedNodes.Clear();
            }

            foreach (var node in found)
            {
                SelectedNodes.Add(node);
            }
        }

        private static void CollectItemRows(InventoryTreeNodeViewModel node, IReadOnlyCollection<Guid> itemIds, List<InventoryTreeNodeViewModel> found)
        {
            // A link by its own id: the target has the row that goes by the target's id
            if (node.IsItem && itemIds.Contains(node.IsLink ? node.Id : node.TargetId))
            {
                found.Add(node);
            }

            foreach (var folder in node.Subfolders)
            {
                CollectItemRows(folder, itemIds, found);
            }

            foreach (var item in node.ItemNodes)
            {
                CollectItemRows(item, itemIds, found);
            }
        }

        /// <summary>Diagnostics: selects an item or folder row the way Find original does.</summary>
        internal async Task<bool> RevealForDiagnosticsAsync(Guid id, bool isFolder)
        {
            if (_owner.InventoryCache.TryGetItem(InventorySource.Library, id, out _))
            {
                return await RevealTargetAsync(InventorySource.Library, id, isFolder).ConfigureAwait(true);
            }

            return await RevealTargetAsync(InventorySource.Personal, id, isFolder).ConfigureAwait(true);
        }

        /// <summary>
        /// show_item (menu_attachment_self.xml "Show in inventory", llviewermenu.cpp Attachment.ShowInInv): leaves
        /// single-folder view and selects the personal item in the tree, loading its folder when needed.
        /// </summary>
        public Task<bool> ShowItemAsync(Guid itemId) => ShowAsync(itemId, isFolder: false);

        public Task<bool> ShowFolderAsync(Guid folderId) => ShowAsync(folderId, isFolder: true);

        private async Task<bool> ShowAsync(Guid id, bool isFolder)
        {
            if (_isSingleFolderMode)
            {
                IsSingleFolderMode = false;
            }

            var shown = await RevealTargetAsync(InventorySource.Personal, id, isFolder).ConfigureAwait(true);
            if (shown == false)
            {
                Status = isFolder ? "That folder is not in your inventory." : "That item is not in your inventory.";
            }

            return shown;
        }

        /// <summary>Mirrors a favourite flag set outside this window (the attachment menu) into the loaded tree.</summary>
        public void ApplyItemFavorite(Guid itemId, bool favorite)
        {
            foreach (var root in Roots)
            {
                ApplyFavorite(root, itemId, favorite);
            }

            AddFavoriteCommand.RaiseCanExecuteChanged();
            RemoveFavoriteCommand.RaiseCanExecuteChanged();
        }

        /// <summary>
        /// Diagnostics (IS1): a throwaway notecard in the personal Notecards folder, a non-root folder so the hollow
        /// star can show. The caller purges it.
        /// </summary>
        internal async Task<InventoryTreeNodeViewModel?> CreateFavoriteProbeAsync()
        {
            if (_owner.Client is not { } client
                || Roots.FirstOrDefault(root => root.Source == InventorySource.Personal) is not { } root
                || root.Subfolders.FirstOrDefault(folder => folder.PreferredType == 7) is not { } folder)
            {
                return null;
            }

            var stamp = TrueTime.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var item = await client.Inventory.CreateNotecardAsync(folder.Id, $"LibFopSLop favorite probe {stamp}", cancellationToken: _owner.SessionToken).ConfigureAwait(true);
            _owner.InventoryCache.RememberItemInFolder(folder.Id, item, folder.Source);
            folder.IsExpanded = true;
            folder.AddItems([item], [], ItemPageSize, reset: false);
            var node = FindItemNode(folder, item.Id);
            if (node is not null)
            {
                SelectedNode = node;
            }

            return node;
        }

        /// <summary>A gallery tile's thumbnail through the UI texture cache, at the gallery's 128 px.</summary>
        public Task<global::Avalonia.Media.Imaging.Bitmap?> LoadThumbnailAsync(Guid thumbnailId, CancellationToken cancellationToken)
        {
            return _owner.Client is { } client
                ? _owner.Textures.GetTextureAsync(client, thumbnailId, cancellationToken, InventoryGalleryTileViewModel.ThumbnailSize)
                : Task.FromResult<global::Avalonia.Media.Imaging.Bitmap?>(null);
        }

        /// <summary>Raised after a thumbnail change reached the tree (combination views re-split their rows).</summary>
        public event EventHandler? ThumbnailsChanged;

        /// <summary>A thumbnail set or removed in the thumbnail editor: the folder or every row of the item (links too).</summary>
        public void ApplyThumbnail(Guid targetId, bool isFolder, Guid? thumbnailId)
        {
            var changed = false;
            foreach (var root in Roots)
            {
                changed |= ApplyThumbnail(root, targetId, isFolder, thumbnailId);
            }

            if (changed)
            {
                ThumbnailsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private static bool ApplyThumbnail(InventoryTreeNodeViewModel node, Guid targetId, bool isFolder, Guid? thumbnailId)
        {
            var changed = false;
            if ((isFolder && node.IsFolder && node.Id == targetId)
                || (isFolder == false && node.IsItem && (node.TargetId == targetId || node.Id == targetId)))
            {
                changed = node.SetThumbnail(thumbnailId);
            }

            if (node.IsFolder)
            {
                if (isFolder == false)
                {
                    var index = node.AllItems.FindIndex(item => item.Id == targetId);
                    if (index >= 0 && node.AllItems[index].ThumbnailId != thumbnailId)
                    {
                        node.AllItems[index] = node.AllItems[index] with { ThumbnailId = thumbnailId };
                        changed = true;
                    }
                }

                foreach (var folder in node.Subfolders)
                {
                    changed |= ApplyThumbnail(folder, targetId, isFolder, thumbnailId);
                }

                if (isFolder == false)
                {
                    foreach (var item in node.ItemNodes)
                    {
                        changed |= ApplyThumbnail(item, targetId, isFolder, thumbnailId);
                    }
                }
            }

            return changed;
        }

        private static void ApplyFavorite(InventoryTreeNodeViewModel node, Guid targetId, bool favorite)
        {
            if ((node.IsFolder && node.Id == targetId) || (node.IsItem && node.TargetId == targetId))
            {
                node.SetFavorite(favorite);
            }

            if (node.IsFolder)
            {
                // Items on pages not built yet live only in the folder's fetched list.
                var index = node.AllItems.FindIndex(item => item.Id == targetId);
                if (index >= 0 && node.AllItems[index].Favorite != favorite)
                {
                    node.AllItems[index] = node.AllItems[index] with { Favorite = favorite };
                    node.RefreshFavoriteState();
                }

                foreach (var folder in node.Subfolders)
                {
                    ApplyFavorite(folder, targetId, favorite);
                }

                foreach (var item in node.ItemNodes)
                {
                    ApplyFavorite(item, targetId, favorite);
                }
            }
        }
        public AsyncRelayCommand FindAllLinksCommand { get; }
        public AsyncRelayCommand RezSelectedCommand { get; }
        public AsyncRelayCommand CopyToInventoryCommand { get; }
        public AsyncRelayCommand ToggleGestureSelectedCommand { get; }
        public AsyncRelayCommand RenameSelectedCommand { get; }
        public AsyncRelayCommand TrashSelectedCommand { get; }
        public AsyncRelayCommand MoveSelectedCommand { get; }
        public AsyncRelayCommand CopySelectedCommand { get; }
        public AsyncRelayCommand OfferSelectedCommand { get; }
        public AsyncRelayCommand LoadMoreSelectedCommand { get; }
        public AsyncRelayCommand PropertiesSelectedCommand { get; }
        public RelayCommand ExpandLoadedCommand { get; }
        public RelayCommand CollapseAllCommand { get; }
        public AsyncRelayCommand WearFolderReplaceCommand { get; }
        public AsyncRelayCommand WearFolderAddCommand { get; }
        public AsyncRelayCommand TakeOffFolderCommand { get; }
        public AsyncRelayCommand NewOutfitFolderCommand { get; }
        public AsyncRelayCommand SaveOutfitAsCommand { get; }

        private const int SavedOutfitFolderType = 47;
        private const int MyOutfitsFolderType = 48;

        /// <summary>
        /// Replace current outfit / Add folder items: any personal, non-system folder outside Trash (LLFolderBridge::
        /// buildContextMenu, llinventorybridge.cpp:4862-4884, "Only enable add/replace outfit for non-system folders").
        /// Upstream also needs wearable contents; the library reads the tree and an empty folder changes nothing.
        /// </summary>
        public static bool IsOutfitSource(InventoryTreeNodeViewModel? node) =>
            node is { IsFolder: true, IsFolderLink: false, Source: InventorySource.Personal, IsRoot: false, IsInTrash: false }
            && IsProtectedFolderType(node.PreferredType) == false;

        /// <summary>
        /// Take off folder items: every personal folder outside Trash and the Current Outfit folder itself
        /// (llinventorybridge.cpp:4885-4895). The root is left out: upstream warns it would strip everything.
        /// </summary>
        public static bool CanTakeOffFolder(InventoryTreeNodeViewModel? node) =>
            node is { IsFolder: true, IsFolderLink: false, Source: InventorySource.Personal, IsRoot: false, IsInTrash: false, IsTrash: false }
            && node.PreferredType != CurrentOutfitFolderType;

        private async Task TakeOffFolderAsync()
        {
            if (_owner.Client is not { } client || SelectedNode is not { IsFolder: true } folder)
            {
                return;
            }

            try
            {
                var result = await client.Appearance.TakeOffFolderAsync(folder.Id, _owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                Status = result.LinksChanged ? $"Took off the items in {folder.Name}." : $"Nothing in {folder.Name} was worn.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>New Outfit on My Outfits: an empty outfit folder with the official default name, selected afterwards.</summary>
        private async Task NewOutfitFolderAsync()
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            try
            {
                var created = await client.Appearance.CreateOutfitFolderAsync(cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                await ShowCreatedOutfitFolderAsync(created).ConfigureAwait(true);
                Status = $"Created outfit folder {created.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Save outfit as (LLPanelOutfitsInventory::onSaveCommit, llpaneloutfitsinventory.cpp:201-215 →
        /// LLAppearanceMgr::makeNewOutfitLinks): a new My Outfits folder holding links to the worn items, set as the base.
        /// </summary>
        private async Task SaveOutfitAsAsync()
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            var name = (await PromptAsync("Save outfit as", "Outfit name").ConfigureAwait(true))?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            try
            {
                var result = await client.Appearance.SaveCurrentOutfitAsAsync(name, _owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit.CurrentOutfit).ConfigureAwait(true);
                await ShowCreatedOutfitFolderAsync(result.SavedOutfit.Folder).ConfigureAwait(true);
                Status = $"Saved outfit {result.SavedOutfit.Folder.Name} with {Counted.Of(result.SavedOutfit.Links.Count, "item")}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private void AddOutfitRow(InventoryContents outfit, InventoryTreeNodeViewModel parent)
        {
            if (FindFolder(outfit.Folder.Id) is null)
            {
                AddSubfolderIndexed(parent, InventoryTreeNodeViewModel.Folder(
                    this, outfit.Folder.Id, parent.Id, outfit.Folder.Name, InventorySource.Personal, outfit.Folder.PreferredType, parent, outfit.Folder.Version));
            }
        }

        private async Task ShowCreatedOutfitFolderAsync(InventoryFolder created)
        {
            var parent = Roots.FirstOrDefault(root => root.Source == InventorySource.Personal)?
                .Subfolders.FirstOrDefault(folder => folder.PreferredType == MyOutfitsFolderType);
            if (parent is null)
            {
                return;
            }

            if (FindFolder(created.Id) is null)
            {
                AddSubfolderIndexed(parent, InventoryTreeNodeViewModel.Folder(
                    this, created.Id, parent.Id, created.Name, InventorySource.Personal, created.PreferredType, parent, created.Version));
            }

            if (parent.IsLoaded == true)
            {
                await ReloadFolderAsync(parent).ConfigureAwait(true);
            }

            if (FindFolder(created.Id) is { } row)
            {
                ExpandAncestors(row);
                // The tree's two-way SelectedItem resets a row it has not realized yet, so select after one layout pass.
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                SelectedNodes.Clear();
                SelectedNode = row;
            }
        }

        /// <summary>
        /// Copy outfit list to clipboard on the Current Outfit folder: its direct entries' names, one per line, no trailing
        /// newline (LLFolderBridge::copyOutfitToClipboard, llinventorybridge.cpp:3801-3830).
        /// </summary>
        public async Task<string?> BuildOutfitListTextAsync()
        {
            if (_owner.Client is not { } client)
            {
                return null;
            }

            try
            {
                var contents = await client.Appearance.FetchCurrentOutfitAsync(_owner.SessionToken).ConfigureAwait(true);
                var names = contents.Items.Select(item => item.Name).Concat(contents.Links.Select(link => link.Name));
                LastOutfitListText = string.Join("\n", names);
                return LastOutfitListText;
            }
            catch (Exception exception)
            {
                ReportError(exception);
                return null;
            }
        }

        /// <summary>The text the last Copy outfit list produced (diagnostics).</summary>
        public string? LastOutfitListText { get; private set; }
        public AsyncRelayCommand RefreshOutfitCommand { get; }
        public AsyncRelayCommand TakeOffOutfitCommand { get; }

        /// <summary>Takes off every worn personal row in the selection (LLAppearanceMgr::removeItemsFromAvatar).</summary>
        public AsyncRelayCommand TakeOffSelectedCommand { get; }
        public AsyncRelayCommand ReplaceOutfitCommand { get; }
        public AsyncRelayCommand DeactivateOutfitGestureCommand { get; }

        public Func<string, string, string, Task<string?>>? PromptTextAsync { get; set; }
        public Func<AttachmentPromptRequest, Task<AttachmentPoint?>>? PromptAttachmentAsync { get; set; }
        public Func<IReadOnlyList<InventoryTreeNodeViewModel>, Task<InventoryTreeNodeViewModel?>>? PickFolderAsync { get; set; }

        public bool HasClipboard => _clipboard.Count > 0;

        public string ClipboardText => _clipboard.Count == 0
            ? "The inventory clipboard is empty."
            : _clipboard.Count > 1
                ? $"Inventory clipboard: {_clipboard.Count} items{(IsClipboardCut ? " (cut)" : string.Empty)}."
                : $"Inventory clipboard: {_clipboard[0].Name}{(_clipboard[0].IsFolder == true ? " (folder)" : string.Empty)}{(IsClipboardCut ? " (cut)" : string.Empty)}.";

        public bool CanPaste => GetPasteDestination() is not null && _clipboard.Count > 0;

        public bool CanPasteAsLink => CanPaste && IsClipboardCut == false && _clipboard.All(entry => entry.Source == InventorySource.Personal);

        public bool IsLinkFilterActive => _linkFilterTargetId is not null;

        public string LinkFilterStatus => _linkFilterTargetId is null
            ? string.Empty
            : $"Showing {_linkFilterMatchCount} link{(_linkFilterMatchCount == 1 ? string.Empty : "s")} to {_linkFilterName}.";
        public event EventHandler<InventoryEditorRequest>? OpenEditorRequested;
        public event EventHandler<InventoryPropertiesRequest>? ItemPropertiesRequested;
        public event EventHandler<InventoryItemOpenRequest>? ItemOpenRequested;

        // Completes when the folders of the latest InitializeAsync are in the tree; the outfit loads after that.
        private TaskCompletionSource? _treeLoaded;

        public async Task InitializeAsync()
        {
            if (_owner.Client is null)
            {
                Status = "Sign in to Second Life first.";
                return;
            }

            var treeLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _treeLoaded = treeLoaded;
            IsBusy = true;
            ErrorMessage = string.Empty;
            SelectedNode = null;
            SelectedOutfitEntry = null;
            _linkFilterTargetId = null;
            _linkFilterTargetIsFolder = false;
            _linkFilterName = string.Empty;
            _linkFilterMatchCount = 0;
            OnLinkFilterChanged();
            Status = "Loading inventory…";
            try
            {
                Roots.Clear();
                var client = _owner.Client;
                var personal = BuildSkeleton(client.Inventory.GetSkeleton(InventorySource.Personal), InventorySource.Personal, "My Inventory");
                if (personal is not null)
                {
                    Roots.Add(personal);
                }

                try
                {
                    var library = BuildSkeleton(client.Inventory.GetSkeleton(InventorySource.Library), InventorySource.Library, "Library");
                    if (library is not null)
                    {
                        Roots.Add(library);
                    }
                }
                catch (Exception)
                {
                    // Library inventory is optional on some grids.
                }

                await _owner.InventoryCache.EnsureLoadedAsync(_owner.SelfId, _owner.SessionToken).ConfigureAwait(true);
                ApplyAllCachedFolders();

                var target = Roots.FirstOrDefault();
                if (target is not null)
                {
                    SelectedNode = target;
                    await LoadFolderAsync(target).ConfigureAwait(true);
                    target.IsExpanded = true;
                }

                Status = $"Inventory loaded. {Roots.Count} root folder{(Roots.Count == 1 ? string.Empty : "s")}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                treeLoaded.TrySetResult();
                await RefreshOutfitAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Inventory could not be loaded.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                treeLoaded.TrySetResult();
                IsBusy = false;
            }
        }

        private InventoryTreeNodeViewModel? BuildSkeleton(InventorySkeleton? skeleton, InventorySource source, string fallbackName)
        {
            if (skeleton is null)
            {
                return null;
            }

            var rootFolder = skeleton.Folders.FirstOrDefault(folder => folder.Id == skeleton.RootId);
            var root = InventoryTreeNodeViewModel.Folder(
                this,
                skeleton.RootId,
                Guid.Empty,
                string.IsNullOrWhiteSpace(rootFolder?.Name) ? fallbackName : rootFolder.Name,
                source,
                rootFolder?.PreferredType ?? 8,
                version: rootFolder?.Version,
                thumbnailId: rootFolder?.ThumbnailId);

            var byParent = skeleton.Folders
                .Where(folder => folder.Id != skeleton.RootId)
                .GroupBy(folder => folder.ParentId)
                .ToDictionary(group => group.Key, group => group.ToList());
            var visited = new HashSet<Guid> { skeleton.RootId };
            AddChildren(root, byParent, visited, source, depth: 0);

            // Attach any folder whose parent was absent so nothing silently disappears.
            foreach (var orphan in skeleton.Folders.Where(folder => !visited.Contains(folder.Id)))
            {
                root.AddSubfolder(CreateNode(orphan, byParent, visited, source, 0, root));
            }

            return root;
        }

        private void AddChildren(
            InventoryTreeNodeViewModel parent,
            Dictionary<Guid, List<InventoryFolder>> byParent,
            HashSet<Guid> visited,
            InventorySource source,
            int depth)
        {
            if (depth > 64 || !byParent.TryGetValue(parent.Id, out var children))
            {
                return;
            }

            foreach (var folder in children.OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!visited.Add(folder.Id))
                {
                    continue;
                }

                parent.AddSubfolder(CreateNode(folder, byParent, visited, source, depth + 1, parent));
            }
        }

        private InventoryTreeNodeViewModel CreateNode(
            InventoryFolder folder,
            Dictionary<Guid, List<InventoryFolder>> byParent,
            HashSet<Guid> visited,
            InventorySource source,
            int depth,
            InventoryTreeNodeViewModel parent)
        {
            var node = InventoryTreeNodeViewModel.Folder(
                this,
                folder.Id,
                folder.ParentId,
                string.IsNullOrWhiteSpace(folder.Name) ? "(unnamed folder)" : folder.Name,
                source,
                folder.PreferredType,
                parent,
                folder.Version,
                folder.Favorite,
                folder.ThumbnailId);
            AddChildren(node, byParent, visited, source, depth);
            return node;
        }

        private void ApplyAllCachedFolders()
        {
            foreach (var root in Roots)
            {
                ApplyCachedFolders(root);
            }
        }

        private void ApplyCachedFolders(InventoryTreeNodeViewModel node)
        {
            ApplyCachedFolder(node);
            foreach (var child in node.Subfolders.ToArray())
            {
                ApplyCachedFolders(child);
            }
        }

        private void ApplyCachedFolder(InventoryTreeNodeViewModel node)
        {
            if (node.IsFolder == false
                || _owner.InventoryCache.TryGetCachedFolder(node.Id, node.Source, node.Version, out var items, out var links) == false)
            {
                return;
            }

            node.AddItems(items, ResolveCachedLinks(links, node.Source), ItemPageSize, reset: true);
            ApplyWornMarks(node);
        }

        private IReadOnlyList<InventoryLink> ResolveCachedLinks(IReadOnlyList<InventoryLink> links, InventorySource source)
        {
            if (links.Count == 0)
            {
                return links;
            }

            var resolved = new List<InventoryLink>(links.Count);
            foreach (var link in links)
            {
                if (link.Item is null
                    && link.IsFolderLink == false
                    && _owner.InventoryCache.TryGetItem(source, link.TargetId, out var target))
                {
                    resolved.Add(link with { Item = target });
                }
                else
                {
                    resolved.Add(link);
                }
            }

            return resolved;
        }

        private async Task<IReadOnlyList<InventoryLink>> ResolveMissingLinkItemsAsync(
            IReadOnlyList<InventoryLink> links,
            InventorySource source,
            CancellationToken token,
            int maximumDetails = 50)
        {
            if (links.Count == 0)
            {
                return links;
            }

            var resolved = new Dictionary<Guid, InventoryItem>();
            var missing = links
                .Where(link => link.Item is null && link.IsFolderLink == false)
                .Select(link => link.TargetId)
                .Distinct()
                .Take(maximumDetails)
                .ToArray();
            foreach (var targetId in missing)
            {
                if (_owner.InventoryCache.TryGetItem(source, targetId, out var cached))
                {
                    resolved[targetId] = cached;
                    continue;
                }

                if (source != InventorySource.Personal)
                {
                    continue;
                }

                try
                {
                    var details = await _owner.Client!
                        .Inventory.FetchItemDetailsAsync(targetId, source, token)
                        .ConfigureAwait(true);
                    resolved[targetId] = details.Item;
                    _owner.InventoryCache.RememberItem(details.Item, source);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                }
            }

            if (resolved.Count == 0)
            {
                return links;
            }

            var result = new List<InventoryLink>(links.Count);
            foreach (var link in links)
            {
                result.Add(link.Item is null && resolved.TryGetValue(link.TargetId, out var target)
                    ? link with { Item = target }
                    : link);
            }

            return result;
        }

        private void OnCacheFolderUpdated(object? sender, Guid folderId)
        {
            // A full sync stores thousands of folders from worker threads. Queue the ids and drain
            // them in one dispatcher callback so the tree is filtered once per tick, not per folder.
            bool post;
            lock (_pendingFolderUpdateGate)
            {
                _pendingFolderUpdates.Add(folderId);
                post = _folderUpdateDrainPosted == false;
                _folderUpdateDrainPosted = true;
            }

            if (post == true)
            {
                Dispatcher.UIThread.Post(DrainCacheFolderUpdates);
            }
        }

        private void DrainCacheFolderUpdates()
        {
            Guid[] folderIds;
            lock (_pendingFolderUpdateGate)
            {
                folderIds = [.. _pendingFolderUpdates];
                _pendingFolderUpdates.Clear();
                _folderUpdateDrainPosted = false;
            }

            var applied = false;
            var selected = SelectedNode;
            InventoryTreeNodeViewModel? reselect = null;
            foreach (var folderId in folderIds)
            {
                var node = FindFolder(folderId);
                if (node is null)
                {
                    continue;
                }

                if (node.IsExpanded == true || node.IsLoaded == true || ReferenceEquals(node, SelectedNode))
                {
                    // The rows are built anew, which drops a selected one (a row revealed right after its folder loaded).
                    var holdsSelection = selected is { IsItem: true } && node.ItemNodes.Contains(selected);
                    ApplyCachedFolder(node);
                    applied = true;
                    if (holdsSelection == true)
                    {
                        reselect = FindRowLike(node, selected!);
                    }
                }
            }

            if (applied == true)
            {
                ApplyFilter();
                RefreshSearch(); // It looks at the rows of a loaded folder, which are only right from here on
                if (reselect is not null)
                {
                    SelectedNode = reselect;
                }

                OnPropertyChanged(nameof(SelectedSummary));
            }
        }

        // The row for the same item or link as an earlier row, showing more pages until it appears.
        private static InventoryTreeNodeViewModel? FindRowLike(InventoryTreeNodeViewModel folder, InventoryTreeNodeViewModel earlier)
        {
            while (true)
            {
                var row = folder.ItemNodes.FirstOrDefault(node => node.TargetId == earlier.TargetId && node.LinkId == earlier.LinkId);
                if (row is not null || folder.HasMoreItems == false)
                {
                    return row;
                }

                folder.AppendItemPage(ItemPageSize);
            }
        }

        private void OnCacheSyncCompleted(object? sender, EventArgs e)
        {
            Dispatcher.UIThread.Post(() =>
            {
                ApplyAllCachedFolders();
                ApplyFilter();
                RefreshSearch(); // It went without the folders that were still to be read

                OnPropertyChanged(nameof(SelectedSummary));
                // The full inventory sync resolves link targets that the outfit endpoint omitted.
                if (_owner.Client is not null)
                {
                    _ = RefreshOutfitAsync();
                }
            });
        }

        public void EnsureFolderLoaded(InventoryTreeNodeViewModel node)
        {
            if (node.IsFolder == true && node.IsLoaded == false && node.IsLoading == false)
            {
                _ = LoadFolderAsync(node);
                _ = TellIfSlowAsync(node);
            }
        }

        /// <summary>
        /// A row tells how many items it has, so that loading is no news unless one has to wait for it. Folders that are read again
        /// after a change say nothing: what was done stays in the status line.
        /// </summary>
        private async Task TellIfSlowAsync(InventoryTreeNodeViewModel node)
        {
            await Task.Delay(SlowLoad).ConfigureAwait(true);
            if (node.IsLoading && ReferenceEquals(node, SelectedNode))
            {
                TellLoading(node);
            }
        }

        private void TellLoading(InventoryTreeNodeViewModel node)
        {
            _toldLoading = node;
            Status = $"Loading {node.Name}…";
        }

        private static readonly TimeSpan SlowLoad = TimeSpan.FromMilliseconds(700);
        private InventoryTreeNodeViewModel? _toldLoading;

        /// <summary>
        /// Reload after this viewer changed the folder: the cache is keyed on the folder version this tree last saw, which a
        /// move/copy/trash does not update here, so the cached listing would come back stale. Forget it and fetch.
        /// </summary>
        private Task ReloadFolderAsync(InventoryTreeNodeViewModel node)
        {
            node.Version = null;
            return LoadFolderAsync(node);
        }

        /// <summary>Loads a folder's rows; <paramref name="refresh"/> skips the version-keyed cache when the row is known stale.</summary>
        /// <summary>
        /// Loads a folder's contents. A call during a load waits for that load: expanding a folder starts one by itself,
        /// and a caller that goes on without it would find the folder empty.
        /// </summary>
        private Task LoadFolderAsync(InventoryTreeNodeViewModel node, bool refresh = false)
        {
            if (node.IsLoading == false)
            {
                node.LoadTask = LoadFolderContentsAsync(node, refresh);
            }

            return node.LoadTask;
        }

        private async Task LoadFolderContentsAsync(InventoryTreeNodeViewModel node, bool refresh)
        {
            if (_owner.Client is not { } client || node.IsFolder == false)
            {
                return;
            }

            node.IsLoading = true;
            ErrorMessage = string.Empty;
            try
            {
                if (refresh == false && _owner.InventoryCache.TryGetCachedFolder(node.Id, node.Source, node.Version, out var cachedItems, out var cachedLinks))
                {
                    node.AddItems(cachedItems, ResolveCachedLinks(cachedLinks, node.Source), ItemPageSize, reset: true);
                    ApplyWornMarks(node);
                    ApplyFilter();
                    return;
                }

                var contents = await client.Inventory.FetchFolderAsync(node.Id, node.Source, _owner.SessionToken).ConfigureAwait(true);
                var links = await ResolveMissingLinkItemsAsync(contents.Links, node.Source, _owner.SessionToken).ConfigureAwait(true);
                node.Version = contents.Folder.Version ?? node.Version;
                _owner.InventoryCache.Store(contents with { Links = links }, node.Source);

                AddFetchedChildren(node, contents.Folders);
                node.AddItems(contents.Items, links, ItemPageSize, reset: true);
                ApplyWornMarks(node);
                ApplyFilter();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                _toldLoading = ReferenceEquals(_toldLoading, node) ? null : _toldLoading;
                ErrorMessage = ErrorText.Describe(exception);
                Status = $"Could not load {node.Name}.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                node.IsLoading = false;
                if (ReferenceEquals(_toldLoading, node))
                {
                    _toldLoading = null;
                    Status = DescribeFolderContents(node);
                    _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                }
            }
        }

        private static string DescribeFolderContents(InventoryTreeNodeViewModel node)
        {
            var total = node.AllItems.Count + node.AllLinks.Count;
            if (node.HasMoreItems == true)
            {
                return $"{node.Name}: {total} items, showing the first {node.ItemNodes.Count}.";
            }

            return $"{node.Name}: {total} item{(total == 1 ? string.Empty : "s")}.";
        }

        private void AddFetchedChildren(InventoryTreeNodeViewModel parent, IReadOnlyList<InventoryFolder> children)
        {
            foreach (var child in children)
            {
                if (FindFolder(child.Id) is not null)
                {
                    continue;
                }

                AddSubfolderIndexed(parent, InventoryTreeNodeViewModel.Folder(
                    this,
                    child.Id,
                    child.ParentId,
                    string.IsNullOrWhiteSpace(child.Name) ? "(unnamed folder)" : child.Name,
                    parent.Source,
                    child.PreferredType,
                    parent,
                    child.Version,
                    child.Favorite,
                    child.ThumbnailId));
            }
        }

        /// <summary>
        /// Re-parents a folder row after a move: the subfolder tree comes from the login skeleton and fetched children, so a
        /// folder reload alone never moves an existing row. The fresh row reloads its own children on expand.
        /// </summary>
        private void MoveFolderNode(InventoryTreeNodeViewModel node, InventoryTreeNodeViewModel destination)
        {
            node.ParentFolder?.RemoveSubfolder(node);
            _folderIndex.Clear();
            AddSubfolderIndexed(destination, InventoryTreeNodeViewModel.Folder(
                this, node.Id, destination.Id, node.Name, node.Source, node.PreferredType, destination, node.Version, node.IsFavorite, node.ThumbnailId));
        }

        private void RemoveFolderNode(InventoryTreeNodeViewModel node)
        {
            node.ParentFolder?.RemoveSubfolder(node);
            _folderIndex.Clear();
        }

        /// <summary>Adds a folder below an attached parent and records it in the folder lookup.</summary>
        private void AddSubfolderIndexed(InventoryTreeNodeViewModel parent, InventoryTreeNodeViewModel folder)
        {
            parent.AddSubfolder(folder);
            if (parent.Subfolders.Contains(folder) == true)
            {
                _folderIndex.AddTree(folder);
            }
        }

        private InventoryTreeNodeViewModel? FindFolder(Guid folderId)
        {
            return _folderIndex.Find(folderId, Roots);
        }

        private InventoryTreeNodeViewModel? FindTrashFolder()
        {
            foreach (var root in Roots.Where(root => root.Source == InventorySource.Personal))
            {
                var found = FindTrash(root);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private static InventoryTreeNodeViewModel? FindTrash(InventoryTreeNodeViewModel node)
        {
            if (node.IsTrash == true)
            {
                return node;
            }

            foreach (var child in node.Subfolders)
            {
                var found = FindTrash(child);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private async Task<string?> PromptAsync(string title, string label, string initial = "")
        {
            if (PromptTextAsync is null)
            {
                return null;
            }

            return await PromptTextAsync(title, label, initial).ConfigureAwait(true);
        }

        public async Task ActivateNodeAsync(InventoryTreeNodeViewModel node)
        {
            if (node.IsLoadMore == true)
            {
                SelectedNode = node;
                await LoadMoreAsync(node).ConfigureAwait(true);
                return;
            }

            if (node.IsPlaceholder == true)
            {
                if (node.ParentFolder is { } parent)
                {
                    SelectedNode = parent;
                    parent.IsExpanded = true;
                    EnsureFolderLoaded(parent);
                }

                return;
            }

            if (node.IsFolder == true)
            {
                node.IsExpanded = !node.IsExpanded;
                return;
            }

            if (IsWearToggleTarget(node) == true)
            {
                await ToggleObjectWornAsync(node).ConfigureAwait(true);
                return;
            }

            await OpenItemAsync(node).ConfigureAwait(true);
        }

        /// <summary>
        /// Objects and links to objects in My Inventory toggle between worn and removed on
        /// double-click. Folders, library items, and other kinds keep their open behaviour.
        /// </summary>
        public static bool IsWearToggleTarget(InventoryTreeNodeViewModel? node)
        {
            return node is { IsObject: true, IsFolderLink: false, Source: InventorySource.Personal };
        }

        public async Task OpenItemAsync(InventoryTreeNodeViewModel node)
        {
            if (node.IsNotecard == true || node.IsScript == true)
            {
                if (_owner.RlvPermits(node.IsScript == true ? RlvViewerFeature.Script : RlvViewerFeature.Notecard) == false)
                {
                    return;
                }

                var kind = node.IsScript == true ? EditorKind.Script : EditorKind.Notecard;
                OpenEditorRequested?.Invoke(this, new InventoryEditorRequest(node.TargetId, node.Name, kind, node.Source));
                return;
            }

            if (node.IsCallingCard && node.Item?.CreatorId is { } resident && resident != Guid.Empty)
            {
                // LLCallingCardBridgeAction::doIt (llinventorybridge.cpp:8284-8292): the creator's profile.
                _owner.RequestResidentProfile(resident, node.Name, isKnown: true);
                DiagnosticsHub.Record("inventory-item-action", "Calling card opened.", new { action = "open", itemId = node.TargetId, resident });
                return;
            }

            if (node.IsTexture == true && _owner.RlvPermits(RlvViewerFeature.Texture) == false)
            {
                return;
            }

            ItemOpenRequested?.Invoke(
                this,
                new InventoryItemOpenRequest(
                    node.TargetId,
                    node.Name,
                    node.Source,
                    node.Item?.AssetId,
                    node.Item?.AssetType,
                    node.Item?.InventoryType));
        }

        private async Task OpenSelectedAsync()
        {
            if (SelectedNode is { } node)
            {
                await ActivateNodeAsync(node).ConfigureAwait(true);
            }
        }

        private bool CanWearSelected() => SelectionTargets().Any(node => CanWearOrAdd(node) && RlvAllowsWearing(node, replace: true));

        private bool CanAddSelected() => SelectionTargets().Any(node => CanWearOrAdd(node) && RlvAllowsWearing(node, replace: false));

        private bool CanAttachSelected()
        {
            return SelectedNode is { IsItem: true, IsObject: true, IsFolderLink: false, Source: InventorySource.Personal or InventorySource.Library };
        }

        /// <summary>Wear is a replace-style wear; Add keeps other items of the same layer or point.</summary>
        private static bool CanWearOrAdd(InventoryTreeNodeViewModel? node)
        {
            return node is
            {
                IsItem: true,
                IsFolderLink: false,
                Source: InventorySource.Personal or InventorySource.Library,
            } && (node.IsWearable == true || node.IsGesture == true || node.IsObject == true);
        }

        private Task WearSelectedAsync() => WearOrAddSelectedAsync(replace: true);

        private Task AddSelectedAsync() => WearOrAddSelectedAsync(replace: false);

        private Task WearOrAddSelectedAsync(bool replace)
        {
            var targets = SelectionTargets().Where(node => CanWearOrAdd(node) && RlvAllowsWearing(node, replace)).ToList();
            return targets.Count switch
            {
                0 => Task.CompletedTask,
                1 => WearNodeAsync(targets[0], replace),
                _ => WearTargetsAsync(targets, replace),
            };
        }

        public async Task WearNodeAsync(InventoryTreeNodeViewModel? node, bool replace)
        {
            if (_owner.Client is not { } client || node is not { IsItem: true } || CanWearOrAdd(node) == false)
            {
                return;
            }

            if (node.Source == InventorySource.Library)
            {
                if (node.IsGesture == true)
                {
                    await ActivateLibraryGestureAsync(node).ConfigureAwait(true);
                    return;
                }

                if (node.IsObject == true)
                {
                    await AttachLibraryObjectAsync(node, AttachmentPoint.Default, addToExisting: replace == false).ConfigureAwait(true);
                    return;
                }

                await WearLibraryItemAsync(node).ConfigureAwait(true);
                return;
            }

            try
            {
                if (node.IsGesture == true)
                {
                    var gestureResult = await client.Appearance
                        .SetGestureActiveAsync(node.TargetId, true, _owner.SessionToken)
                        .ConfigureAwait(true);
                    await ApplyOutfitWithResolutionAsync(gestureResult.CurrentOutfit).ConfigureAwait(true);
                    Status = $"Activated gesture {node.Name}.";
                }
                else if (node.IsObject == true)
                {
                    await client.Appearance
                        .AttachItemAsync(node.TargetId, AttachmentPoint.Default, add: replace == false, _owner.SessionToken)
                        .ConfigureAwait(true);
                    await RefreshOutfitAsync().ConfigureAwait(true);
                    Status = $"{(replace ? "Wearing" : "Added")} {node.Name}.";
                }
                else
                {
                    var result = await client.Appearance
                        .AddItemAsync(node.TargetId, replace, _owner.SessionToken)
                        .ConfigureAwait(true);
                    await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                    Status = $"{(replace ? "Wearing" : "Added")} {node.Name}.";
                }

                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task ActivateLibraryGestureAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            var destination = FindDestinationFolder(21);
            if (destination is null)
            {
                Status = "A Gestures folder is required to activate a Library gesture.";
                return;
            }

            try
            {
                var copy = await client.Inventory.CopyItemAsync(
                    node.TargetId,
                    destination.Id,
                    InventorySource.Library,
                    _owner.SessionToken).ConfigureAwait(true);
                var result = await client.Appearance.SetGestureActiveAsync(copy.Id, true, _owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                Status = $"Copied {copy.Name} into {destination.Name} and activated it.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                if (destination.IsLoaded == true)
                {
                    await LoadFolderAsync(destination).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task WearLibraryItemAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            var destination = FindWearableDestinationFolder(node.Item);
            if (destination is null)
            {
                Status = "A Clothing, Body Parts, Animation, or Gestures folder is required to wear a Library item.";
                return;
            }

            try
            {
                var (item, outfit) = await client.Appearance.WearLibraryItemAsync(
                    node.TargetId,
                    destination.Id,
                    _owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(outfit.CurrentOutfit).ConfigureAwait(true);
                Status = $"Copied {item.Name} into {destination.Name} and started wearing it.";
                _owner.Announcer.Announce($"Wearing {item.Name}.", AnnouncementPriority.Polite);
                if (destination.IsLoaded == true)
                {
                    await LoadFolderAsync(destination).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private InventoryTreeNodeViewModel? FindWearableDestinationFolder(InventoryItem? item)
        {
            var preferredType = (item?.InventoryType ?? item?.AssetType) switch
            {
                13 => 13,
                20 => 20,
                21 => 21,
                _ => 5,
            };
            return FindDestinationFolder(preferredType);
        }

        private InventoryTreeNodeViewModel? FindDestinationFolder(int preferredType)
        {
            foreach (var root in Roots.Where(root => root.Source == InventorySource.Personal))
            {
                var found = FindFolderByPreferredType(root, preferredType);
                if (found is not null)
                {
                    return found;
                }
            }

            return Roots.FirstOrDefault(root => root.Source == InventorySource.Personal);
        }

        private static InventoryTreeNodeViewModel? FindFolderByPreferredType(InventoryTreeNodeViewModel node, int preferredType)
        {
            if (node.IsFolder == true && node.PreferredType == preferredType)
            {
                return node;
            }

            foreach (var child in node.Subfolders)
            {
                var found = FindFolderByPreferredType(child, preferredType);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private async Task AttachSelectedAsync()
        {
            if (SelectedNode is not { IsItem: true } node || PromptAttachmentAsync is null)
            {
                return;
            }

            var point = await PromptAttachmentAsync(new AttachmentPromptRequest(node.Name, GetAttachmentOccupants())).ConfigureAwait(true);
            if (point is null)
            {
                return;
            }

            await AttachNodeToPointAsync(node, point.Value, addToExisting: true).ConfigureAwait(true);
        }

        /// <summary>Attaches an object row at a specific point; addToExisting keeps the current occupant.</summary>
        public async Task AttachNodeToPointAsync(InventoryTreeNodeViewModel? node, AttachmentPoint point, bool addToExisting = true)
        {
            if (_owner.Client is not { } client || node is not { IsItem: true } || node.IsObject == false)
            {
                return;
            }

            if (node.Source == InventorySource.Library)
            {
                await AttachLibraryObjectAsync(node, point, addToExisting).ConfigureAwait(true);
                return;
            }

            try
            {
                await client.Appearance
                    .AttachItemAsync(node.TargetId, point, addToExisting, _owner.SessionToken)
                    .ConfigureAwait(true);
                Status = $"Attached {node.Name} to {AttachmentPoints.DisplayName(point)}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                await RefreshOutfitAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task AttachLibraryObjectAsync(InventoryTreeNodeViewModel node, AttachmentPoint point, bool addToExisting)
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            var destination = FindDestinationFolder(6);
            if (destination is null)
            {
                Status = "An Objects folder is required to attach a Library item.";
                return;
            }

            try
            {
                var copy = await client.Inventory.CopyItemAsync(
                    node.TargetId,
                    destination.Id,
                    InventorySource.Library,
                    _owner.SessionToken).ConfigureAwait(true);
                await client.Appearance
                    .AttachItemAsync(copy.Id, point, addToExisting, _owner.SessionToken)
                    .ConfigureAwait(true);
                Status = $"Copied {copy.Name} into {destination.Name} and attached it to {AttachmentPoints.DisplayName(point)}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                if (destination.IsLoaded == true)
                {
                    await LoadFolderAsync(destination).ConfigureAwait(true);
                }

                await RefreshOutfitAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Double-clicking a personal object or object link takes it off when it is worn and adds
        /// it to the outfit when it is not. Other item kinds keep their open/preview behavior.
        /// </summary>
        public async Task ToggleObjectWornAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner.Client is not { } client || node.IsObject == false || node.IsFolderLink == true
                || node.Source != InventorySource.Personal)
            {
                return;
            }

            try
            {
                if (node.IsWorn == true)
                {
                    if (await TakeOffItemAsync(client, node.TargetId, node.Name).ConfigureAwait(true) == false)
                    {
                        Status = $"{node.Name} is marked worn, but no attachment was found to remove.";
                        _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                    }

                    return;
                }

                // InventoryAddAttachmentBehavior: 0 adds (official default), 1 replaces what is on that point
                // (LLObjectBridgeAction::attachOrDetach, llinventorybridge.cpp:8368-8380).
                if (_owner.Settings.InventoryAddAttachmentBehavior == 1)
                {
                    // An outfit link cannot replace what is on the point; only the attach request can
                    await client.Appearance.AttachItemAsync(node.TargetId, AttachmentPoint.Default, add: false, _owner.SessionToken).ConfigureAwait(true);
                    await RefreshOutfitAsync().ConfigureAwait(true);
                }
                else
                {
                    var result = await client.Appearance.AddItemAsync(node.TargetId, replace: false, _owner.SessionToken).ConfigureAwait(true);
                    await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                }

                Status = $"Wearing {node.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task<bool> TakeOffItemAsync(SecondLifeClient client, Guid itemId, string name)
        {
            var entry = CurrentOutfit.FirstOrDefault(candidate => candidate.ItemId == itemId);
            if (entry is not null)
            {
                await TakeOffOutfitEntryAsync(client, entry).ConfigureAwait(true);
                Status = $"Took off {name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                return true;
            }

            var observed = client.Objects.GetObserved()
                .FirstOrDefault(candidate => candidate.AttachmentItemId == itemId && candidate.AttachmentState is > 0);
            if (observed is null)
            {
                return false;
            }

            await client.Objects
                .DetachAttachmentsAsync([observed.Id], _owner.SessionToken)
                .ConfigureAwait(true);
            await WaitForAttachmentRemovalAsync(client, observed.Id, _owner.SessionToken).ConfigureAwait(true);
            await RefreshOutfitAsync().ConfigureAwait(true);
            Status = $"Took off {name}.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            return true;
        }

        /// <summary>The worn items occupying each attachment point, for the attach chooser.</summary>
        public IReadOnlyList<AttachmentOccupant> GetAttachmentOccupants()
        {
            var namesByPoint = new Dictionary<AttachmentPoint, List<string>>();
            foreach (var entry in CurrentOutfit)
            {
                if (entry.AttachmentPoint is not { } point || point == AttachmentPoint.Default)
                {
                    continue;
                }

                if (namesByPoint.TryGetValue(point, out var names) == false)
                {
                    names = [];
                    namesByPoint[point] = names;
                }

                if (names.Contains(entry.Name, StringComparer.CurrentCultureIgnoreCase) == false)
                {
                    names.Add(entry.Name);
                }
            }

            return namesByPoint
                .OrderBy(entry => (int)entry.Key)
                .Select(entry => new AttachmentOccupant(entry.Key, string.Join(", ", entry.Value)))
                .ToArray();
        }

        private async Task RezSelectedAsync()
        {
            if (_owner.Client is not { } client || SelectedNode is not { IsItem: true } node)
            {
                return;
            }

            var location = client.Avatar.Location;
            if (location is null)
            {
                Status = "The region has not reported your position yet.";
                return;
            }

            try
            {
                var itemId = node.TargetId;
                var name = node.Name;
                if (node.Source == InventorySource.Library)
                {
                    var destination = FindDestinationFolder(6);
                    if (destination is null)
                    {
                        Status = "An Objects folder is required to rez a Library item.";
                        return;
                    }

                    var copy = await client.Inventory.CopyItemAsync(
                        node.TargetId,
                        destination.Id,
                        InventorySource.Library,
                        _owner.SessionToken).ConfigureAwait(true);
                    itemId = copy.Id;
                    name = copy.Name;
                    Status = $"Copied {name} into {destination.Name}. ";
                    if (destination.IsLoaded == true)
                    {
                        await LoadFolderAsync(destination).ConfigureAwait(true);
                    }
                }

                var placement = new InventoryObjectPlacement(location.Position + new Vector3(2, 0, 0));
                await client.Objects.RezInventoryAsync(itemId, placement, _owner.SessionToken).ConfigureAwait(true);
                Status = node.Source == InventorySource.Library
                    ? $"Copied {name} into My Inventory and rezzed it nearby."
                    : $"Rezzed {name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task ToggleGestureSelectedAsync()
        {
            if (_owner.Client is not { } client || SelectedNode is not { IsItem: true, IsGesture: true } node)
            {
                return;
            }

            try
            {
                var active = IsGestureActive(node) == false;
                var result = await client.Appearance.SetGestureActiveAsync(node.TargetId, active, _owner.SessionToken).ConfigureAwait(true);
                if (active)
                {
                    // Usable at once (triggers, keys); the parsed copy is reused by the refresh below.
                    await client.Gestures.LoadActivatedAsync(node.TargetId, _owner.SessionToken).ConfigureAwait(true);
                }

                Status = $"{(active ? "Activated" : "Deactivated")} gesture {node.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("inventory-item-action", "Gesture toggled.", new { action = active ? "activate" : "deactivate", itemId = node.TargetId });
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                await _owner.RefreshGesturesAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private bool CanRenameSelected()
        {
            return CanRenameSeveral() || BulkRename.CanRename(SelectedNode);
        }

        private async Task RenameSelectedAsync()
        {
            if (CanRenameSeveral())
            {
                RequestBulkRename(SelectionTargets());
                return;
            }

            if (_owner.Client is not { } client || SelectedNode is not { } node)
            {
                return;
            }

            var name = await PromptAsync("Rename", "New name", node.Name).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(name) || name == node.Name)
            {
                return;
            }

            try
            {
                if (node.IsFolder == true)
                {
                    name = (await client.Inventory.RenameFolderAsync(node.Id, name, _owner.SessionToken).ConfigureAwait(true)).Name;
                }
                else
                {
                    name = (await client.Inventory.UpdateItemMetadataAsync(node.TargetId, name, null, _owner.SessionToken).ConfigureAwait(true)).Name;
                }

                node.ApplyRename(name);
                Status = $"Renamed to {name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private Task TrashSelectedAsync() => TrashAsync(TrashTargets());

        /// <returns>What went to Trash.</returns>
        private async Task<IReadOnlyList<InventoryTreeNodeViewModel>> TrashAsync(IReadOnlyList<InventoryTreeNodeViewModel> targets)
        {
            if (_owner.Client is not { } client || _owner.ConfirmAsync is null || targets.Count == 0)
            {
                return [];
            }

            var folderIds = targets.Where(node => node.IsFolder).Select(node => node.Id).ToHashSet();
            targets = targets.Where(node => HasAncestorIn(node, folderIds) == false).ToList();
            var trashId = FindTrashFolder()?.Id;
            var warning = LinkedItemWarning.Describe(LinkFoldersOf(client, targets), targets.Count == 1);
            var onlyLinks = targets.All(static node => node.IsLink);
            var confirmed = onlyLinks
                ? await _owner.ConfirmAsync(
                    targets.Count == 1 ? $"Remove the link {targets[0].Name}?" : $"Remove {targets.Count} links?",
                    // The grid has no Trash for links: AISAPI::RemoveItem deletes the row (llaisapi.cpp)
                    targets.Count == 1 ? "What it leads to stays. The link itself does not go to Trash." : "What they lead to stays. The links themselves do not go to Trash.").ConfigureAwait(true)
                : await _owner.ConfirmAsync(
                    targets.Count == 1 ? $"Move {targets[0].Name} to Trash?" : $"Move {targets.Count} items to Trash?",
                    ObjectRemovalWarning.Above(
                        warning,
                        targets.Count == 1
                            ? "The item stays in Trash until you empty it, but it disappears from its folder."
                            : "The items stay in Trash until you empty it, but they disappear from their folders."
                                + (targets.Any(static node => node.IsLink) ? " Links are removed at once." : string.Empty))).ConfigureAwait(true);
            if (confirmed == false)
            {
                return [];
            }

            var parents = new List<InventoryTreeNodeViewModel>();
            var next = RowAfter(targets)?.Id;
            var moved = 0;
            try
            {
                foreach (var node in targets)
                {
                    if (node.IsFolder)
                    {
                        // LLFolderBridge::removeItem: a folder moves under Trash (changeCategoryParent), contents and all.
                        await client.Inventory
                            .MoveFolderAsync(node.Id, trashId ?? throw new InvalidOperationException("No Trash folder."), stamp: true, _owner.SessionToken)
                            .ConfigureAwait(true);
                        if (FindTrashFolder() is { } trash)
                        {
                            MoveFolderNode(node, trash);
                        }
                    }
                    else if (node.IsLink == true)
                    {
                        await (node.IsFolderLink
                            ? client.Inventory.RemoveFolderLinkAsync(node.ParentId, node.LinkId, _owner.SessionToken)
                            : client.Inventory.RemoveItemLinkAsync(node.ParentId, node.LinkId, _owner.SessionToken)).ConfigureAwait(true);
                    }
                    else
                    {
                        await client.Inventory.TrashItemAsync(node.TargetId, _owner.SessionToken).ConfigureAwait(true);
                    }

                    moved++;
                    if (node.ParentFolder is { } parent && parents.Contains(parent) == false)
                    {
                        parents.Add(parent);
                    }
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }

            if (moved > 0)
            {
                var status = (onlyLinks, targets.Count) switch
                {
                    (true, 1) => $"Removed the link {targets[0].Name}.",
                    (true, _) => $"Removed {moved} of {targets.Count} links.",
                    (_, 1) => $"Moved {targets[0].Name} to Trash.",
                    _ => $"Moved {moved} of {targets.Count} items to Trash.",
                };
                SelectedNodes.Clear();
                if (parents.Count > 0)
                {
                    SelectedNode = parents[0];
                }

                foreach (var parent in parents)
                {
                    await ReloadFolderAsync(parent).ConfigureAwait(true);
                }

                SelectNext(next, parents);
                Status = status;
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }

            // The loop ends at the first failure
            return targets.Take(moved).ToList();
        }

        /// <summary>
        /// The row that is chosen when these are gone: the next one in the same folder, else the one before, as in
        /// LLFolderView::removeSelectedItems (llfolderview.cpp:810-831). Null when nothing is left there.
        /// </summary>
        internal static InventoryTreeNodeViewModel? RowAfter(IReadOnlyList<InventoryTreeNodeViewModel> removed)
        {
            if (removed.Count == 0 || removed[0].ParentFolder is not { } folder)
            {
                return null;
            }

            var gone = removed.ToHashSet();
            var index = folder.Children.IndexOf(removed[0]);
            bool Stays(InventoryTreeNodeViewModel row) => row is { IsVisible: true, IsPlaceholder: false, IsLoadMore: false } && gone.Contains(row) == false;
            return folder.Children.Skip(index + 1).FirstOrDefault(Stays) ?? folder.Children.Take(Math.Max(index, 0)).LastOrDefault(Stays);
        }

        /// <summary>
        /// The names of the folders with links to these items and folders, as far as they were read, except for links that go or
        /// went to Trash themselves.
        /// </summary>
        private List<string> LinkFoldersOf(SecondLifeClient client, IReadOnlyList<InventoryTreeNodeViewModel> targets)
        {
            var folders = (client.Inventory.GetSkeleton()?.Folders ?? []).ToDictionary(static folder => folder.Id);
            var gone = targets.Select(static node => node.IsLink ? node.LinkId : node.Id).ToHashSet();
            if (FindTrashFolder() is { } trash)
            {
                gone.Add(trash.Id);
            }

            var names = new List<string>();
            foreach (var node in targets.Where(static node => node.IsLink == false))
            {
                foreach (var link in _owner.InventoryCache.FindLinksTo(node.IsFolder ? node.Id : node.TargetId, node.IsFolder, InventorySource.Personal))
                {
                    if (gone.Contains(link.Id) == false && IsInside(link.ParentId, gone, folders) == false)
                    {
                        names.Add(folders.TryGetValue(link.ParentId, out var folder) ? folder.Name : string.Empty);
                    }
                }
            }

            return names;
        }

        private static bool IsInside(Guid folderId, HashSet<Guid> ancestors, Dictionary<Guid, InventoryFolder> folders)
        {
            // A damaged inventory may hold a circle
            for (var depth = 0; depth < 64; depth++)
            {
                if (ancestors.Contains(folderId))
                {
                    return true;
                }

                if (folders.TryGetValue(folderId, out var folder) == false || folder.ParentId == folderId)
                {
                    return false;
                }

                folderId = folder.ParentId;
            }

            return false;
        }

        private Task PropertiesSelectedAsync()
        {
            if (SelectedNode is { IsItem: true } node)
            {
                RequestItemProperties(node);
            }

            return Task.CompletedTask;
        }

        private void RequestItemProperties(InventoryTreeNodeViewModel node)
        {
            ItemPropertiesRequested?.Invoke(this, new InventoryPropertiesRequest(node.TargetId, node.Name, node.Source));
        }

        private bool CanCopyToInventory()
        {
            return SelectedNode is { Source: InventorySource.Library } node
                && (node.IsItem == true || node.IsFolder == true);
        }

        private async Task CopyToInventoryAsync()
        {
            if (_owner.Client is not { } client || SelectedNode is not { Source: InventorySource.Library } node)
            {
                return;
            }

            var personalRoots = Roots.Where(root => root.Source == InventorySource.Personal).ToArray();
            InventoryTreeNodeViewModel? destination;
            if (PickFolderAsync is not null)
            {
                destination = await PickFolderAsync(personalRoots).ConfigureAwait(true);
            }
            else
            {
                destination = personalRoots.FirstOrDefault();
            }

            if (destination is null)
            {
                Status = "Choose a destination in My Inventory.";
                return;
            }

            try
            {
                if (node.IsFolder == true)
                {
                    await client.Inventory.CopyLibraryFolderAsync(node.Id, destination.Id, true, _owner.SessionToken).ConfigureAwait(true);
                    Status = $"Copied the Library folder {node.Name} into {destination.Name}.";
                }
                else
                {
                    var copy = await client.Inventory.CopyItemAsync(node.TargetId, destination.Id, InventorySource.Library, _owner.SessionToken).ConfigureAwait(true);
                    Status = $"Copied {copy.Name} into {destination.Name}.";
                }

                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                if (destination.IsLoaded == true)
                {
                    await LoadFolderAsync(destination).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private bool CanMoveSelected()
        {
            return SelectedNode is { IsItem: true, IsLink: false, Source: InventorySource.Personal } node && IsKeptInPlace(node) == false;
        }

        /// <summary>
        /// LLFolderType protected folders (llfoldertype.cpp:88-128, the first FolderEntry flag): only plain folders, outfit
        /// folders and marketplace folders may be moved or deleted.
        /// </summary>
        public static bool IsProtectedFolderType(int preferredType) => preferredType is not (-1 or 47 or 53 or 54 or 55);

        /// <summary>The folder a drop onto this row lands in: the row itself for folders, otherwise its parent.</summary>
        public static InventoryTreeNodeViewModel? DropFolderFor(InventoryTreeNodeViewModel? row) =>
            row is null || row.IsPlaceholder || row.IsLoadMore ? null : row.IsFolder && row.IsFolderLink == false ? row : row.ParentFolder;

        /// <summary>
        /// Whether a folder takes items dragged out of an object (LLFolderBridge::dragItemIntoFolder, SOURCE_WORLD,
        /// llinventorybridge.cpp:5952-6000): outfits hold links only, and Favorites and Landmarks landmarks only. Not into the
        /// trash either, where a copy would be of no use.
        /// </summary>
        internal static bool TakesFromObject(IReadOnlyCollection<int?> assetTypes, InventoryTreeNodeViewModel? destination)
        {
            if (assetTypes.Count == 0 || destination is not { IsFolder: true, IsFolderLink: false, Source: InventorySource.Personal, IsInTrash: false }
                || destination.PreferredType is CurrentOutfitFolderType or SavedOutfitFolderType or InboxFolderType or LostAndFoundFolderType
                || IsBelowMyOutfits(destination))
            {
                return false;
            }

            return destination.PreferredType is not (FavoritesFolderType or LandmarksFolderType)
                || assetTypes.All(static type => type == LandmarksFolderType);
        }

        /// <summary>
        /// The drag-and-drop accept rule, a subset of LLFolderBridge::dragItemIntoFolder / dragCategoryIntoFolder
        /// (llinventorybridge.cpp): personal destinations only; personal rows move; Library rows copy; a folder never moves
        /// into itself or below itself; protected and root folders never move. The Current Outfit folder wears instead
        /// (<see cref="CurrentOutfitDropAccepted"/>). Favorites copies landmarks, an outfit links what can be worn
        /// (:5848-5857,5897-5912), and nothing goes into Received Items or out of the current outfit. Returns null when the
        /// drop is refused, otherwise whether the dragged rows stay where they are.
        /// </summary>
        public static bool? DropEffect(IReadOnlyList<InventoryTreeNodeViewModel> dragged, InventoryTreeNodeViewModel? destination)
        {
            if (destination is { IsFolder: true, IsFolderLink: false, Source: InventorySource.Personal, PreferredType: CurrentOutfitFolderType })
            {
                return CurrentOutfitDropAccepted(dragged) ? true : null;
            }

            if (destination is not { IsFolder: true, IsFolderLink: false, Source: InventorySource.Personal } || destination.PreferredType == 46
                || dragged.Count == 0)
            {
                return null;
            }

            if (destination.PreferredType is InboxFolderType or LostAndFoundFolderType
                || dragged.Any(static node => node.ParentFolder?.PreferredType == CurrentOutfitFolderType))
            {
                return null;
            }

            if (destination.PreferredType is FavoritesFolderType or SavedOutfitFolderType)
            {
                return dragged.All(node => node.ParentId != destination.Id && StaysWhenDroppedOn(node, destination.PreferredType)) ? true : null;
            }

            if (IsBelowMyOutfits(destination))
            {
                if (dragged.Any(static node => node.IsFolder == false || node.IsFolderLink))
                {
                    return null;
                }

                // Folders from elsewhere become outfits of links; a mix with rows that move cannot be shown as one effect.
                var outfits = dragged.Count(static node => BecomesOutfit(node));
                if (outfits > 0)
                {
                    return outfits == dragged.Count ? true : null;
                }
            }

            var copy = false;
            var anyChange = false;
            foreach (var node in dragged)
            {
                if (node.IsPlaceholder || node.IsLoadMore)
                {
                    return null;
                }

                if (node.Source == InventorySource.Library)
                {
                    if (destination.IsInTrash || (node.IsFolder && node.IsFolderLink == false && node.IsRoot))
                    {
                        return null;
                    }

                    copy = true;
                    anyChange = true;
                    continue;
                }

                if (node.Source != InventorySource.Personal || IsKeptInPlace(node))
                {
                    return null;
                }

                if (node.IsFolder && node.IsFolderLink == false)
                {
                    if (node.IsRoot || IsProtectedFolderType(node.PreferredType) || IsFolderAtOrBelow(destination, node.Id))
                    {
                        return null;
                    }
                }

                anyChange |= node.ParentId != destination.Id;
            }

            return anyChange ? copy : null;
        }

        /// <summary>
        /// Whether a drop on Favorites copies this row (can_move_to_landmarks, llinventoryfunctions.cpp:2307-2321) or a drop
        /// on an outfit links it (can_move_to_outfit, :2273-2303; pictures are refused there as well).
        /// </summary>
        private static bool StaysWhenDroppedOn(InventoryTreeNodeViewModel node, int folderType)
        {
            if (node.Source != InventorySource.Personal || node.IsItem == false || node.IsFolderLink)
            {
                return false;
            }

            return folderType == FavoritesFolderType
                ? node.IsLandmark
                : CanWearOrAdd(node) && (node.IsObject && ((node.Item?.Flags ?? 0) & CoalescedObjectFlag) != 0) == false;
        }

        /// <summary>My Outfits itself or a folder in it.</summary>
        private static bool IsBelowMyOutfits(InventoryTreeNodeViewModel folder)
        {
            for (var node = folder; node is not null; node = node.ParentFolder)
            {
                if (node.PreferredType == MyOutfitsFolderType)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether a drop below My Outfits makes an outfit of links from this row: an ordinary folder from elsewhere. One
        /// that holds folders moves instead, and only groups outfits (llinventorybridge.cpp:2786-2823). What the folder
        /// holds is checked when it is dropped, because it may not be loaded yet.
        /// </summary>
        private static bool BecomesOutfit(InventoryTreeNodeViewModel node)
        {
            return node.Source == InventorySource.Personal && node.IsFolder && node.IsFolderLink == false && node.IsRoot == false
                && node.PreferredType == -1 && node.Subfolders.Count == 0 && IsBelowMyOutfits(node) == false;
        }

        private const int FavoritesFolderType = 23;

        /// <summary>Also the asset type of a landmark: a kind and its folder share the number.</summary>
        private const int LandmarksFolderType = 3;
        private const int InboxFolderType = 50;
        private const int CurrentOutfitFolderType = 46;
        private const int CoalescedObjectFlag = 0x200000;

        /// <summary>
        /// Drops into the Current Outfit folder wear rather than move (llinventorybridge.cpp:5808-5812 and 5901-5903 for
        /// items, 2826-2828 and 3092-3100 for folders). Every dragged row must be a personal item that
        /// can_move_to_outfit accepts (llinventoryfunctions.cpp:2273-2303: a wearable, gesture or single object that is
        /// not worn yet), or a plain or outfit folder that is not a link. Rows already in the COF cannot be dragged out of it.
        /// </summary>
        public static bool CurrentOutfitDropAccepted(IReadOnlyList<InventoryTreeNodeViewModel> dragged)
        {
            if (dragged.Count == 0)
            {
                return false;
            }

            foreach (var node in dragged)
            {
                if (node.IsPlaceholder || node.IsLoadMore || node.Source != InventorySource.Personal
                    || node.ParentFolder?.PreferredType == CurrentOutfitFolderType)
                {
                    return false;
                }

                if (node.IsFolder)
                {
                    if (node.IsFolderLink || node.IsRoot || node.PreferredType is not (-1 or 47))
                    {
                        return false;
                    }

                    continue;
                }

                if (CanWearOrAdd(node) == false || node.IsWorn == true
                    || (node.IsObject && ((node.Item?.Flags ?? 0) & CoalescedObjectFlag) != 0))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// LLFolderBridge::dropToOutfit wears each item with replace (wearItemOnAvatar(id, true, true)); a dropped folder is
        /// added to the outfit (wearInventoryCategory(cat, false, append = true)).
        /// </summary>
        private async Task DropIntoCurrentOutfitAsync(IReadOnlyList<InventoryTreeNodeViewModel> dragged)
        {
            var items = dragged.Where(node => node.IsFolder == false).ToList();
            if (items.Count == 1)
            {
                await WearNodeAsync(items[0], replace: true).ConfigureAwait(true);
            }
            else if (items.Count > 1)
            {
                await WearTargetsAsync(items, replace: true).ConfigureAwait(true);
            }

            foreach (var folder in dragged.Where(node => node.IsFolder))
            {
                await WearFolderNodeAsync(folder, OutfitFolderMode.Add).ConfigureAwait(true);
            }
        }

        /// <summary>Moves (personal) or copies (Library) dragged rows into a folder, then reloads the touched folders.</summary>
        public async Task DropAsync(IReadOnlyList<InventoryTreeNodeViewModel> dragged, InventoryTreeNodeViewModel destination, bool goThere = true)
        {
            if (_owner.Client is not { } client || DropEffect(dragged, destination) is null)
            {
                return;
            }

            if (destination.PreferredType == CurrentOutfitFolderType)
            {
                await DropIntoCurrentOutfitAsync(dragged).ConfigureAwait(true);
                return;
            }

            var touched = new List<InventoryTreeNodeViewModel> { destination };
            var done = 0;
            var madeOutfit = false;
            IsBusy = true;
            try
            {
                var links = new List<InventoryMovedItem>();
                foreach (var node in dragged.Where(node => node.ParentId != destination.Id || node.Source == InventorySource.Library))
                {
                    if (node.ParentFolder is { } parent && touched.Contains(parent) == false)
                    {
                        touched.Add(parent);
                    }

                    if (node.Source == InventorySource.Library)
                    {
                        if (node.IsFolder)
                        {
                            await client.Inventory.CopyLibraryFolderAsync(node.Id, destination.Id, copySubfolders: true, _owner.SessionToken).ConfigureAwait(true);
                        }
                        else
                        {
                            await client.Inventory.CopyItemAsync(node.TargetId, destination.Id, InventorySource.Library, _owner.SessionToken).ConfigureAwait(true);
                        }
                    }
                    else if (IsBelowMyOutfits(destination) && BecomesOutfit(node))
                    {
                        AddOutfitRow(await client.Appearance.CreateOutfitFromFolderAsync(node.Id, destination.Id, _owner.SessionToken).ConfigureAwait(true), destination);
                        madeOutfit = true;
                    }
                    else if (node.IsFolder && node.IsFolderLink == false)
                    {
                        await client.Inventory.MoveFolderAsync(node.Id, destination.Id, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                        MoveFolderNode(node, destination);
                    }
                    else if (destination.PreferredType == SavedOutfitFolderType)
                    {
                        await client.Inventory.CreateItemLinkAsync(destination.Id, node.TargetId, _owner.SessionToken).ConfigureAwait(true);
                    }
                    else if (destination.PreferredType == FavoritesFolderType)
                    {
                        await client.Inventory.CopyItemAsync(node.TargetId, destination.Id, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                    }
                    else if (node.IsLink)
                    {
                        // Links are inventory items of their own: one batched MoveInventoryItem (LLViewerInventoryItem::updateParentOnServer).
                        links.Add(new InventoryMovedItem(node.Id, destination.Id, string.Empty));
                    }
                    else
                    {
                        await client.Inventory.MoveItemAsync(node.TargetId, destination.Id, _owner.SessionToken).ConfigureAwait(true);
                    }

                    done++;
                }

                for (var start = 0; start < links.Count; start += byte.MaxValue)
                {
                    await client.Inventory.MoveItemsAsync(links.Skip(start).Take(byte.MaxValue).ToArray(), cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
            finally
            {
                IsBusy = false;
            }

            if (done == 0)
            {
                return;
            }

            var verb = destination.PreferredType == SavedOutfitFolderType ? "Linked"
                : destination.PreferredType == FavoritesFolderType || dragged.Any(node => node.Source == InventorySource.Library) ? "Copied" : "Moved";
            var status = done == 1 ? $"{verb} {dragged[0].Name} to {destination.Name}." : $"{verb} {done} items to {destination.Name}.";
            if (madeOutfit)
            {
                status = done == 1 ? $"Made the outfit {dragged[0].Name}. The folder is unchanged." : $"Made {done} outfits. The folders are unchanged.";
            }

            SelectedNodes.Clear();
            SelectedNode = goThere ? destination : null;
            foreach (var folder in touched.Where(folder => folder.IsLoaded))
            {
                await ReloadFolderAsync(folder).ConfigureAwait(true);
            }

            Status = status;
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        /// <summary>Says here how a drop went that another window carried out.</summary>
        public void ShowDropResult(InventoryViewModel from)
        {
            Status = from.Status;
            ErrorMessage = from.ErrorMessage;
        }

        private Task MoveSelectedAsync() => MoveOrCopyAsync(copy: false);
        private Task CopySelectedAsync() => MoveOrCopyAsync(copy: true);

        private async Task MoveOrCopyAsync(bool copy)
        {
            var client = _owner.Client;
            if (client is null || PickFolderAsync is null || SelectedNode is not { IsItem: true } node)
            {
                return;
            }

            var personalRoots = Roots.Where(root => root.Source == InventorySource.Personal).ToArray();
            var destination = await PickFolderAsync(personalRoots).ConfigureAwait(true);
            if (destination is null)
            {
                return;
            }

            if (destination.Id == node.ParentId)
            {
                Status = "The item is already in that folder.";
                return;
            }

            try
            {
                if (copy == true)
                {
                    await client.Inventory.CopyItemAsync(node.TargetId, destination.Id, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                }
                else
                {
                    await client.Inventory.MoveItemAsync(node.TargetId, destination.Id, _owner.SessionToken).ConfigureAwait(true);
                }

                Status = $"{(copy ? "Copied" : "Moved")} {node.Name} to {destination.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                if (node.ParentFolder is { } sourceFolder)
                {
                    SelectedNode = sourceFolder;
                    await ReloadFolderAsync(sourceFolder).ConfigureAwait(true);
                }

                if (destination.IsLoaded == true)
                {
                    await ReloadFolderAsync(destination).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task LoadMoreSelectedAsync()
        {
            if (SelectedNode is { IsLoadMore: true } node)
            {
                await LoadMoreAsync(node).ConfigureAwait(true);
            }
        }

        private Task LoadMoreAsync(InventoryTreeNodeViewModel loadMore)
        {
            var folder = loadMore.ParentFolder;
            if (folder is null)
            {
                return Task.CompletedTask;
            }

            folder.AppendItemPage(ItemPageSize);
            ApplyWornMarks(folder);
            ApplyFilter();
            Status = DescribeFolderContents(folder);
            SelectedNode = folder.Children.LastOrDefault(child => child.IsLoadMore == true) ?? folder;
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            RaiseNodeCommands();
            return Task.CompletedTask;
        }

        private async Task NewFolderAsync()
        {
            if (_owner.Client is not { } client || SelectedFolderForCreate is not { } folder)
            {
                return;
            }

            var name = await PromptAsync("New folder", "Folder name").ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            try
            {
                var created = await client.Inventory.CreateFolderAsync(folder.Id, name, _owner.SessionToken).ConfigureAwait(true);
                var node = InventoryTreeNodeViewModel.Folder(
                    this,
                    created.Id,
                    created.ParentId,
                    string.IsNullOrWhiteSpace(created.Name) ? name : created.Name,
                    folder.Source,
                    created.PreferredType,
                    folder,
                    created.Version);
                AddSubfolderIndexed(folder, node);
                folder.IsExpanded = true;
                node.IsExpanded = true;
                SelectedNode = node;
                ApplyFilter();
                Status = $"Created folder {node.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task NewNotecardAsync()
        {
            await CreateEditorItemAsync(EditorKind.Notecard).ConfigureAwait(true);
        }

        private async Task NewScriptAsync()
        {
            await CreateEditorItemAsync(EditorKind.Script).ConfigureAwait(true);
        }

        private async Task CreateEditorItemAsync(EditorKind kind)
        {
            if (_owner.Client is not { } client || SelectedFolderForCreate is not { } folder)
            {
                return;
            }

            var name = await PromptAsync(kind == EditorKind.Notecard ? "New notecard" : "New script", "Name").ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            try
            {
                // create_new_item uses the category's next-owner mask, then set_default_permissions adds group/everyone.
                var category = kind == EditorKind.Notecard ? PermissionDefaultsCategory.Notecards : PermissionDefaultsCategory.Scripts;
                var nextOwnerMask = _owner.GetPermissionDefaults(category).NextOwnerMask;
                var item = kind == EditorKind.Notecard
                    ? await client.Inventory.CreateNotecardAsync(folder.Id, name, cancellationToken: _owner.SessionToken, nextOwnerMask: nextOwnerMask).ConfigureAwait(true)
                    : await client.Inventory.CreateScriptAsync(folder.Id, name, cancellationToken: _owner.SessionToken, nextOwnerMask: nextOwnerMask).ConfigureAwait(true);
                await _owner.ApplyCreatedItemDefaultsAsync(client, item, category).ConfigureAwait(true);
                // The folder's cached contents may still match its old version; merge the new item in
                // before the cache-first reload so the row appears immediately.
                _owner.InventoryCache.RememberItemInFolder(folder.Id, item, folder.Source);
                folder.IsExpanded = true;
                folder.AddItems([item], [], ItemPageSize, reset: false);
                ApplyWornMarks(folder);
                ApplyFilter();
                var problem = kind == EditorKind.Script
                    ? await _owner.StartNewScriptAsync(client, item.Id, item.Name, ScriptLanguage.Lsl, null, _owner.SessionToken).ConfigureAwait(true)
                    : null;
                Status = $"Created {item.Name}.{(problem is null ? string.Empty : $" {problem}")}";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                var node = FindItemNode(folder, item.Id);
                if (node is not null)
                {
                    SelectedNode = node;
                }

                OpenEditorRequested?.Invoke(this, new InventoryEditorRequest(item.Id, item.Name, kind, InventorySource.Personal));
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private static InventoryTreeNodeViewModel? FindItemNode(InventoryTreeNodeViewModel folder, Guid itemId)
        {
            foreach (var child in folder.ItemNodes)
            {
                if (child.IsItem == true && child.TargetId == itemId)
                {
                    return child;
                }
            }

            return null;
        }

        /// <summary>Applies a saved item name to the matching loaded row without reloading the tree.</summary>
        public void ApplyItemProperties(Guid itemId, string name, InventorySource source)
        {
            foreach (var root in Roots)
            {
                if (root.Source == source && FindItemRecursive(root, itemId) is { } node)
                {
                    node.ApplyRename(name);
                    return;
                }
            }

            static InventoryTreeNodeViewModel? FindItemRecursive(InventoryTreeNodeViewModel folder, Guid itemId)
            {
                if (FindItemNode(folder, itemId) is { } direct)
                {
                    return direct;
                }

                foreach (var child in folder.FolderChildren)
                {
                    if (FindItemRecursive(child, itemId) is { } nested)
                    {
                        return nested;
                    }
                }

                return null;
            }
        }

        private async Task PurgeTrashAsync()
        {
            if (_owner.Client is not { } client || _owner.ConfirmAsync is null)
            {
                return;
            }

            var trash = FindTrashFolder();
            if (trash is null)
            {
                Status = "The Trash folder was not found.";
                return;
            }

            var confirmed = await _owner.ConfirmAsync(
                "Empty Trash?",
                (_owner.CountTrash()?.Describe() is { } content ? $"Everything in your Trash folder ({content})" : "Every item in your Trash folder")
                    + " will be permanently deleted. This cannot be undone.").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Inventory.PurgeTrashAsync(_owner.SessionToken).ConfigureAwait(true);
                Status = "Trash emptied.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                if (trash.IsLoaded == true)
                {
                    await LoadFolderAsync(trash).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task WearFolderReplaceAsync()
        {
            await WearFolderAsync(OutfitFolderMode.Replace).ConfigureAwait(true);
        }

        private async Task WearFolderAddAsync()
        {
            await WearFolderAsync(OutfitFolderMode.Add).ConfigureAwait(true);
        }

        private Task WearFolderAsync(OutfitFolderMode mode) => WearFolderNodeAsync(SelectedNode, mode);

        private async Task WearFolderNodeAsync(InventoryTreeNodeViewModel? node, OutfitFolderMode mode)
        {
            if (_owner.Client is not { } client || node is not { IsFolder: true } folder)
            {
                return;
            }

            try
            {
                var result = await client.Appearance.ApplyFolderAsync(folder.Id, mode, _owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                Status = $"{(mode == OutfitFolderMode.Replace ? "Wearing" : "Added")} outfit folder {folder.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task RefreshOutfitAsync()
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            IsOutfitBusy = true;
            try
            {
                var contents = await client.Appearance.FetchCurrentOutfitAsync(_owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(contents).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
            finally
            {
                IsOutfitBusy = false;
            }
        }

        /// <summary>
        /// Resolves link targets before showing a freshly changed outfit. The outfit endpoints can return
        /// links without embedded item metadata, which would otherwise render as "Item (unknown)".
        /// </summary>
        private async Task ApplyOutfitWithResolutionAsync(InventoryContents contents)
        {
            if (_owner.Client is null)
            {
                ApplyOutfitContents(contents, []);
                return;
            }

            var links = await ResolveMissingLinkItemsAsync(
                contents.Links,
                InventorySource.Personal,
                _owner.SessionToken,
                maximumDetails: 200).ConfigureAwait(true);
            var resolved = contents with { Links = links };
            var attachments = await ResolveUnlinkedAttachmentsAsync(resolved, _owner.SessionToken).ConfigureAwait(true);
            ApplyOutfitContents(resolved, attachments);
        }

        /// <summary>
        /// The simulator's AvatarAppearance attachment rows carry attachment object UUIDs, while the
        /// Current Outfit folder does not always contain links for script-attached or legacy objects.
        /// Correlate those object UUIDs with each object's AttachItemID name-value so the attached
        /// inventory item and its tree row are marked worn.
        /// </summary>
        private async Task<IReadOnlyList<OutfitAttachmentInfo>> ResolveUnlinkedAttachmentsAsync(InventoryContents contents, CancellationToken token)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return [];
            }

            var knownItems = contents.Links.Select(link => link.TargetId)
                .Concat(contents.Items.Select(item => item.Id))
                .ToHashSet();
            var selfLocalId = client.Avatar.LocalId;
            var selfIds = client.Appearance.Self?.Attachments
                .Select(attachment => attachment.ObjectId)
                .ToHashSet()
                ?? [];
            var appearancePoints = client.Appearance.Self?.Attachments
                .GroupBy(attachment => attachment.ObjectId)
                .ToDictionary(group => group.Key, group => (AttachmentPoint)group.First().AttachmentPoint)
                ?? [];
            // AvatarAppearance can omit an attachment that is still parented to this avatar, such
            // as a scripted or legacy object. The object update's parent local id and AttachItemID
            // identify it as ours even when the appearance list does not.
            var observed = client.Objects.GetObserved()
                .Where(snapshot => snapshot.AttachmentItemId != Guid.Empty
                    && snapshot.AttachmentState is > 0
                    && (selfIds.Contains(snapshot.Id)
                        || (selfLocalId != 0 && snapshot.ParentLocalId == selfLocalId)))
                .GroupBy(snapshot => snapshot.Id)
                .Select(group => group.First())
                .ToArray();
            var resolved = new List<OutfitAttachmentInfo>();
            foreach (var root in observed)
            {
                if (knownItems.Add(root.AttachmentItemId) == false)
                {
                    continue;
                }

                var point = root.AttachmentState is { } state
                    ? AttachmentStateCodec.Decode(state)
                    : appearancePoints.GetValueOrDefault(root.Id, AttachmentPoint.Default);
                var item = FindCachedInventoryItem(root.AttachmentItemId);
                if (item is null)
                {
                    item = await FetchAttachmentItemAsync(client, root.AttachmentItemId, token).ConfigureAwait(true);
                }

                var name = item?.Name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = root.Properties?.Name ?? root.Text;
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    try
                    {
                        var properties = await client.Objects
                            .GetPropertiesAsync(root.Id, token)
                            .ConfigureAwait(true);
                        name = properties.Name;
                    }
                    catch (Exception) when (token.IsCancellationRequested == false)
                    {
                        // The item name above and the fallback below still identify the attachment.
                    }
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    name = "Unnamed attachment";
                }

                resolved.Add(new OutfitAttachmentInfo(root.Id, root.AttachmentItemId, name, point, item));
            }

            return resolved;
        }

        private InventoryItem? FindCachedInventoryItem(Guid itemId)
        {
            if (_owner.InventoryCache.TryGetItem(InventorySource.Personal, itemId, out var personal))
            {
                return personal;
            }

            return _owner.InventoryCache.TryGetItem(InventorySource.Library, itemId, out var library) ? library : null;
        }

        private async Task<InventoryItem?> FetchAttachmentItemAsync(SecondLifeClient client, Guid itemId, CancellationToken token)
        {
            foreach (var source in new[] { InventorySource.Personal, InventorySource.Library })
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    var details = await client.Inventory
                        .FetchItemDetailsAsync(itemId, source, timeout.Token)
                        .ConfigureAwait(true);
                    _owner.InventoryCache.RememberItem(details.Item, source);
                    return details.Item;
                }
                catch (Exception) when (token.IsCancellationRequested == false)
                {
                    // A Current Outfit refresh must still complete when one attachment item cannot be read.
                }
            }

            return null;
        }

        private void ApplyOutfitContents(InventoryContents contents, IReadOnlyList<OutfitAttachmentInfo> unlinkedAttachments)
        {
            if (_shownOutfit is { } shown && shown.Id == contents.Folder.Id && contents.Folder.Version < shown.Version)
            {
                // Its items took longer to look up than those of a later change
                return;
            }

            _shownOutfit = contents.Folder;
            var layers = OutfitLayers.Find(contents.Links);
            var entries = new List<OutfitEntryViewModel>();
            _wornItemIds.Clear();
            _wornDetails.Clear();
            foreach (var link in contents.Links)
            {
                var resolvedLink = link.Item is null
                    && link.IsFolderLink == false
                    && _owner.InventoryCache.TryGetItem(InventorySource.Personal, link.TargetId, out var cachedTarget)
                    ? link with { Item = cachedTarget }
                    : link;
                var item = resolvedLink.Item;
                var name = string.IsNullOrWhiteSpace(link.Name) ? item?.Name ?? "Unnamed item" : link.Name;
                var kind = "Worn item";
                if (link.IsFolderLink == true)
                {
                    kind = "Folder link";
                }
                else if (item is not null)
                {
                    kind = InventoryText.AssetKind(item.AssetType, item.InventoryType);
                }

                var point = FindAttachmentPoint(link.TargetId);
                var wornDetail = DescribeWorn(item, link.TargetId, point);
                OutfitLayer? layer = layers.TryGetValue(link.Id, out var found) ? found : null;
                if (layer is { Count: > 1 } several)
                {
                    wornDetail += $", layer {several.Index + 1} of {several.Count}{(several.Index == 0 ? " (next to the skin)" : string.Empty)}";
                }

                entries.Add(new OutfitEntryViewModel(link.Id, link.TargetId, name, kind, item, wornDetail, attachmentPoint: point, layer: layer));
                _wornItemIds.Add(link.TargetId);
                _wornDetails[link.TargetId] = wornDetail;
            }

            if (contents.Links.Count == 0)
            {
                foreach (var item in contents.Items)
                {
                    var kind = InventoryText.AssetKind(item.AssetType, item.InventoryType);
                    var point = FindAttachmentPoint(item.Id);
                    var wornDetail = DescribeWorn(item, item.Id, point);
                    entries.Add(new OutfitEntryViewModel(item.Id, item.Id, item.Name, kind, item, wornDetail, attachmentPoint: point));
                    _wornItemIds.Add(item.Id);
                    _wornDetails[item.Id] = wornDetail;
                }
            }

            foreach (var attachment in unlinkedAttachments)
            {
                if (_wornItemIds.Add(attachment.ItemId) == false)
                {
                    continue;
                }

                var kind = attachment.Item is not null
                    ? InventoryText.AssetKind(attachment.Item.AssetType, attachment.Item.InventoryType)
                    : "Attachment";
                var wornDetail = $"attached to {AttachmentPoints.Find(attachment.Point)?.Name ?? InventoryText.AttachmentPointName(attachment.Point)}";
                entries.Add(new OutfitEntryViewModel(
                    attachment.ItemId,
                    attachment.ItemId,
                    attachment.Name,
                    kind,
                    attachment.Item,
                    wornDetail,
                    attachment.ObjectId,
                    attachment.Point));
                _wornDetails[attachment.ItemId] = wornDetail;
            }

            CurrentOutfit.Clear();
            foreach (var entry in ArrangeOutfit(entries))
            {
                CurrentOutfit.Add(entry);
            }

            foreach (var root in Roots)
            {
                root.RefreshWornState(_wornItemIds, _wornDetails);
            }

            OutfitStatus = CurrentOutfit.Count == 0
                ? "Current outfit is empty."
                : $"Current outfit: {CurrentOutfit.Count} worn item{(CurrentOutfit.Count == 1 ? string.Empty : "s")}.";
            ApplyOutfitFilter();
            OnPropertyChanged(nameof(SelectedSummary));
            RaiseNodeCommands();
            RaiseOutfitCommands();
        }

        private void ApplyWornMarks(InventoryTreeNodeViewModel node)
        {
            node.RefreshWornState(_wornItemIds, _wornDetails);
        }

        /// <summary>The worn mark of one newly built item row (a later page of a large folder).</summary>
        internal void ApplyWornMark(InventoryTreeNodeViewModel row)
        {
            if (row.IsItem)
            {
                row.SetWorn(_wornItemIds.Contains(row.TargetId), _wornDetails.GetValueOrDefault(row.TargetId));
            }
        }

        private string DescribeWorn(InventoryItem? item, Guid itemId, AttachmentPoint? point = null)
        {
            point ??= FindAttachmentPoint(itemId);
            if (point is { } attachedPoint)
            {
                var name = AttachmentPoints.Find(attachedPoint)?.Name ?? InventoryText.AttachmentPointName(attachedPoint);
                return $"attached to {name}";
            }

            if (item?.Flags is { } flags && item.AssetType is 5 or 13)
            {
                return $"worn as {InventoryText.WearableLayerName(flags & 0xff)}";
            }

            if (item?.AssetType == 21)
            {
                return "gesture active";
            }

            return item?.AssetType == 6 || item?.InventoryType is 6 or 17
                ? "attachment point not reported"
                : "worn";
        }

        /// <summary>Reads the attachment point from the simulator's observed attachment state.</summary>
        public AttachmentPoint? FindAttachmentPoint(Guid itemId)
        {
            if (_owner.Client is not { } client)
            {
                return null;
            }

            var observed = client.Objects.GetObserved()
                .FirstOrDefault(candidate => candidate.AttachmentItemId == itemId && candidate.AttachmentState is > 0);
            return observed?.AttachmentState is { } state ? AttachmentStateCodec.Decode(state) : null;
        }

        private void ApplyOutfitFilter()
        {
            var text = OutfitFilterText.Trim();

            // Emptying the list clears its selection
            var selected = SelectedOutfitEntry?.ItemId;
            FilteredCurrentOutfit.Clear();
            foreach (var entry in CurrentOutfit)
            {
                if (text.Length > 0
                    && entry.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) == false
                    && entry.KindText.Contains(text, StringComparison.CurrentCultureIgnoreCase) == false)
                {
                    continue;
                }

                if (MatchesOutfitTypeFilter(entry) == false)
                {
                    continue;
                }

                FilteredCurrentOutfit.Add(entry);
            }

            SelectedOutfitEntry = selected is null ? null : FilteredCurrentOutfit.FirstOrDefault(entry => entry.ItemId == selected);
            OnPropertyChanged(nameof(HasOutfitFilter));
            OnPropertyChanged(nameof(OutfitFilterStatus));
        }

        private bool MatchesOutfitTypeFilter(OutfitEntryViewModel entry)
        {
            return OutfitTypeFilterIndex switch
            {
                0 => true,
                1 => entry.IsAttachment,
                2 => entry.IsClothing,
                3 => entry.IsBodyPart,
                4 => entry.IsGesture,
                5 => entry.IsAttachment == false
                    && entry.IsClothing == false
                    && entry.IsBodyPart == false
                    && entry.IsGesture == false,
                _ => true,
            };
        }

        private async Task FindOriginalSelectedAsync()
        {
            if (SelectedNode is { IsLink: true } node)
            {
                await FindOriginalAsync(node).ConfigureAwait(true);
            }
        }

        /// <summary>Selects the base item or folder a link row points at, loading its folder if needed.</summary>
        public async Task FindOriginalAsync(InventoryTreeNodeViewModel link)
        {
            if (link.IsLink == false || link.TargetId == Guid.Empty)
            {
                return;
            }

            // A link-only filter hides the base item, so clear it before revealing the original.
            if (IsLinkFilterActive == true)
            {
                ClearLinkFilter(announce: false);
            }

            var revealed = await ShowOriginalAsync(link.Source, link.TargetId, link.IsFolderLink).ConfigureAwait(true);
            Status = revealed == true
                ? $"Showed the original {link.Name}."
                : $"The original for {link.Name} could not be found in {link.Source} inventory.";
            _owner.Announcer.Announce(Status, revealed == true ? AnnouncementPriority.Polite : AnnouncementPriority.Assertive);
        }

        /// <summary>
        /// Selects an item by id in the tree, for <c>secondlife:///app/inventory/&lt;id&gt;/select</c>
        /// (LLInventoryHandler, llinventorybridge.cpp; menu_url_inventory.xml "Show Inventory Item").
        /// </summary>
        public async Task<bool> ShowItemByIdAsync(Guid itemId)
        {
            if (itemId == Guid.Empty)
            {
                return false;
            }

            // A link can open the inventory itself: wait for the folders, whose load also selects the root folder.
            if (_treeLoaded is null)
            {
                _ = InitializeAsync();
            }

            await (_treeLoaded?.Task ?? Task.CompletedTask).ConfigureAwait(true);

            // An item in a folder that was never opened is not in the cache, so then both inventories are asked.
            InventorySource[] sources = _owner.InventoryCache.TryGetItem(InventorySource.Personal, itemId, out _) ? [InventorySource.Personal]
                : _owner.InventoryCache.TryGetItem(InventorySource.Library, itemId, out _) ? [InventorySource.Library]
                : [InventorySource.Personal, InventorySource.Library];
            var revealed = false;
            foreach (var source in sources)
            {
                try
                {
                    revealed = await ShowOriginalAsync(source, itemId, isFolder: false).ConfigureAwait(true);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    DiagnosticsHub.Record("chat-link", "Inventory item lookup failed.", new { source = source.ToString(), error = ErrorText.Describe(exception) });
                }

                if (revealed == true)
                {
                    break;
                }
            }

            Status = revealed == true
                ? "Showed the item in the inventory."
                : "The item could not be found in the loaded inventory.";
            _owner.Announcer.Announce(Status, revealed == true ? AnnouncementPriority.Polite : AnnouncementPriority.Assertive);
            return revealed;
        }

        /// <summary>Reveals a Current Outfit row's base item in the Inventory tab.</summary>
        public async Task ShowOutfitEntryInInventoryAsync(OutfitEntryViewModel entry)
        {
            if (entry.ItemId == Guid.Empty)
            {
                return;
            }

            var source = _owner.InventoryCache.TryGetItem(InventorySource.Personal, entry.ItemId, out _)
                ? InventorySource.Personal
                : InventorySource.Library;
            var revealed = await ShowOriginalAsync(source, entry.ItemId, isFolder: false).ConfigureAwait(true);
            Status = revealed == true
                ? $"Showed {entry.Name} in the inventory."
                : $"{entry.Name} could not be found in the loaded inventory.";
            _owner.Announcer.Announce(Status, revealed == true ? AnnouncementPriority.Polite : AnnouncementPriority.Assertive);
        }

        private async Task<bool> RevealTargetAsync(InventorySource source, Guid targetId, bool isFolder)
        {
            if (_owner.Client is not { } client)
            {
                return false;
            }

            InventoryTreeNodeViewModel? target;
            if (isFolder == true)
            {
                target = FindFolderNode(targetId, source);
                if (target is null)
                {
                    return false;
                }

                ExpandAncestors(target);
                SelectedNode = target;
                return true;
            }

            InventoryTreeNodeViewModel? item = null;
            var hasCached = _owner.InventoryCache.TryGetItem(source, targetId, out var cached);
            if (hasCached)
            {
                item = await RevealInFolderAsync(cached.ParentId, source, targetId).ConfigureAwait(true);
            }

            if (item is null)
            {
                // No cache row, or a stale one: an item moved since it was cached (Trash, Restore, a move elsewhere)
                // still names its old folder, so ask the service for the current parent.
                var details = await client.Inventory
                    .FetchItemDetailsAsync(targetId, source, _owner.SessionToken)
                    .ConfigureAwait(true);
                if (hasCached == false || details.Item.ParentId != cached.ParentId)
                {
                    item = await RevealInFolderAsync(details.Item.ParentId, source, targetId).ConfigureAwait(true);
                }
            }

            if (item is null)
            {
                return false;
            }

            ApplyFilter();
            SelectedNode = item;
            return true;
        }

        private async Task<InventoryTreeNodeViewModel?> RevealInFolderAsync(Guid parentId, InventorySource source, Guid targetId)
        {
            var folder = FindFolderNode(parentId, source);
            if (folder is null)
            {
                return null;
            }

            ExpandAncestors(folder);
            folder.IsExpanded = true;
            if (folder.IsLoaded == false)
            {
                await LoadFolderAsync(folder).ConfigureAwait(true);
            }

            var item = FindBaseItemNode(folder, targetId);
            // The item may sit behind the 200-row page limit; add pages until it appears.
            var pages = 0;
            while (item is null && folder.HasMoreItems == true && pages < 100)
            {
                folder.AppendItemPage(ItemPageSize);
                pages++;
                item = FindBaseItemNode(folder, targetId);
            }

            if (item is null && folder.IsLoaded == true)
            {
                // A row loaded before the item arrived (a Take, an accepted offer) is stale: reload it once.
                await LoadFolderAsync(folder, refresh: true).ConfigureAwait(true);
                item = FindBaseItemNode(folder, targetId);
                for (var page = 0; item is null && folder.HasMoreItems == true && page < 100; page++)
                {
                    folder.AppendItemPage(ItemPageSize);
                    item = FindBaseItemNode(folder, targetId);
                }
            }

            return item;
        }

        private InventoryTreeNodeViewModel? FindFolderNode(Guid folderId, InventorySource source)
        {
            // The index holds the first folder with this id in tree order, so a source match there
            // is also the first id and source match a full walk would find.
            if (FindFolder(folderId) is { } indexed && indexed.Source == source)
            {
                return indexed;
            }

            foreach (var root in Roots)
            {
                var found = FindFolderNode(root, folderId, source);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private static InventoryTreeNodeViewModel? FindFolderNode(InventoryTreeNodeViewModel node, Guid folderId, InventorySource source)
        {
            if (node.IsFolder == true && node.Source == source && node.Id == folderId)
            {
                return node;
            }

            foreach (var child in node.Subfolders)
            {
                var found = FindFolderNode(child, folderId, source);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private static InventoryTreeNodeViewModel? FindBaseItemNode(InventoryTreeNodeViewModel folder, Guid targetId)
        {
            return folder.ItemNodes.FirstOrDefault(node => node.IsItem == true && node.IsLink == false && node.TargetId == targetId);
        }

        private static void ExpandAncestors(InventoryTreeNodeViewModel node)
        {
            var current = node.ParentFolder;
            while (current is not null)
            {
                current.IsExpanded = true;
                current = current.ParentFolder;
            }
        }

        private async Task FindAllLinksSelectedAsync()
        {
            if (SelectedNode is { } node)
            {
                await FindAllLinksAsync(node).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Shows only link rows that point at the selected item or folder. Folders that contain a
        /// known link are expanded and loaded so the matching rows are actually present in the tree.
        /// </summary>
        public async Task FindAllLinksAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner.Client is not { } client || node.IsPlaceholder == true || node.IsLoadMore == true)
            {
                return;
            }

            var targetId = node.IsLink == true ? node.TargetId : node.IsFolder == true ? node.Id : node.TargetId;
            if (targetId == Guid.Empty)
            {
                return;
            }

            var isFolder = node.IsLink == true ? node.IsFolderLink : node.IsFolder;
            _linkFilterTargetId = targetId;
            _linkFilterTargetIsFolder = isFolder;
            _linkFilterName = node.Name;
            _linkFilterMatchCount = 0;
            ApplyAllCachedFolders();

            var cachedLinks = _owner.InventoryCache.FindLinksTo(targetId, isFolder, InventorySource.Personal);
            foreach (var folderId in cachedLinks.Select(link => link.ParentId).Where(id => id != Guid.Empty).Distinct())
            {
                var folder = FindFolderNode(folderId, InventorySource.Personal);
                if (folder is null)
                {
                    continue;
                }

                ExpandAncestors(folder);
                folder.IsExpanded = true;
                if (folder.IsLoaded == false)
                {
                    await LoadFolderAsync(folder).ConfigureAwait(true);
                }
            }

            ApplyFilter();
            var matches = new List<InventoryTreeNodeViewModel>();
            foreach (var root in Roots)
            {
                CollectLinkMatches(root, targetId, isFolder, matches);
            }

            _linkFilterMatchCount = matches.Count;
            OnLinkFilterChanged();
            ApplyFilter();
            if (matches.Count == 0)
            {
                Status = $"No links to {node.Name} were found in the loaded or cached inventory.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                return;
            }

            ExpandAncestors(matches[0]);
            SelectedNode = matches[0];
            Status = LinkFilterStatus;
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        private static void CollectLinkMatches(
            InventoryTreeNodeViewModel node,
            Guid targetId,
            bool isFolder,
            ICollection<InventoryTreeNodeViewModel> matches)
        {
            foreach (var child in node.Subfolders)
            {
                CollectLinkMatches(child, targetId, isFolder, matches);
            }

            foreach (var item in node.ItemNodes)
            {
                if (item.IsLink == true && item.TargetId == targetId && item.IsFolderLink == isFolder)
                {
                    matches.Add(item);
                }
            }
        }

        private bool CanCopySelectionToClipboard() => SelectionTargets().Count > 0;

        private void CopySelectionToClipboard() => CopyNodesToClipboard(SelectionTargets());

        public void CopyNodeToClipboard(InventoryTreeNodeViewModel node) => CopyNodesToClipboard([node]);

        /// <summary>Personal items, links and movable folders can be cut; Library rows and protected folders cannot.</summary>
        public static bool IsCutTarget(InventoryTreeNodeViewModel node) =>
            node.Source == InventorySource.Personal && node.IsPlaceholder == false && node.IsLoadMore == false && IsKeptInPlace(node) == false
            && (node.IsItem || (node.IsFolder && node.IsRoot == false && IsProtectedFolderType(node.PreferredType) == false));

        private void CutSelectionToClipboard()
        {
            var targets = SelectionTargets().Where(IsCutTarget).ToList();
            if (targets.Count == 0)
            {
                return;
            }

            if (PutOnClipboard(targets) == 0)
            {
                return;
            }

            _cutNodes = targets;
            RaiseClipboardCommands();
            Status = targets.Count == 1 ? $"Cut {targets[0].Name}." : $"Cut {targets.Count} items.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        /// <summary>Copies one or several rows (LLFolderView::copy over the selection) to the inventory clipboard.</summary>
        public void CopyNodesToClipboard(IReadOnlyList<InventoryTreeNodeViewModel> nodes)
        {
            var count = PutOnClipboard(nodes);
            if (count == 0)
            {
                return;
            }

            Status = count == 1
                ? $"Copied {_clipboard[0].Name} to the inventory clipboard."
                : $"Copied {count} items to the inventory clipboard.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        /// <summary>How many were put there; with none it keeps what it had.</summary>
        private int PutOnClipboard(IReadOnlyList<InventoryTreeNodeViewModel> nodes)
        {
            _cutNodes = [];
            var entries = new List<InventoryClipboardEntry>(nodes.Count);
            foreach (var node in nodes)
            {
                if (node.IsPlaceholder == true || node.IsLoadMore == true)
                {
                    continue;
                }

                var targetId = node.IsLink == true ? node.TargetId : node.IsFolder == true ? node.Id : node.TargetId;
                if (targetId == Guid.Empty)
                {
                    continue;
                }

                var isFolder = node.IsLink == true ? node.IsFolderLink : node.IsFolder;
                entries.Add(new InventoryClipboardEntry(node.Source, targetId, node.Name, isFolder));
            }

            if (entries.Count > 0)
            {
                _clipboard = entries;
                RaiseClipboardCommands();
            }

            return entries.Count;
        }

        private InventoryTreeNodeViewModel? GetPasteDestination()
        {
            return SelectedFolderForCreate is { Source: InventorySource.Personal } folder ? folder : null;
        }

        private async Task PasteAsync(bool asLink)
        {
            if (_owner.Client is not { } client || _clipboard.Count == 0)
            {
                return;
            }

            var destination = GetPasteDestination();
            if (destination is null)
            {
                Status = "Select a folder in My Inventory to paste into.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                return;
            }

            if (IsClipboardCut && asLink == false)
            {
                // A cut pastes as a move, through the same accept rule as a drop, and empties the clipboard.
                var cut = _cutNodes;
                if (DropEffect(cut, destination) is null)
                {
                    Status = "The cut items cannot be moved into that folder.";
                    _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                    return;
                }

                _cutNodes = [];
                _clipboard = [];
                RaiseClipboardCommands();
                await DropAsync(cut, destination).ConfigureAwait(true);
                return;
            }

            if (asLink == true && _clipboard.Any(entry => entry.Source != InventorySource.Personal))
            {
                Status = "Library items cannot be pasted as links.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                return;
            }

            if (_clipboard.Any(entry => entry.IsFolder == true && IsFolderAtOrBelow(destination, entry.TargetId)))
            {
                Status = "A folder cannot be pasted into itself or one of its subfolders.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                return;
            }

            IsBusy = true;
            var pasted = 0;
            try
            {
                // LLFolderView::paste walks every clipboard object in order (llinventorybridge.cpp pasteFromClipboard).
                foreach (var entry in _clipboard)
                {
                    Status = await PasteEntryAsync(client, entry, destination, asLink).ConfigureAwait(true);
                    pasted++;
                }

                if (_clipboard.Count > 1)
                {
                    Status = asLink
                        ? $"Pasted links to {pasted} items in {destination.Name}."
                        : $"Pasted {pasted} items into {destination.Name}.";
                }

                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
            finally
            {
                IsBusy = false;
                if (pasted > 0)
                {
                    var pasteStatus = Status;
                    SelectedNode = destination;
                    await ReloadFolderAsync(destination).ConfigureAwait(true);
                    Status = pasteStatus;
                }

                RaiseClipboardCommands();
            }
        }

        private async Task<string> PasteEntryAsync(SecondLifeClient client, InventoryClipboardEntry entry, InventoryTreeNodeViewModel destination, bool asLink)
        {
            if (asLink == true)
            {
                if (entry.IsFolder == true)
                {
                    await client.Inventory.CreateFolderLinkAsync(destination.Id, entry.TargetId, _owner.SessionToken).ConfigureAwait(true);
                }
                else
                {
                    await LinkItemAsync(client, destination.Id, entry.TargetId, entry.Name).ConfigureAwait(true);
                }

                return $"Pasted a link to {entry.Name} in {destination.Name}.";
            }

            if (entry.IsFolder == true)
            {
                if (entry.Source == InventorySource.Library)
                {
                    await client.Inventory
                        .CopyLibraryFolderAsync(entry.TargetId, destination.Id, copySubfolders: true, _owner.SessionToken)
                        .ConfigureAwait(true);
                    return $"Copied folder {entry.Name} into {destination.Name}.";
                }

                if (IsBelowMyOutfits(destination) && (FindFolder(entry.TargetId) is not { } copied || BecomesOutfit(copied)))
                {
                    AddOutfitRow(await client.Appearance.CreateOutfitFromFolderAsync(entry.TargetId, destination.Id, _owner.SessionToken).ConfigureAwait(true), destination);
                    return $"Made the outfit {entry.Name}. The folder is unchanged.";
                }

                var counts = await CopyPersonalFolderAsync(client, entry.TargetId, destination.Id, _owner.SessionToken).ConfigureAwait(true);
                return $"Copied folder {entry.Name}: {Counted.Of(counts.Items, "item")}, {Counted.Of(counts.Folders, "folder")}, {Counted.Of(counts.Links, "link")}"
                    + (counts.Failures > 0 ? $", {counts.Failures} failed" : string.Empty)
                    + ".";
            }

            await client.Inventory
                .CopyItemAsync(entry.TargetId, destination.Id, entry.Source, _owner.SessionToken)
                .ConfigureAwait(true);
            return $"Copied {entry.Name} into {destination.Name}.";
        }

        private static bool IsFolderAtOrBelow(InventoryTreeNodeViewModel node, Guid folderId)
        {
            var current = node;
            while (current is not null)
            {
                if (current.IsFolder == true && current.Id == folderId)
                {
                    return true;
                }

                current = current.ParentFolder;
            }

            return false;
        }

        private sealed class FolderCopyCounts
        {
            public int Items { get; set; }
            public int Folders { get; set; }
            public int Links { get; set; }
            public int Failures { get; set; }
        }

        private async Task<FolderCopyCounts> CopyPersonalFolderAsync(
            SecondLifeClient client,
            Guid sourceFolderId,
            Guid destinationParentId,
            CancellationToken token)
        {
            var source = await client.Inventory
                .FetchFolderAsync(sourceFolderId, InventorySource.Personal, token)
                .ConfigureAwait(true);
            var created = await client.Inventory
                .CreateFolderAsync(destinationParentId, source.Folder.Name, token)
                .ConfigureAwait(true);
            var counts = new FolderCopyCounts { Folders = 1 };
            await CopyFolderContentsAsync(client, source, created.Id, token, depth: 0, counts).ConfigureAwait(true);
            return counts;
        }

        private async Task CopyFolderContentsAsync(
            SecondLifeClient client,
            InventoryContents contents,
            Guid destinationFolderId,
            CancellationToken token,
            int depth,
            FolderCopyCounts counts)
        {
            foreach (var item in contents.Items)
            {
                try
                {
                    await client.Inventory
                        .CopyItemAsync(item.Id, destinationFolderId, InventorySource.Personal, token)
                        .ConfigureAwait(true);
                    counts.Items++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    counts.Failures++;
                }
            }

            foreach (var link in contents.Links)
            {
                try
                {
                    if (link.IsFolderLink == true)
                    {
                        await client.Inventory.CreateFolderLinkAsync(destinationFolderId, link.TargetId, token).ConfigureAwait(true);
                    }
                    else
                    {
                        await client.Inventory.CreateItemLinkAsync(destinationFolderId, link.TargetId, token).ConfigureAwait(true);
                    }

                    counts.Links++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    counts.Failures++;
                }
            }

            if (depth >= 16 || counts.Folders >= 512)
            {
                return;
            }

            foreach (var folder in contents.Folders)
            {
                if (folder.PreferredType is 14 or 46 or 47 || counts.Folders >= 512)
                {
                    continue;
                }

                try
                {
                    var child = await client.Inventory
                        .FetchFolderAsync(folder.Id, InventorySource.Personal, token)
                        .ConfigureAwait(true);
                    var created = await client.Inventory
                        .CreateFolderAsync(destinationFolderId, folder.Name, token)
                        .ConfigureAwait(true);
                    counts.Folders++;
                    await CopyFolderContentsAsync(client, child, created.Id, token, depth + 1, counts).ConfigureAwait(true);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    counts.Failures++;
                }
            }
        }

        private void RaiseClipboardCommands()
        {
            OnPropertyChanged(nameof(HasClipboard));
            OnPropertyChanged(nameof(ClipboardText));
            OnPropertyChanged(nameof(CanPaste));
            OnPropertyChanged(nameof(CanPasteAsLink));
            CopyClipboardCommand.RaiseCanExecuteChanged();
            CutClipboardCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(IsClipboardCut));
            PasteCommand.RaiseCanExecuteChanged();
            PasteLinkCommand.RaiseCanExecuteChanged();
        }

        private void ApplyFilter()
        {
            var filter = FilterText.Trim();
            var before = _filterMatches;
            _filterMatches = 0;
            foreach (var root in Roots)
            {
                FilterNode(root, filter);
            }

            if (_filterMatches != before && HasFilter)
            {
                OnPropertyChanged(nameof(FilterStatus));
            }
        }

        private bool FilterNode(InventoryTreeNodeViewModel node, string filter)
        {
            var linkFilterActive = _linkFilterTargetId is not null;
            var unfiltered = filter.Length == 0 && TypeFilterIndex == 0 && linkFilterActive == false;
            if (node.IsLoadMore == true)
            {
                node.IsVisible = unfiltered;
                return node.IsVisible;
            }

            if (node.IsPlaceholder == true)
            {
                // The placeholder is visible with its parent so the unloaded folder keeps its
                // expander, but it is not itself a filter match.
                node.IsVisible = linkFilterActive == false;
                return false;
            }

            var selfTextMatch = filter.Length > 0
                && (node.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                    || node.Description.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
            if (node.IsItem == true)
            {
                var linkMatch = linkFilterActive == false
                    || (node.IsLink == true
                        && node.TargetId == _linkFilterTargetId
                        && node.IsFolderLink == _linkFilterTargetIsFolder);
                node.IsVisible = (filter.Length == 0 || selfTextMatch) && MatchesTypeFilter(node) && linkMatch;
                _filterMatches += node.IsVisible ? 1 : 0;
                return node.IsVisible;
            }

            var anyChildVisible = false;
            foreach (var child in node.Children.ToArray())
            {
                if (FilterNode(child, filter))
                {
                    anyChildVisible = true;
                }
            }

            if (linkFilterActive == true)
            {
                node.IsVisible = anyChildVisible;
                return node.IsVisible;
            }

            var matchingEmptyFolder = selfTextMatch && TypeFilterIndex == 0;
            var folderTypeSelected = TypeFilterIndex == 1 && (filter.Length == 0 || selfTextMatch);
            // A folder whose contents have not loaded cannot be proven empty. Keep it reachable so the
            // user can expand it and let the type filter inspect the items.
            var unloadedForTypeFilter = TypeFilterIndex > 0 && node.IsLoaded == false;
            _filterMatches += matchingEmptyFolder || folderTypeSelected ? 1 : 0;
            node.IsVisible = unfiltered || anyChildVisible || matchingEmptyFolder || folderTypeSelected || unloadedForTypeFilter;
            return node.IsVisible;
        }

        private void ClearLinkFilter(bool announce = true)
        {
            if (_linkFilterTargetId is null)
            {
                return;
            }

            _linkFilterTargetId = null;
            _linkFilterTargetIsFolder = false;
            _linkFilterName = string.Empty;
            _linkFilterMatchCount = 0;
            ApplyFilter();
            OnLinkFilterChanged();
            Status = "Showing the full inventory again.";
            if (announce == true)
            {
                _owner.Announcer.Announce("Link filter cleared.", AnnouncementPriority.Polite);
            }
        }

        private void OnLinkFilterChanged()
        {
            OnPropertyChanged(nameof(IsLinkFilterActive));
            OnPropertyChanged(nameof(LinkFilterStatus));
            OnPropertyChanged(nameof(HasFilter));
            OnPropertyChanged(nameof(FilterStatus));
            ClearLinkFilterCommand.RaiseCanExecuteChanged();
        }

        private bool MatchesTypeFilter(InventoryTreeNodeViewModel node)
        {
            if (node.IsItem == false)
            {
                return TypeFilterIndex == 1;
            }

            return node.Item is { } item ? InventorySearch.IsOfKind(item, TypeFilterIndex) : TypeFilterIndex is 0 or InventorySearch.OtherKind;
        }

        private void ExpandLoaded()
        {
            foreach (var root in Roots)
            {
                ExpandLoaded(root);
            }
        }

        private static void ExpandLoaded(InventoryTreeNodeViewModel node)
        {
            if (node.IsFolder && node.IsLoaded)
            {
                node.IsExpanded = true;
            }

            foreach (var child in node.Children.ToArray())
            {
                ExpandLoaded(child);
            }
        }

        private void CollapseAll()
        {
            foreach (var root in Roots)
            {
                CollapseAll(root);
            }
        }

        private static void CollapseAll(InventoryTreeNodeViewModel node)
        {
            if (node.IsFolder)
            {
                node.IsExpanded = false;
            }

            foreach (var child in node.Children.ToArray())
            {
                CollapseAll(child);
            }
        }

        private static async Task WaitForAttachmentRemovalAsync(SecondLifeClient client, Guid objectId, CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            while (client.Appearance.Self is { } self
                && self.Attachments.Any(attachment => attachment.ObjectId == objectId))
            {
                try
                {
                    await Task.Delay(100, timeout.Token).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private async Task TakeOffOutfitAsync()
        {
            if (_owner.Client is not { } client || SelectedOutfitEntry is not { } entry)
            {
                return;
            }

            try
            {
                await TakeOffOutfitEntryAsync(client, entry).ConfigureAwait(true);
                Status = entry.AttachmentObjectId != Guid.Empty
                    ? $"Detached {entry.Name}."
                    : $"Took off {entry.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task TakeOffOutfitEntryAsync(SecondLifeClient client, OutfitEntryViewModel entry)
        {
            if (entry.AttachmentObjectId != Guid.Empty)
            {
                await client.Objects
                    .DetachAttachmentsAsync([entry.AttachmentObjectId], _owner.SessionToken)
                    .ConfigureAwait(true);
                await WaitForAttachmentRemovalAsync(client, entry.AttachmentObjectId, _owner.SessionToken).ConfigureAwait(true);
                await RefreshOutfitAsync().ConfigureAwait(true);
                return;
            }

            var result = await client.Appearance.RemoveItemAsync(entry.LinkId, _owner.SessionToken).ConfigureAwait(true);
            await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
        }

        private async Task ReplaceOutfitAsync()
        {
            if (_owner.Client is not { } client
                || SelectedOutfitEntry is not { IsDetachOnlyAttachment: false } entry
                || SelectedNode is not { IsItem: true, IsLink: false } item)
            {
                return;
            }

            try
            {
                var result = await client.Appearance.ReplaceItemAsync(entry.LinkId, item.TargetId, _owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                Status = $"Replaced {entry.Name} with {item.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task DeactivateOutfitGestureAsync()
        {
            if (_owner.Client is not { } client || SelectedOutfitEntry is not { IsGesture: true } entry)
            {
                return;
            }

            try
            {
                var result = await client.Appearance.SetGestureActiveAsync(entry.ItemId, false, _owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                Status = $"Deactivated gesture {entry.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private void RaiseNodeCommands()
        {
            NewFolderCommand.RaiseCanExecuteChanged();
            NewNotecardCommand.RaiseCanExecuteChanged();
            NewScriptCommand.RaiseCanExecuteChanged();
            OpenSelectedCommand.RaiseCanExecuteChanged();
            WearSelectedCommand.RaiseCanExecuteChanged();
            AddSelectedCommand.RaiseCanExecuteChanged();
            AttachSelectedCommand.RaiseCanExecuteChanged();
            CopyClipboardCommand.RaiseCanExecuteChanged();
            FindOriginalCommand.RaiseCanExecuteChanged();
            AddFavoriteCommand.RaiseCanExecuteChanged();
            RemoveFavoriteCommand.RaiseCanExecuteChanged();
            FindAllLinksCommand.RaiseCanExecuteChanged();
            RezSelectedCommand.RaiseCanExecuteChanged();
            CopyToInventoryCommand.RaiseCanExecuteChanged();
            ToggleGestureSelectedCommand.RaiseCanExecuteChanged();
            RenameSelectedCommand.RaiseCanExecuteChanged();
            TrashSelectedCommand.RaiseCanExecuteChanged();
            MoveSelectedCommand.RaiseCanExecuteChanged();
            CopySelectedCommand.RaiseCanExecuteChanged();
            OfferSelectedCommand.RaiseCanExecuteChanged();
            LoadMoreSelectedCommand.RaiseCanExecuteChanged();
            PropertiesSelectedCommand.RaiseCanExecuteChanged();
            WearFolderReplaceCommand.RaiseCanExecuteChanged();
            WearFolderAddCommand.RaiseCanExecuteChanged();
            TakeOffFolderCommand.RaiseCanExecuteChanged();
            ReplaceOutfitCommand.RaiseCanExecuteChanged();
        }

        private void RaiseOutfitCommands()
        {
            TakeOffOutfitCommand.RaiseCanExecuteChanged();
            ReplaceOutfitCommand.RaiseCanExecuteChanged();
            MoveLayerOutCommand.RaiseCanExecuteChanged();
            MoveLayerInCommand.RaiseCanExecuteChanged();
            DeactivateOutfitGestureCommand.RaiseCanExecuteChanged();
        }

        /// <summary>Links an item. The grid answers 400 for a notecard that was never saved, which it does not explain.</summary>
        private async Task LinkItemAsync(SecondLifeClient client, Guid folderId, Guid itemId, string name)
        {
            try
            {
                await client.Inventory.CreateItemLinkAsync(folderId, itemId, _owner.SessionToken).ConfigureAwait(true);
            }
            catch (GridException exception) when (exception.HttpStatus == 400
                && _owner.InventoryCache.TryGetItem(itemId, out var item)
                && InventorySearch.IsOfKind(item, NotecardKind)
                && (item.AssetId ?? Guid.Empty) == Guid.Empty)
            {
                throw new InvalidOperationException($"{name} cannot be linked yet, because it was never saved. Open it, save it and try again.", exception);
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "The inventory operation failed.";
            DiagnosticsHub.Record("inventory", "Inventory operation failed.", new
            {
                type = exception.GetType().Name,
                code = (exception as GridException)?.Code.ToString(),
                status = (exception as GridException)?.HttpStatus,
                server = (exception as GridException)?.ServerMessage,
                exception.Message,
                at = exception.StackTrace?.Split('\n').Select(static line => line.Trim()).Where(static line => line.Contains("LibFopSLop", StringComparison.Ordinal)).Take(6).ToArray(),
            });
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }

        public void Dispose()
        {
            DisposeFolderView();
            _owner.InventoryCache.FolderUpdated -= OnCacheFolderUpdated;
            _owner.InventoryCache.SyncCompleted -= OnCacheSyncCompleted;
            _owner.InventoryFoldersChanged -= OnInventoryFoldersChanged;
            _owner.ItemNotesChanged -= OnItemNotesChanged;
            _searchTimer.Stop();
            _owner.RlvOutfitChanged -= OnRlvOutfitChanged;
            _owner.CurrentOutfitChanged -= OnCurrentOutfitChanged;
            _owner.RlvOutfitLocksChanged -= OnRlvOutfitLocksChanged;
        }

        /// <summary>A script changed what is worn (an RLV force command); show the outfit as it now stands.</summary>
        private void OnRlvOutfitLocksChanged(object? sender, EventArgs e)
        {
            RaiseNodeCommands();
            RaiseOutfitCommands();
            TakeOffSelectedCommand.RaiseCanExecuteChanged();
        }

        /// <summary>Whether only an RLV lock keeps the selection from being worn (or taken off), so a menu shows the entry greyed.</summary>
        public bool IsWearLocked => SelectionTargets().Any(CanWearOrAdd) && CanWearSelected() == false;

        public bool IsAddLocked => SelectionTargets().Any(CanWearOrAdd) && CanAddSelected() == false;

        /// <summary>Whether only RLV <c>@share</c> keeps the selected item from being offered.</summary>
        public bool IsOfferLocked => _owner.RlvAllowsGiving == false && RowsToGive().Count > 0;

        public bool IsTakeOffLocked => SelectionTargets().Any(IsTakeOffTarget) && TakeOffTargets().Count == 0;

        public bool RlvAllowsAttaching(InventoryTreeNodeViewModel node, AttachmentPoint point)
        {
            return node.Item is not { } item || _owner.RlvOutfitLocks?.CanWear(item, point) != false;
        }

        /// <summary>Whether the locks let this item be worn; with replace, also whether nothing locked is in its place.</summary>
        private bool RlvAllowsWearing(InventoryTreeNodeViewModel node, bool replace)
        {
            return node.IsGesture || node.Item is not { } item || _owner.RlvOutfitLocks is not { } locks
                || (replace ? locks.CanReplace(item) : locks.CanWear(item));
        }

        private async void OnCurrentOutfitChanged(object? sender, InventoryContents outfit)
        {
            try
            {
                await ApplyOutfitWithResolutionAsync(outfit).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async void OnRlvOutfitChanged(object? sender, OutfitChangeResult result)
        {
            try
            {
                await RefreshOutfitAsync().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("rlv", "Outfit refresh after an RLV command failed.", new { error = exception.Message });
            }
        }
    }

    /// <summary>
    /// Folder id to tree node lookup for the inventory window. Entries keep the first folder in tree
    /// order with each id, matching a depth-first walk. Hits are checked against the current roots, a
    /// detached hit rebuilds the index, and a miss rebuilds only when the index is not known complete.
    /// </summary>
    internal sealed class InventoryFolderIndex
    {
        private const int MaximumDepth = 512;
        private readonly Dictionary<Guid, InventoryTreeNodeViewModel> _folders = [];
        private bool _complete;

        public int Count => _folders.Count;

        /// <summary>Forgets every entry; the next lookup rebuilds from the roots.</summary>
        public void Clear()
        {
            _folders.Clear();
            _complete = false;
        }

        /// <summary>Records a folder subtree that was just attached to an indexed tree.</summary>
        public void AddTree(InventoryTreeNodeViewModel folder)
        {
            AddTree(folder, 0);
        }

        public void Rebuild(IReadOnlyList<InventoryTreeNodeViewModel> roots)
        {
            _folders.Clear();
            foreach (var root in roots)
            {
                AddTree(root, 0);
            }

            _complete = true;
        }

        public InventoryTreeNodeViewModel? Find(Guid folderId, IReadOnlyList<InventoryTreeNodeViewModel> roots)
        {
            if (_folders.TryGetValue(folderId, out var node) == true)
            {
                if (IsAttached(node, roots) == true)
                {
                    return node;
                }
            }
            else if (_complete == true)
            {
                return null;
            }

            Rebuild(roots);
            return _folders.TryGetValue(folderId, out node) == true ? node : null;
        }

        private void AddTree(InventoryTreeNodeViewModel node, int depth)
        {
            if (depth > MaximumDepth)
            {
                return;
            }

            if (node.IsFolder == true)
            {
                _folders.TryAdd(node.Id, node);
            }

            foreach (var child in node.Subfolders)
            {
                AddTree(child, depth + 1);
            }
        }

        private static bool IsAttached(InventoryTreeNodeViewModel node, IReadOnlyList<InventoryTreeNodeViewModel> roots)
        {
            var current = node;
            for (var depth = 0; depth <= MaximumDepth; depth++)
            {
                if (current.ParentFolder is not { } parent)
                {
                    return ContainsReference(roots, current);
                }

                if (ContainsReference(parent.Subfolders, current) == false)
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }

        private static bool ContainsReference(IReadOnlyList<InventoryTreeNodeViewModel> nodes, InventoryTreeNodeViewModel node)
        {
            for (var index = 0; index < nodes.Count; index++)
            {
                if (ReferenceEquals(nodes[index], node) == true)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
