using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class InventoryWindow : Window, IInventoryFolderHost
    {
        private readonly InventoryViewModel? _viewModel;
        private readonly MainViewModel? _owner;

        public InventoryViewModel? ViewModel => _viewModel;

        /// <summary>The open Inventory Settings window, for diagnostics.</summary>
        public InventorySettingsWindow? SettingsWindow { get; private set; }

        private void OnInventorySettingsClick(object? sender, RoutedEventArgs e) => OpenSettingsWindow();

        /// <summary>LLFloaterInventorySettings.</summary>
        public void OpenSettingsWindow()
        {
            if (_owner is null || _viewModel is null)
            {
                return;
            }

            if (SettingsWindow is { } open)
            {
                open.Activate();
                return;
            }

            var window = new InventorySettingsWindow(new InventorySettingsViewModel(_owner, _viewModel));
            window.Closed += (_, _) => SettingsWindow = null;
            SettingsWindow = window;
            window.Show(this);
        }

        /// <summary>The open thumbnail editor, for diagnostics.</summary>
        public ItemThumbnailWindow? ThumbnailEditor { get; private set; }

        /// <summary>Opens LLFloaterChangeItemThumbnail for a personal item or folder.</summary>
        public void OpenThumbnailEditor(InventoryTreeNodeViewModel node) => OpenThumbnailEditor([node]);

        /// <summary>LLFloaterChangeItemThumbnail for one or several personal items and folders (at most 50).</summary>
        public void OpenThumbnailEditor(IReadOnlyList<InventoryTreeNodeViewModel> nodes)
        {
            // ThumbnailSelectionTooLarge: the menu only offers this for 1-50 rows.
            if (_owner is null || nodes.Count is 0 or > ItemThumbnailViewModel.MaximumTargets)
            {
                return;
            }

            ThumbnailEditor?.Close();
            var folders = _owner.Client?.Inventory.GetSkeleton()?.Folders;
            var targets = nodes.Select(node => new ThumbnailTarget(
                node.Id,
                node.IsFolder,
                node.Name,
                node.ThumbnailId ?? (node.IsFolder ? folders?.FirstOrDefault(folder => folder.Id == node.Id)?.ThumbnailId : null))).ToArray();
            var window = new ItemThumbnailWindow(_owner, new ItemThumbnailViewModel(_owner, targets));
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(ThumbnailEditor, window))
                {
                    ThumbnailEditor = null;
                }
            };
            ThumbnailEditor = window;
            window.Show(this);
        }

        public InventoryWindow()
        {
            InitializeComponent();
            WireDragDrop();
        }

        private void OnInventoryThumbnailChanged(Guid objectId, bool isFolder, Guid? thumbnailId)
        {
            _viewModel?.ApplyThumbnail(objectId, isFolder, thumbnailId);
        }

        public InventoryWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _viewModel = new InventoryViewModel(owner)
            {
                PromptTextAsync = async (title, label, initial) =>
                    await new TextPromptWindow(title, label, initial).ShowDialog<string?>(this),
                PromptAttachmentAsync = async request =>
                    await new AttachWindow(request).ShowDialog<AttachmentPoint?>(this),
                PickFolderAsync = async roots =>
                    await new FolderPickerWindow(roots).ShowDialog<InventoryTreeNodeViewModel?>(this),
            };
            _viewModel.OpenEditorRequested += OnOpenEditorRequested;
            _viewModel.ItemPropertiesRequested += OnItemPropertiesRequested;
            _viewModel.ItemOpenRequested += OnItemOpenRequested;
            _viewModel.ReplaceLinksRequested += (_, node) => new LinkReplaceWindow(owner, _viewModel, node).Show(this);
            _viewModel.FolderWindowRequested += OnFolderWindowRequested;
            // A thumbnail set or removed anywhere shows in the gallery (and moves the row between combination panes) at once.
            owner.InventoryThumbnailChanged += OnInventoryThumbnailChanged;
            DataContext = _viewModel;
            MainFolderPanel.Host = this;
            InventoryTree.AddHandler(DoubleTappedEvent, OnTreeDoubleTappedTunnel, RoutingStrategies.Tunnel);
            Activated += (_, _) =>
            {
                if (_viewModel.IsSingleFolderMode)
                {
                    MainFolderPanel.PushSelection();
                }
            };
            Closed += (_, _) =>
            {
                // The folder windows share this window's inventory model.
                foreach (var folderWindow in _folderWindows.ToArray())
                {
                    folderWindow.Close();
                }

                owner.InventoryThumbnailChanged -= OnInventoryThumbnailChanged;
                _viewModel.Dispose();
            };
            Opened += (_, _) =>
            {
                if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }
            };
        }

        private void OnOpenEditorRequested(object? sender, InventoryEditorRequest request)
        {
            if (_owner is null)
            {
                return;
            }

            new EditorWindow(_owner, request.ItemId, request.Name, request.Kind, request.Source).Show(this);
        }

        private void OnItemPropertiesRequested(object? sender, InventoryPropertiesRequest request)
        {
            if (_owner is null)
            {
                return;
            }

            Dispatcher.UIThread.Post(
                () =>
                {
                    var window = new ItemPropertiesWindow(
                        _owner,
                        request.ItemId,
                        request.Name,
                        request.Source,
                        newName => _viewModel?.ApplyItemProperties(request.ItemId, newName, request.Source));
                    window.ShowDialog(this);
                },
                DispatcherPriority.Background);
        }

        private async void OnItemOpenRequested(object? sender, InventoryItemOpenRequest request)
        {
            if (_owner is null)
            {
                return;
            }

            if (request.AssetType is { } assetType)
            {
                switch (assetType)
                {
                    case 0:
                        await OpenTextureAsync(request);
                        return;
                    case 1:
                        new SoundWindow(_owner, request.ItemId, request.Name, request.Source).Show(this);
                        return;
                    case 20:
                        new AnimationWindow(_owner, request.ItemId, request.Name, request.Source).Show(this);
                        return;
                    case 21:
                        new GestureWindow(_owner, request.ItemId, request.Name, request.Source).Show(this);
                        return;
                    case 3:
                        await OpenLandmarkAsync(request);
                        return;
                }
            }
            else
            {
                switch (request.InventoryType)
                {
                    case 0 or 15:
                        await OpenTextureAsync(request);
                        return;
                    case 1:
                        new SoundWindow(_owner, request.ItemId, request.Name, request.Source).Show(this);
                        return;
                    case 19:
                        new AnimationWindow(_owner, request.ItemId, request.Name, request.Source).Show(this);
                        return;
                    case 20:
                        new GestureWindow(_owner, request.ItemId, request.Name, request.Source).Show(this);
                        return;
                    case 3:
                        await OpenLandmarkAsync(request);
                        return;
                }
            }

            ShowItemProperties(request);
        }

        private void ShowItemProperties(InventoryItemOpenRequest request)
        {
            var window = new ItemPropertiesWindow(
                _owner!,
                request.ItemId,
                request.Name,
                request.Source,
                newName => _viewModel?.ApplyItemProperties(request.ItemId, newName, request.Source));
            window.Show(this);
        }

        private async Task OpenTextureAsync(InventoryItemOpenRequest request)
        {
            if (_owner?.Client is not { } client)
            {
                return;
            }

            try
            {
                var viewer = new ImageViewerWindow(
                    $"Texture — {request.Name}",
                    string.Empty,
                    $"Inventory item: {request.Name}{Environment.NewLine}Item UUID: {request.ItemId:D}",
                    itemId: request.ItemId)
                {
                    OpenResidentProfile = _owner.RequestResidentProfile,
                    BuildResidentMenu = (id, name) => ResidentMenu.Build(_owner, this, id, name),
                };
                viewer.Show(this);
                await viewer.LoadAsync(async () =>
                {
                    var assetId = request.AssetId;
                    if (assetId is not { } id || id == Guid.Empty)
                    {
                        var details = await client.Inventory
                            .FetchItemDetailsAsync(request.ItemId, request.Source, _owner.SessionToken)
                            .ConfigureAwait(true);
                        assetId = details.AssetId;
                    }

                    if (assetId is not { } textureId || textureId == Guid.Empty)
                    {
                        return new ImageViewerLoadResult(
                            null,
                            Guid.Empty,
                            Error: "This texture has no asset yet.");
                    }

                    var bitmap = await _owner.Textures
                        .GetTextureAsync(client, textureId, _owner.SessionToken, maximumDimension: 0)
                        .ConfigureAwait(true);
                    ImageViewerUploader? uploader = null;
                    var comment = await _owner.Textures
                        .GetCommentAsync(client, textureId, _owner.SessionToken)
                        .ConfigureAwait(true);
                    if (comment is not null)
                    {
                        string? uploaderName = null;
                        if (comment.UploaderId != Guid.Empty)
                        {
                            var names = await _owner
                                .ResolveResidentNamesAsync([comment.UploaderId], _owner.SessionToken)
                                .ConfigureAwait(true);
                            uploaderName = names.GetValueOrDefault(comment.UploaderId);
                        }

                        uploader = new ImageViewerUploader(comment.UploaderId, uploaderName, comment.UploadedAt);
                    }

                    return new ImageViewerLoadResult(
                        bitmap,
                        textureId,
                        Metadata: $"Inventory item: {request.Name}{Environment.NewLine}Item UUID: {request.ItemId:D}",
                        Error: bitmap is null ? "The texture could not be loaded." : null,
                        Uploader: uploader);
                });
            }
            catch (Exception exception)
            {
                _owner.Announcer.Announce(ErrorText.Describe(exception), AnnouncementPriority.Assertive);
            }
        }

        private Task OpenLandmarkForNodeAsync(InventoryTreeNodeViewModel node)
        {
            return OpenLandmarkAsync(new InventoryItemOpenRequest(
                node.TargetId,
                node.Name,
                node.Source,
                node.Item?.AssetId,
                node.Item?.AssetType,
                node.Item?.InventoryType));
        }

        private async Task OpenLandmarkAsync(InventoryItemOpenRequest request)
        {
            if (_owner?.Client is not { } client)
            {
                return;
            }

            try
            {
                var target = await LandmarkService.ResolveAsync(
                    client,
                    request.ItemId,
                    request.Source,
                    request.Name,
                    _owner.SessionToken);
                _owner.RequestMapFocus(target);
                _owner.Announcer.Announce($"Map opened at {target.CoordinatesText}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                _owner.Announcer.Announce(
                    $"The landmark could not be opened: {ErrorText.Describe(exception)}",
                    AnnouncementPriority.Assertive);
            }
        }

        private async Task TeleportToLandmarkAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner?.Client is not { } client)
            {
                return;
            }

            try
            {
                var target = await LandmarkService.ResolveAsync(
                    client,
                    node.TargetId,
                    node.Source,
                    node.Name,
                    _owner.SessionToken);
                _owner.Announcer.Announce($"Teleporting to {target.RegionName}…", AnnouncementPriority.Polite);
                var region = await LandmarkService.TeleportAsync(client, target, _owner.SessionToken);
                _owner.Announcer.Announce($"Arrived in {region}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                _owner.Announcer.Announce(
                    $"The landmark teleport failed: {ErrorText.Describe(exception)}",
                    AnnouncementPriority.Assertive);
            }
        }

        private void OnTreeContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            var node = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>()?.DataContext as InventoryTreeNodeViewModel
                ?? (e.Source as TreeViewItem)?.DataContext as InventoryTreeNodeViewModel
                ?? _viewModel.SelectedNode;
            if (node is null)
            {
                return;
            }

            if (node.IsPlaceholder)
            {
                node = node.ParentFolder;
                if (node is null)
                {
                    return;
                }
            }

            // A right-click inside a multi-selection keeps it and offers the set actions (LLFolderView::buildContextMenu
            // with several selected items); elsewhere it selects the clicked row.
            if (_viewModel.SelectedSet.Count > 1 && _viewModel.SelectedSet.Contains(node))
            {
                BuildMultipleSelectionMenu().Open(InventoryTree);
                e.Handled = true;
                return;
            }

            _viewModel.SelectedNode = node;
            var menu = BuildInventoryMenu(node);
            menu.Open(InventoryTree);
            e.Handled = true;
        }

        /// <summary>The open single-folder windows, for diagnostics.</summary>
        public IReadOnlyList<InventoryFolderWindow> FolderWindows => _folderWindows;

        public InventoryFolderPanel MainFolderView => MainFolderPanel;

        private readonly List<InventoryFolderWindow> _folderWindows = [];

        private void OnViewModeClick(object? sender, RoutedEventArgs e) => ToggleViewMode();

        /// <summary>The view-mode button (LLPanelMainInventory::onViewModeClick).</summary>
        public void ToggleViewMode()
        {
            if (_viewModel?.ToggleViewMode() is { } select)
            {
                MainFolderPanel.SelectRow(select);
            }
        }

        void IInventoryFolderHost.ActivateFolderRow(InventoryFolderViewModel view, InventoryTreeNodeViewModel row) => _ = ActivateFolderRowAsync(view, row);

        /// <summary>A double-click or Enter on a single-folder row.</summary>
        public async Task ActivateFolderRowAsync(InventoryFolderViewModel view, InventoryTreeNodeViewModel row)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (row.IsFolder && row.IsFolderLink == false)
            {
                _viewModel.HandleFolderDoubleClick(row, view);
                return;
            }

            _viewModel.SelectedNode = row;
            await _viewModel.ActivateNodeAsync(row);
        }

        void IInventoryFolderHost.OpenFolderRowMenu(InventoryTreeNodeViewModel row, Control target)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (row.IsPlaceholder)
            {
                if (row.ParentFolder is not { } parent)
                {
                    return;
                }

                row = parent;
            }

            var menu = _viewModel.SelectedSet.Count > 1 && _viewModel.SelectedSet.Contains(row)
                ? BuildMultipleSelectionMenu()
                : BuildInventoryMenu(row);
            menu.Open(target);
        }

        /// <summary>
        /// LLPanelMainInventory::newFolderWindow (llpanelmaininventory.cpp:499-545): an inventory window already in
        /// single-folder view on the folder is focused (with the item selected); otherwise a new window opens.
        /// </summary>
        private async void OnFolderWindowRequested(object? sender, InventoryFolderWindowRequest request)
        {
            if (_viewModel is null)
            {
                return;
            }

            InventoryFolderPanel? panel = null;
            if (_viewModel.IsSingleFolderMode && _viewModel.FolderView?.FolderId == request.Folder.Id)
            {
                Activate();
                panel = MainFolderPanel;
            }
            else if (_folderWindows.FirstOrDefault(window => window.View?.FolderId == request.Folder.Id) is { } existing)
            {
                existing.Activate();
                panel = existing.FolderPanel;
            }
            else
            {
                var window = new InventoryFolderWindow(this, new InventoryFolderViewModel(_viewModel, request.Folder));
                window.Closed += (_, _) => _folderWindows.Remove(window);
                _folderWindows.Add(window);
                window.Show(this);
                panel = window.FolderPanel;
            }

            try
            {
                if (await _viewModel.FindRowAsync(request.Folder, request.SelectId) is { } row)
                {
                    panel.SelectRow(row);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                _viewModel.ReportFailure(exception);
            }
        }

        /// <summary>MultiModeDoubleClickFolder 1/2 replace the tree's own expand toggle, so take the double-click first.</summary>
        private void OnTreeDoubleTappedTunnel(object? sender, TappedEventArgs e)
        {
            if (_viewModel is null || _owner is null || _owner.Settings.InventoryMultiModeDoubleClickFolder == 0)
            {
                return;
            }

            var node = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as InventoryTreeNodeViewModel;
            if (node is { IsFolder: true, IsFolderLink: false })
            {
                _viewModel.SelectedNode = node;
                e.Handled = _viewModel.HandleFolderDoubleClick(node, view: null);
            }
        }

        private ContextMenu BuildMultipleSelectionMenu()
        {
            var menu = new ContextMenu();
            if (_viewModel is null)
            {
                return menu;
            }

            menu.Items.Add(new MenuItem { Header = $"{_viewModel.SelectedSet.Count} items selected", IsEnabled = false });
            var items = new List<MenuItem>();
            var thumbnailTargets = _viewModel.ThumbnailTargets();
            if (thumbnailTargets.Count is > 0 and <= ItemThumbnailViewModel.MaximumTargets)
            {
                items.Add(CreateActionItem("Change thumbnail…", () => OpenThumbnailEditor(thumbnailTargets)));
            }

            AddIfCanExecute(items, "Add to Favorites", _viewModel.AddFavoriteCommand);
            AddIfCanExecute(items, "Remove from Favorites", _viewModel.RemoveFavoriteCommand);
            AddIfCanExecute(items, "Copy", _viewModel.CopyClipboardCommand);
            AddIfCanExecute(items, "Cut", _viewModel.CutClipboardCommand);
            AddSection(menu, items);

            var wearItems = new List<MenuItem>();
            AddIfCanExecute(wearItems, "Wear", _viewModel.WearSelectedCommand);
            AddIfCanExecute(wearItems, "Add", _viewModel.AddSelectedCommand);
            AddIfCanExecute(wearItems, "Take off", _viewModel.TakeOffSelectedCommand);
            AddSection(menu, wearItems);

            var maintenance = new List<MenuItem>();
            AddIfCanExecute(maintenance, "Move to Trash", _viewModel.TrashSelectedCommand);
            AddIfCanExecute(maintenance, "Purge", _viewModel.PurgeSelectedCommand);
            AddSection(menu, maintenance);
            return menu;
        }

        private ContextMenu BuildInventoryMenu(InventoryTreeNodeViewModel node)
        {
            var menu = new ContextMenu();
            if (_viewModel is null || node.IsPlaceholder)
            {
                return menu;
            }

            if (node.IsLoadMore)
            {
                menu.Items.Add(CommandItem("Load more", _viewModel.LoadMoreSelectedCommand));
                return menu;
            }

            if (node.IsFolder)
            {
                menu.Items.Add(CreateActionItem(
                    node.IsExpanded ? "Collapse folder" : "Expand folder",
                    () => node.IsExpanded = !node.IsExpanded));

                var outfitItems = new List<MenuItem>();
                AddIfCanExecute(outfitItems, "Wear outfit", _viewModel.WearFolderReplaceCommand);
                AddIfCanExecute(outfitItems, "Add outfit", _viewModel.WearFolderAddCommand);
                AddSection(menu, outfitItems);

                var createItems = new List<MenuItem>();
                if (node.Source == InventorySource.Personal)
                {
                    AddIfCanExecute(createItems, "New folder…", _viewModel.NewFolderCommand);
                    AddIfCanExecute(createItems, "New notecard…", _viewModel.NewNotecardCommand);
                    AddIfCanExecute(createItems, "New script…", _viewModel.NewScriptCommand);
                }

                AddSection(menu, createItems);

                var clipboardItems = new List<MenuItem>
                {
                    CreateActionItem("Copy folder", () => _viewModel.CopyNodeToClipboard(node)),
                    CommandItem("Cut", _viewModel.CutClipboardCommand),
                    CreateActionItem("Find all links", () => _ = _viewModel.FindAllLinksAsync(node)),
                };
                if (node.Source == InventorySource.Personal)
                {
                    AddIfCanExecute(clipboardItems, "Paste", _viewModel.PasteCommand);
                    AddIfCanExecute(clipboardItems, "Paste as link", _viewModel.PasteLinkCommand);
                }

                AddSection(menu, clipboardItems);

                var folderMaintenance = new List<MenuItem>();
                AddIfCanExecute(folderMaintenance, "Rename…", _viewModel.RenameSelectedCommand);
                AddIfCanExecute(folderMaintenance, "Add to Favorites", _viewModel.AddFavoriteCommand);
                AddIfCanExecute(folderMaintenance, "Remove from Favorites", _viewModel.RemoveFavoriteCommand);
                if (node.Source == InventorySource.Personal && node.IsRoot == false)
                {
                    folderMaintenance.Add(CreateActionItem("Change thumbnail…", () => OpenThumbnailEditor(node)));
                }
                if (node.IsTrash)
                {
                    AddIfCanExecute(folderMaintenance, "Empty Trash…", _viewModel.PurgeTrashCommand);
                }

                AddIfCanExecute(folderMaintenance, "Move to Trash", _viewModel.TrashSelectedCommand);
                AddIfCanExecute(folderMaintenance, "Purge", _viewModel.PurgeSelectedCommand);

                AddSection(menu, folderMaintenance);

                var libraryItems = new List<MenuItem>();
                AddIfCanExecute(libraryItems, "Copy to My Inventory…", _viewModel.CopyToInventoryCommand);
                AddSection(menu, libraryItems);
                return menu;
            }

            var primaryItems = new List<MenuItem>();
            if (node.IsNotecard || node.IsScript || node.IsTexture || node.IsSound || node.IsGesture
                || node.IsAnimation || node.IsLandmark)
            {
                AddIfCanExecute(primaryItems, "Open", _viewModel.OpenSelectedCommand);
            }

            if (node.IsLandmark)
            {
                primaryItems.Add(CreateActionItem("Show on map", () => _ = OpenLandmarkForNodeAsync(node)));
                primaryItems.Add(CreateActionItem("Teleport to landmark", () => _ = TeleportToLandmarkAsync(node)));
            }

            if (node.IsGesture == true)
            {
                AddIfCanExecute(primaryItems, "Activate / deactivate gesture", _viewModel.WearSelectedCommand);
            }
            else
            {
                AddIfCanExecute(primaryItems, "Wear", _viewModel.WearSelectedCommand);
                AddIfCanExecute(primaryItems, "Add", _viewModel.AddSelectedCommand);
            }

            if (node.IsObject == true && node.IsFolderLink == false)
            {
                var occupants = _viewModel.GetAttachmentOccupants()
                    .ToDictionary(occupant => occupant.Point, occupant => occupant.Name);
                primaryItems.Add(BuildAttachmentPointMenu("Attach To", AttachmentPoints.Body, node, _viewModel, occupants));
                primaryItems.Add(BuildAttachmentPointMenu("Attach To HUD", AttachmentPoints.Hud, node, _viewModel, occupants));
                AddIfCanExecute(primaryItems, "Attach to point…", _viewModel.AttachSelectedCommand);
            }

            AddIfCanExecute(primaryItems, "Rez in world", _viewModel.RezSelectedCommand);
            AddIfCanExecute(primaryItems, "Properties…", _viewModel.PropertiesSelectedCommand);
            AddIfCanExecute(primaryItems, "Add to Favorites", _viewModel.AddFavoriteCommand);
            AddIfCanExecute(primaryItems, "Remove from Favorites", _viewModel.RemoveFavoriteCommand);
            if (node.Source == InventorySource.Personal && node.Item is not null)
            {
                primaryItems.Add(CreateActionItem("Change thumbnail…", () => OpenThumbnailEditor(node)));
            }

            AddSection(menu, primaryItems);

            var linkItems = new List<MenuItem>
            {
                CreateActionItem("Copy", () => _viewModel.CopyNodeToClipboard(node)),
                CommandItem("Cut", _viewModel.CutClipboardCommand),
                CreateActionItem("Find all links", () => _ = _viewModel.FindAllLinksAsync(node)),
            };
            if (node.Source == InventorySource.Personal && node.IsItem && node.IsFolderLink == false)
            {
                linkItems.Add(CreateActionItem("Replace links…", () => _viewModel.RequestReplaceLinks(node)));
            }

            if (node.IsLink)
            {
                AddIfCanExecute(linkItems, "Find original", _viewModel.FindOriginalCommand);
            }

            if (node.Source == InventorySource.Personal)
            {
                AddIfCanExecute(linkItems, "Paste", _viewModel.PasteCommand);
                AddIfCanExecute(linkItems, "Paste as link", _viewModel.PasteLinkCommand);
            }

            AddSection(menu, linkItems);

            var copyItems = new List<MenuItem>
            {
                CreateActionItem(
                    "Copy UUID",
                    () => CopyToClipboard(node.TargetId.ToString("D"), "Item UUID copied to the clipboard.")),
            };
            if (node.Item?.AssetId is { } assetId && assetId != Guid.Empty)
            {
                copyItems.Add(CreateActionItem(
                    "Copy asset UUID",
                    () => CopyToClipboard(assetId.ToString("D"), "Asset UUID copied to the clipboard.")));
            }

            if (node.Source == InventorySource.Library)
            {
                copyItems.Add(CommandItem("Copy to My Inventory…", _viewModel.CopyToInventoryCommand));
            }

            AddSection(menu, copyItems);

            var maintenanceItems = new List<MenuItem>();
            AddIfCanExecute(maintenanceItems, "Rename…", _viewModel.RenameSelectedCommand);
            AddIfCanExecute(maintenanceItems, "Move…", _viewModel.MoveSelectedCommand);
            AddIfCanExecute(maintenanceItems, "Copy to folder…", _viewModel.CopySelectedCommand);
            AddIfCanExecute(maintenanceItems, "Offer…", _viewModel.OfferSelectedCommand);
            AddIfCanExecute(maintenanceItems, "Move to Trash", _viewModel.TrashSelectedCommand);
            AddIfCanExecute(maintenanceItems, "Purge", _viewModel.PurgeSelectedCommand);
            AddSection(menu, maintenanceItems);
            return menu;
        }

        private static MenuItem BuildAttachmentPointMenu(
            string header,
            IReadOnlyList<AttachmentPointInfo> points,
            InventoryTreeNodeViewModel node,
            InventoryViewModel viewModel,
            IReadOnlyDictionary<AttachmentPoint, string> occupants)
        {
            var menu = new MenuItem { Header = header };
            foreach (var info in points)
            {
                var label = occupants.TryGetValue(info.Point, out var occupant) == true
                    ? $"{info.DisplayName} — {occupant}"
                    : info.DisplayName;
                menu.Items.Add(CreateActionItem(label, () => _ = viewModel.AttachNodeToPointAsync(node, info.Point)));
            }

            return menu;
        }

        private static MenuItem CommandItem(string header, ICommand command)
        {
            return new MenuItem
            {
                Header = header,
                Command = command,
                IsEnabled = command.CanExecute(null),
            };
        }

        private static MenuItem CreateActionItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }

        private static void AddIfCanExecute(ICollection<MenuItem> items, string header, ICommand command)
        {
            if (command.CanExecute(null))
            {
                items.Add(CommandItem(header, command));
            }
        }

        private void CopyToClipboard(string text, string successMessage)
        {
            _ = CopyToClipboardAsync(text, successMessage);
        }

        private async Task CopyToClipboardAsync(string text, string successMessage)
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                _owner?.Announcer.Announce("The clipboard is not available.", AnnouncementPriority.Assertive);
                return;
            }

            try
            {
                await clipboard.SetTextAsync(text);
                _owner?.Announcer.Announce(successMessage, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                _owner?.Announcer.Announce($"Could not copy the text: {exception.Message}", AnnouncementPriority.Assertive);
            }
        }

        private static void AddSection(ContextMenu menu, ICollection<MenuItem> items)
        {
            if (items.Count == 0)
            {
                return;
            }

            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }

            foreach (var item in items)
            {
                menu.Items.Add(item);
            }
        }

        private async void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            // Resolve the row from the event source too: a double-click can arrive before the
            // two-way SelectedItem binding has processed the first click.
            var node = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>()?.DataContext as InventoryTreeNodeViewModel
                ?? (e.Source as TreeViewItem)?.DataContext as InventoryTreeNodeViewModel
                ?? _viewModel.SelectedNode;
            if (node is null || node.IsFolder == true)
            {
                return;
            }

            _viewModel.SelectedNode = node;
            await _viewModel.ActivateNodeAsync(node);
        }

        private async void OnTreeKeyDown(object? sender, KeyEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                if (e.Key == Key.C && _viewModel.CopyClipboardCommand.CanExecute(null) == true)
                {
                    _viewModel.CopyClipboardCommand.Execute(null);
                    e.Handled = true;
                    return;
                }

                if (e.Key == Key.X && _viewModel.CutClipboardCommand.CanExecute(null) == true)
                {
                    _viewModel.CutClipboardCommand.Execute(null);
                    e.Handled = true;
                    return;
                }

                if (e.Key == Key.V)
                {
                    var paste = e.KeyModifiers.HasFlag(KeyModifiers.Shift) == true
                        ? _viewModel.PasteLinkCommand
                        : _viewModel.PasteCommand;
                    if (paste.CanExecute(null) == true)
                    {
                        paste.Execute(null);
                        e.Handled = true;
                    }

                    return;
                }
            }

            if (e.Key != Key.Enter || _viewModel.SelectedNode is not { } node)
            {
                return;
            }

            e.Handled = true;
            await _viewModel.ActivateNodeAsync(node);
        }

        private void OnOutfitContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            var entry = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>()?.DataContext as OutfitEntryViewModel
                ?? _viewModel.SelectedOutfitEntry;
            if (entry is null)
            {
                return;
            }

            _viewModel.SelectedOutfitEntry = entry;
            var menu = new ContextMenu();
            menu.Items.Add(CommandItem("Take off", _viewModel.TakeOffOutfitCommand));
            menu.Items.Add(CommandItem("Replace with selected inventory item", _viewModel.ReplaceOutfitCommand));
            if (entry.IsGesture == true)
            {
                menu.Items.Add(CommandItem("Deactivate gesture", _viewModel.DeactivateOutfitGestureCommand));
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(CreateActionItem(
                "Find in inventory",
                () =>
                {
                    InventoryTabs.SelectedIndex = 0;
                    _ = _viewModel.ShowOutfitEntryInInventoryAsync(entry);
                }));
            menu.Open(OutfitList);
            e.Handled = true;
        }

        private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_viewModel is null || ReferenceEquals(e.Source, InventoryTabs) == false || InventoryTabs.SelectedIndex != 1)
            {
                return;
            }

            // Attachments can appear after the login-time outfit fetch, so refresh the worn list
            // whenever the user opens the Current Outfit tab.
            if (_viewModel.RefreshOutfitCommand.CanExecute(null) == true)
            {
                _viewModel.RefreshOutfitCommand.Execute(null);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
