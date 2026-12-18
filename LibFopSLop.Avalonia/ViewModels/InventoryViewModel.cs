using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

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
                9 => "skirt",
                10 => "undershirt",
                11 => "underpants",
                12 => "underskirt",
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
                    25 => "Material",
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
                    25 => "Material",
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
        int? InventoryType);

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
        private readonly Dictionary<Guid, string> _wornDetails = [];
        private InventoryTreeNodeViewModel? _selectedNode;
        private OutfitEntryViewModel? _selectedOutfitEntry;
        private InventoryClipboardEntry? _clipboard;
        private Guid? _linkFilterTargetId;
        private bool _linkFilterTargetIsFolder;
        private string _linkFilterName = string.Empty;
        private int _linkFilterMatchCount;
        private string _status = "Loading inventory…";
        private string _outfitStatus = "Current outfit has not loaded yet.";
        private string _outfitFilterText = string.Empty;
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
            RefreshCommand = new AsyncRelayCommand(InitializeAsync, () => !IsBusy, ReportError);
            NewFolderCommand = new AsyncRelayCommand(NewFolderAsync, () => CanCreateInSelectedFolder, ReportError);
            NewNotecardCommand = new AsyncRelayCommand(NewNotecardAsync, () => CanCreateInSelectedFolder, ReportError);
            NewScriptCommand = new AsyncRelayCommand(NewScriptAsync, () => CanCreateInSelectedFolder, ReportError);
            PurgeTrashCommand = new AsyncRelayCommand(PurgeTrashAsync, () => _owner.IsConnected && !IsBusy, ReportError);
            OpenSelectedCommand = new AsyncRelayCommand(OpenSelectedAsync, () => SelectedNode is not null, ReportError);
            WearSelectedCommand = new AsyncRelayCommand(WearSelectedAsync, CanWearSelected, ReportError);
            AddSelectedCommand = new AsyncRelayCommand(AddSelectedAsync, CanAddSelected, ReportError);
            AttachSelectedCommand = new AsyncRelayCommand(AttachSelectedAsync, CanAttachSelected, ReportError);
            CopyClipboardCommand = new RelayCommand(CopySelectionToClipboard, CanCopySelectionToClipboard);
            PasteCommand = new AsyncRelayCommand(() => PasteAsync(asLink: false), () => CanPaste, ReportError);
            PasteLinkCommand = new AsyncRelayCommand(() => PasteAsync(asLink: true), () => CanPasteAsLink, ReportError);
            ClearLinkFilterCommand = new RelayCommand(() => ClearLinkFilter(), () => IsLinkFilterActive);
            FindOriginalCommand = new AsyncRelayCommand(FindOriginalSelectedAsync, () => SelectedNode is { IsLink: true }, ReportError);
            FindAllLinksCommand = new AsyncRelayCommand(FindAllLinksSelectedAsync, () => SelectedNode is { IsPlaceholder: false, IsLoadMore: false }, ReportError);
            RezSelectedCommand = new AsyncRelayCommand(RezSelectedAsync, () => SelectedNode is { IsItem: true, IsObject: true, Source: InventorySource.Personal or InventorySource.Library }, ReportError);
            CopyToInventoryCommand = new AsyncRelayCommand(CopyToInventoryAsync, CanCopyToInventory, ReportError);
            ToggleGestureSelectedCommand = new AsyncRelayCommand(ToggleGestureSelectedAsync, () => SelectedNode is { IsItem: true, IsGesture: true, Source: InventorySource.Personal }, ReportError);
            RenameSelectedCommand = new AsyncRelayCommand(RenameSelectedAsync, CanRenameSelected, ReportError);
            TrashSelectedCommand = new AsyncRelayCommand(TrashSelectedAsync, () => SelectedNode is { IsItem: true, Source: InventorySource.Personal }, ReportError);
            MoveSelectedCommand = new AsyncRelayCommand(MoveSelectedAsync, CanMoveSelected, ReportError);
            CopySelectedCommand = new AsyncRelayCommand(CopySelectedAsync, CanMoveSelected, ReportError);
            OfferSelectedCommand = new AsyncRelayCommand(OfferSelectedAsync, () => SelectedNode is { IsItem: true, Source: InventorySource.Personal }, ReportError);
            LoadMoreSelectedCommand = new AsyncRelayCommand(LoadMoreSelectedAsync, () => SelectedNode is { IsLoadMore: true }, ReportError);
            PropertiesSelectedCommand = new AsyncRelayCommand(PropertiesSelectedAsync, () => SelectedNode is { IsItem: true }, ReportError);
            ExpandLoadedCommand = new RelayCommand(ExpandLoaded);
            CollapseAllCommand = new RelayCommand(CollapseAll);
            WearFolderReplaceCommand = new AsyncRelayCommand(WearFolderReplaceAsync, () => IsSelectedSavedOutfit, ReportError);
            WearFolderAddCommand = new AsyncRelayCommand(WearFolderAddAsync, () => IsSelectedSavedOutfit, ReportError);
            RefreshOutfitCommand = new AsyncRelayCommand(RefreshOutfitAsync, () => _owner.IsConnected && !IsOutfitBusy, ReportError);
            TakeOffOutfitCommand = new AsyncRelayCommand(TakeOffOutfitAsync, () => SelectedOutfitEntry is not null && !IsOutfitBusy, ReportError);
            ReplaceOutfitCommand = new AsyncRelayCommand(ReplaceOutfitAsync, () => SelectedOutfitEntry is not null && CanReplaceWithSelectedItem && !IsOutfitBusy, ReportError);
            DeactivateOutfitGestureCommand = new AsyncRelayCommand(DeactivateOutfitGestureAsync, () => SelectedOutfitEntry?.IsGesture == true && !IsOutfitBusy, ReportError);
            _owner.InventoryCache.FolderUpdated += OnCacheFolderUpdated;
            _owner.InventoryCache.SyncCompleted += OnCacheSyncCompleted;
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

        public string SelectedSummary => SelectedNode is null
            ? "No item selected."
            : $"{SelectedNode.Name}. {SelectedNode.KindText}.{(SelectedNode.IsWorn == true ? " Worn." : string.Empty)} {SelectedNode.Description}";

        public string SelectedOutfitSummary => SelectedOutfitEntry is null
            ? "Select a worn item to take it off or replace it."
            : string.IsNullOrWhiteSpace(SelectedOutfitEntry.WornDetail)
                ? $"{SelectedOutfitEntry.Name}. {SelectedOutfitEntry.KindText}."
                : $"{SelectedOutfitEntry.Name}. {SelectedOutfitEntry.KindText}, {SelectedOutfitEntry.WornDetail}.";

        public bool CanCreateInSelectedFolder => SelectedFolderForCreate is { Source: InventorySource.Personal };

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
                if (text.Length > 0 && TypeFilterIndex > 0)
                {
                    return $"Filtering loaded items by \"{text}\" and {TypeFilters[TypeFilterIndex]}. Empty loaded folders are hidden.";
                }

                if (text.Length > 0)
                {
                    return $"Filtering loaded items by \"{text}\". Empty loaded folders are hidden.";
                }

                return TypeFilterIndex > 0
                    ? $"Showing {TypeFilters[TypeFilterIndex]}. Empty loaded folders are hidden. Expand folders to load more items."
                    : string.Empty;
            }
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
                    TakeOffOutfitCommand.RaiseCanExecuteChanged();
                    ReplaceOutfitCommand.RaiseCanExecuteChanged();
                    DeactivateOutfitGestureCommand.RaiseCanExecuteChanged();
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
        public AsyncRelayCommand PasteCommand { get; }
        public AsyncRelayCommand PasteLinkCommand { get; }
        public RelayCommand ClearLinkFilterCommand { get; }
        public AsyncRelayCommand FindOriginalCommand { get; }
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
        public AsyncRelayCommand RefreshOutfitCommand { get; }
        public AsyncRelayCommand TakeOffOutfitCommand { get; }
        public AsyncRelayCommand ReplaceOutfitCommand { get; }
        public AsyncRelayCommand DeactivateOutfitGestureCommand { get; }

        public Func<string, string, string, Task<string?>>? PromptTextAsync { get; set; }
        public Func<AttachmentPromptRequest, Task<AttachmentPoint?>>? PromptAttachmentAsync { get; set; }
        public Func<IReadOnlyList<InventoryTreeNodeViewModel>, Task<InventoryTreeNodeViewModel?>>? PickFolderAsync { get; set; }

        public bool HasClipboard => _clipboard is not null;

        public string ClipboardText => _clipboard is null
            ? "The inventory clipboard is empty."
            : $"Inventory clipboard: {_clipboard.Name}{(_clipboard.IsFolder == true ? " (folder)" : string.Empty)}.";

        public bool CanPaste => GetPasteDestination() is not null && _clipboard is not null;

        public bool CanPasteAsLink => CanPaste && _clipboard?.Source == InventorySource.Personal;

        public bool IsLinkFilterActive => _linkFilterTargetId is not null;

        public string LinkFilterStatus => _linkFilterTargetId is null
            ? string.Empty
            : $"Showing {_linkFilterMatchCount} link{(_linkFilterMatchCount == 1 ? string.Empty : "s")} to {_linkFilterName}.";
        public event EventHandler<InventoryEditorRequest>? OpenEditorRequested;
        public event EventHandler<InventoryPropertiesRequest>? ItemPropertiesRequested;
        public event EventHandler<InventoryItemOpenRequest>? ItemOpenRequested;

        public async Task InitializeAsync()
        {
            if (_owner.Client is null)
            {
                Status = "Sign in to Second Life first.";
                return;
            }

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
                version: rootFolder?.Version);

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
                folder.Version);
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
            foreach (var folderId in folderIds)
            {
                var node = FindFolder(folderId);
                if (node is null)
                {
                    continue;
                }

                if (node.IsExpanded == true || node.IsLoaded == true || ReferenceEquals(node, SelectedNode))
                {
                    ApplyCachedFolder(node);
                    applied = true;
                }
            }

            if (applied == true)
            {
                ApplyFilter();
                OnPropertyChanged(nameof(SelectedSummary));
            }
        }

        private void OnCacheSyncCompleted(object? sender, EventArgs e)
        {
            Dispatcher.UIThread.Post(() =>
            {
                ApplyAllCachedFolders();
                ApplyFilter();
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
            }
        }

        private async Task LoadFolderAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner.Client is not { } client || node.IsFolder == false || node.IsLoading == true)
            {
                return;
            }

            node.IsLoading = true;
            ErrorMessage = string.Empty;
            Status = $"Loading {node.Name}…";
            try
            {
                if (_owner.InventoryCache.TryGetCachedFolder(node.Id, node.Source, node.Version, out var cachedItems, out var cachedLinks))
                {
                    node.AddItems(cachedItems, ResolveCachedLinks(cachedLinks, node.Source), ItemPageSize, reset: true);
                    ApplyWornMarks(node);
                    ApplyFilter();
                    Status = DescribeFolderContents(node);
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
                Status = DescribeFolderContents(node);
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = $"Could not load {node.Name}.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                node.IsLoading = false;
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
                    child.Version));
            }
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
                var kind = node.IsScript == true ? EditorKind.Script : EditorKind.Notecard;
                OpenEditorRequested?.Invoke(this, new InventoryEditorRequest(node.TargetId, node.Name, kind, node.Source));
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

        private bool CanWearSelected() => CanWearOrAdd(SelectedNode);

        private bool CanAddSelected() => CanWearOrAdd(SelectedNode);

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

        private async Task WearSelectedAsync()
        {
            await WearNodeAsync(SelectedNode, replace: true).ConfigureAwait(true);
        }

        private async Task AddSelectedAsync()
        {
            await WearNodeAsync(SelectedNode, replace: false).ConfigureAwait(true);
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

                var result = await client.Appearance
                    .AddItemAsync(node.TargetId, replace: false, _owner.SessionToken)
                    .ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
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
                var active = node.IsWorn == false;
                var result = await client.Appearance.SetGestureActiveAsync(node.TargetId, active, _owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                Status = $"{(active ? "Activated" : "Deactivated")} gesture {node.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private bool CanRenameSelected()
        {
            return SelectedNode switch
            {
                { IsFolder: true, Source: InventorySource.Personal } => true,
                { IsItem: true, IsLink: false, Source: InventorySource.Personal } => true,
                _ => false,
            };
        }

        private async Task RenameSelectedAsync()
        {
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
                    await client.Inventory.RenameFolderAsync(node.Id, name, _owner.SessionToken).ConfigureAwait(true);
                }
                else
                {
                    await client.Inventory.UpdateItemMetadataAsync(node.TargetId, name, null, _owner.SessionToken).ConfigureAwait(true);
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

        private async Task TrashSelectedAsync()
        {
            if (_owner.Client is not { } client || _owner.ConfirmAsync is null || SelectedNode is not { IsItem: true } node)
            {
                return;
            }

            var confirmed = await _owner.ConfirmAsync(
                $"Move {node.Name} to Trash?",
                "The item stays in Trash until you empty it, but it disappears from its folder.").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                if (node.IsLink == true)
                {
                    await client.Inventory.RemoveItemLinkAsync(node.ParentId, node.LinkId, _owner.SessionToken).ConfigureAwait(true);
                }
                else
                {
                    await client.Inventory.TrashItemAsync(node.TargetId, _owner.SessionToken).ConfigureAwait(true);
                }

                Status = $"Moved {node.Name} to Trash.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                var parent = node.ParentFolder;
                if (parent is not null)
                {
                    SelectedNode = parent;
                    await LoadFolderAsync(parent).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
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
            return SelectedNode is { IsItem: true, IsLink: false, Source: InventorySource.Personal };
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
                    await LoadFolderAsync(sourceFolder).ConfigureAwait(true);
                }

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

        private async Task OfferSelectedAsync()
        {
            if (SelectedNode is not { IsItem: true } node)
            {
                return;
            }

            var name = await PromptAsync("Offer item", "Resident name (First Last)").ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            await _owner.OfferInventoryItemToAsync(node.TargetId, name).ConfigureAwait(true);
            Status = $"Inventory offer sent to {name}.";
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
                Status = $"Created folder {name}.";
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
                var item = kind == EditorKind.Notecard
                    ? await client.Inventory.CreateNotecardAsync(folder.Id, name, cancellationToken: _owner.SessionToken).ConfigureAwait(true)
                    : await client.Inventory.CreateScriptAsync(folder.Id, name, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                // The folder's cached contents may still match its old version; merge the new item in
                // before the cache-first reload so the row appears immediately.
                _owner.InventoryCache.RememberItemInFolder(folder.Id, item, folder.Source);
                folder.IsExpanded = true;
                folder.AddItems([item], [], ItemPageSize, reset: false);
                ApplyWornMarks(folder);
                ApplyFilter();
                Status = $"Created {name}.";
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
                "Every item in your Trash folder will be permanently deleted. This cannot be undone.").ConfigureAwait(true);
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

        private async Task WearFolderAsync(OutfitFolderMode mode)
        {
            if (_owner.Client is not { } client || SelectedNode is not { IsFolder: true } folder)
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
            CurrentOutfit.Clear();
            SelectedOutfitEntry = null;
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
                CurrentOutfit.Add(new OutfitEntryViewModel(link.Id, link.TargetId, name, kind, item, wornDetail, attachmentPoint: point));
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
                    CurrentOutfit.Add(new OutfitEntryViewModel(item.Id, item.Id, item.Name, kind, item, wornDetail, attachmentPoint: point));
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
                CurrentOutfit.Add(new OutfitEntryViewModel(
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

            if (SelectedOutfitEntry is not null && FilteredCurrentOutfit.Contains(SelectedOutfitEntry) == false)
            {
                SelectedOutfitEntry = null;
            }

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

            var revealed = await RevealTargetAsync(link.Source, link.TargetId, link.IsFolderLink).ConfigureAwait(true);
            Status = revealed == true
                ? $"Selected the original {link.Name}."
                : $"The original for {link.Name} could not be found in {link.Source} inventory.";
            _owner.Announcer.Announce(Status, revealed == true ? AnnouncementPriority.Polite : AnnouncementPriority.Assertive);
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
            var revealed = await RevealTargetAsync(source, entry.ItemId, isFolder: false).ConfigureAwait(true);
            Status = revealed == true
                ? $"Selected {entry.Name} in the inventory."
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

            Guid parentId;
            if (_owner.InventoryCache.TryGetItem(source, targetId, out var cached))
            {
                parentId = cached.ParentId;
            }
            else
            {
                var details = await client.Inventory
                    .FetchItemDetailsAsync(targetId, source, _owner.SessionToken)
                    .ConfigureAwait(true);
                parentId = details.Item.ParentId;
            }

            var folder = FindFolderNode(parentId, source);
            if (folder is null)
            {
                return false;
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

            if (item is null)
            {
                return false;
            }

            ApplyFilter();
            SelectedNode = item;
            return true;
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

        private bool CanCopySelectionToClipboard()
        {
            return SelectedNode is { IsPlaceholder: false, IsLoadMore: false };
        }

        private void CopySelectionToClipboard()
        {
            if (SelectedNode is { } node)
            {
                CopyNodeToClipboard(node);
            }
        }

        public void CopyNodeToClipboard(InventoryTreeNodeViewModel node)
        {
            if (node.IsPlaceholder == true || node.IsLoadMore == true)
            {
                return;
            }

            var targetId = node.IsLink == true ? node.TargetId : node.IsFolder == true ? node.Id : node.TargetId;
            if (targetId == Guid.Empty)
            {
                return;
            }

            var isFolder = node.IsLink == true ? node.IsFolderLink : node.IsFolder;
            _clipboard = new InventoryClipboardEntry(node.Source, targetId, node.Name, isFolder);
            RaiseClipboardCommands();
            Status = $"Copied {node.Name} to the inventory clipboard.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        private InventoryTreeNodeViewModel? GetPasteDestination()
        {
            return SelectedFolderForCreate is { Source: InventorySource.Personal } folder ? folder : null;
        }

        private async Task PasteAsync(bool asLink)
        {
            if (_owner.Client is not { } client || _clipboard is not { } entry)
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

            if (asLink == true && entry.Source != InventorySource.Personal)
            {
                Status = "Library items cannot be pasted as links.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                return;
            }

            if (entry.IsFolder == true && IsFolderAtOrBelow(destination, entry.TargetId) == true)
            {
                Status = "A folder cannot be pasted into itself or one of its subfolders.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Assertive);
                return;
            }

            IsBusy = true;
            try
            {
                if (asLink == true)
                {
                    if (entry.IsFolder == true)
                    {
                        await client.Inventory.CreateFolderLinkAsync(destination.Id, entry.TargetId, _owner.SessionToken).ConfigureAwait(true);
                    }
                    else
                    {
                        await client.Inventory.CreateItemLinkAsync(destination.Id, entry.TargetId, _owner.SessionToken).ConfigureAwait(true);
                    }

                    Status = $"Pasted a link to {entry.Name} in {destination.Name}.";
                }
                else if (entry.IsFolder == true)
                {
                    if (entry.Source == InventorySource.Library)
                    {
                        await client.Inventory
                            .CopyLibraryFolderAsync(entry.TargetId, destination.Id, copySubfolders: true, _owner.SessionToken)
                            .ConfigureAwait(true);
                        Status = $"Copied folder {entry.Name} into {destination.Name}.";
                    }
                    else
                    {
                        var counts = await CopyPersonalFolderAsync(client, entry.TargetId, destination.Id, _owner.SessionToken).ConfigureAwait(true);
                        Status = $"Copied folder {entry.Name}: {counts.Items} items, {counts.Folders} folders, {counts.Links} links"
                            + (counts.Failures > 0 ? $", {counts.Failures} failed" : string.Empty)
                            + ".";
                    }
                }
                else
                {
                    await client.Inventory
                        .CopyItemAsync(entry.TargetId, destination.Id, entry.Source, _owner.SessionToken)
                        .ConfigureAwait(true);
                    Status = $"Copied {entry.Name} into {destination.Name}.";
                }

                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                SelectedNode = destination;
                await LoadFolderAsync(destination).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
            finally
            {
                IsBusy = false;
                RaiseClipboardCommands();
            }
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
            PasteCommand.RaiseCanExecuteChanged();
            PasteLinkCommand.RaiseCanExecuteChanged();
        }

        private void ApplyFilter()
        {
            var filter = FilterText.Trim();
            foreach (var root in Roots)
            {
                FilterNode(root, filter);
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

            var asset = node.Item?.AssetType;
            var inventory = node.Item?.InventoryType;
            return TypeFilterIndex switch
            {
                0 => true,
                1 => false,
                2 => node.IsObject,
                3 => asset is 5 or 13 or 18 || inventory is 5 or 13 or 18,
                4 => node.IsNotecard,
                5 => node.IsScript,
                6 => node.IsGesture,
                7 => node.IsAnimation,
                8 => node.IsSound,
                9 => node.IsTexture,
                10 => node.IsLandmark,
                11 => !node.IsObject
                    && !node.IsNotecard
                    && !node.IsScript
                    && !node.IsGesture
                    && !node.IsAnimation
                    && !node.IsSound
                    && !node.IsTexture
                    && !node.IsLandmark
                    && !(asset is 5 or 13 or 18 || inventory is 5 or 13 or 18),
                _ => true,
            };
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
            ReplaceOutfitCommand.RaiseCanExecuteChanged();
        }

        private void RaiseOutfitCommands()
        {
            TakeOffOutfitCommand.RaiseCanExecuteChanged();
            ReplaceOutfitCommand.RaiseCanExecuteChanged();
            DeactivateOutfitGestureCommand.RaiseCanExecuteChanged();
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "The inventory operation failed.";
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }

        public void Dispose()
        {
            _owner.InventoryCache.FolderUpdated -= OnCacheFolderUpdated;
            _owner.InventoryCache.SyncCompleted -= OnCacheSyncCompleted;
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
