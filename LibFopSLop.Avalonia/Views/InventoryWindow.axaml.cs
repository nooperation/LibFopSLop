using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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

        private void OnAnotherWindowClick(object? sender, RoutedEventArgs e) => (Owner as MainWindow)?.OpenAnotherInventoryWindow();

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
            _viewModel.BulkRenameRequested += (_, rows) => new BulkRenameWindow(_viewModel, rows).Show(this);
            _viewModel.FolderWindowRequested += OnFolderWindowRequested;
            // A thumbnail set or removed anywhere shows in the gallery (and moves the row between combination panes) at once.
            owner.InventoryThumbnailChanged += OnInventoryThumbnailChanged;
            DataContext = _viewModel;
            MainFolderPanel.Host = this;
            _viewModel.PropertyChanged += (_, e) =>
            {
                // A key can switch the view: the one with the focus goes away, or is already gone
                if (e.PropertyName == nameof(InventoryViewModel.IsSingleFolderMode) && IsActive
                    && (InventoryTree.IsKeyboardFocusWithin || MainFolderPanel.IsKeyboardFocusWithin || FocusManager?.GetFocusedElement() is null))
                {
                    if (_viewModel.IsSingleFolderMode)
                    {
                        Dispatcher.UIThread.Post(MainFolderPanel.FocusRows, DispatcherPriority.Loaded);
                    }
                    else
                    {
                        ShowSelectedInTree();
                    }
                }
            };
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

            OpenItemWindows.Show(this, request.ItemId, () => new EditorWindow(_owner, request.ItemId, request.Name, request.Kind, request.Source));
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

        private void OnItemOpenRequested(object? sender, InventoryItemOpenRequest request)
        {
            if (_owner is not null)
            {
                _ = InventoryItemOpener.OpenAsync(this, _owner, request, name => _viewModel?.ApplyItemProperties(request.ItemId, name, request.Source));
            }
        }

        private Task OpenLandmarkForNodeAsync(InventoryTreeNodeViewModel node)
        {
            return _owner is null ? Task.CompletedTask : InventoryItemOpener.OpenLandmarkAsync(_owner, new InventoryItemOpenRequest(
                node.TargetId,
                node.Name,
                node.Source,
                node.Item?.AssetId,
                node.Item?.AssetType,
                node.Item?.InventoryType));
        }

        private void OnTreeContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            var node = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as InventoryTreeNodeViewModel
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
        private bool _menuFromFolderWindow;

        /// <summary>Diagnostics (inventoryMenu savePath): a file or folder used instead of the save pickers.</summary>
        internal string? DiagnosticSavePath { get; set; }

        /// <summary>Diagnostics: answers the calling-card teleport message prompts without showing them.</summary>
        internal string? DiagnosticPromptText { get; set; }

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

            // Rows in a separate folder window also get Show in Main Panel (llinventorybridge.cpp:1007-1010).
            _menuFromFolderWindow = TopLevel.GetTopLevel(target) is { } top && ReferenceEquals(top, this) == false;
            try
            {
                var menu = _viewModel.SelectedSet.Count > 1 && _viewModel.SelectedSet.Contains(row)
                    ? BuildMultipleSelectionMenu()
                    : BuildInventoryMenu(row);
                menu.Open(target);
            }
            finally
            {
                _menuFromFolderWindow = false;
            }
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
            AddIfCanExecute(wearItems, "Wear", _viewModel.WearSelectedCommand, _viewModel.IsWearLocked);
            AddIfCanExecute(wearItems, "Add", _viewModel.AddSelectedCommand, _viewModel.IsAddLocked);
            AddIfCanExecute(wearItems, "Take off", _viewModel.TakeOffSelectedCommand, _viewModel.IsTakeOffLocked);
            AddSection(menu, wearItems);

            var maintenance = new List<MenuItem>();
            if (_viewModel.CanCreateFolderFromSelection())
            {
                var viewModel = _viewModel;
                maintenance.Add(CreateActionItem("Create folder from selected…", () => _ = viewModel.CreateFolderFromSelectionAsync()));
            }

            AddIfCanExecute(maintenance, "Rename them…", _viewModel.RenameSelectedCommand);
            AddIfCanExecute(maintenance, "Give to…", _viewModel.OfferSelectedCommand, _viewModel.IsOfferLocked);
            AddIfCanExecute(maintenance, "Move to Trash", _viewModel.TrashSelectedCommand);
            AddIfCanExecute(maintenance, "Restore Item", _viewModel.RestoreSelectedCommand);
            AddIfCanExecute(maintenance, "Purge Item", _viewModel.PurgeSelectedCommand);
            AddSection(menu, maintenance);

            if (_viewModel.SelectedSet is [var firstFolder, var secondFolder] && InventoryViewModel.CanCompareFolder(firstFolder) && InventoryViewModel.CanCompareFolder(secondFolder))
            {
                AddSection(menu, [CreateActionItem("Compare these two folders", () => _ = CompareFolderAsync(firstFolder, secondFolder))]);
            }

            // Calling cards in a multi-selection: Conference Chat with the selected online friends (beginIMSession).
            var selection = _viewModel.SelectedSet.ToArray();
            if (selection.Length > 1 && selection.All(row => row.IsItem && row.IsCallingCard))
            {
                var conference = CreateActionItem("Start conference chat", () => _ = StartCallingCardConferenceAsync(selection, null));
                conference.IsEnabled = _owner is { } selectionOwner
                    && InventoryCallingCards.ConferenceMembers(selection, selectionOwner.SelfId, selectionOwner.IsFriendOnline).Count > 0;
                AddSection(menu, [conference]);
            }

            // LLTextureBridge "Save Selected As" (llinventorybridge.cpp:6269-6272) when every selected row is a texture.
            var textures = _viewModel.SelectedSet.ToArray();
            if (textures.Length > 1 && textures.All(row => row.IsItem && row.IsTexture))
            {
                AddSection(menu, [CreateActionItem("Save selected as…", () => _ = SaveSelectedTexturesAsync(textures))]);
            }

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

            if (node.IsInTrash && node.IsTrash == false && node.Source == InventorySource.Personal)
            {
                // Rows inside Trash get only the trash options (LLInvFVBridge::addTrashContextMenuOptions,
                // llinventorybridge.cpp:1018-1021, 4587-4592): Find Original for links, Purge Item, Restore Item.
                var trashItems = new List<MenuItem>();
                if (node.IsFolder)
                {
                    trashItems.Add(CreateActionItem(
                        node.IsExpanded ? "Collapse folder" : "Expand folder",
                        () => node.IsExpanded = !node.IsExpanded));
                }

                if (node.IsLink)
                {
                    AddIfCanExecute(trashItems, "Find original", _viewModel.FindOriginalCommand);
                }

                AddIfCanExecute(trashItems, "Purge Item", _viewModel.PurgeSelectedCommand);
                AddIfCanExecute(trashItems, "Restore Item", _viewModel.RestoreSelectedCommand);
                AddSection(menu, trashItems);
                return menu;
            }

            if (node.IsFolder)
            {
                menu.Items.Add(CreateActionItem(
                    node.IsExpanded ? "Collapse folder" : "Expand folder",
                    () => node.IsExpanded = !node.IsExpanded));
                if (node.IsFolderLink == false)
                {
                    // addOpenFolderMenuOptions (llinventorybridge.cpp:4927-4933): open_in_new_window.
                    menu.Items.Add(CreateActionItem("Open in new window", () => _viewModel.RequestFolderWindow(node, Guid.Empty)));
                }

                // Folder wearables entries (llinventorybridge.cpp:4862-4895) and the outfit folders' own entries.
                var outfitItems = new List<MenuItem>();
                AddIfCanExecute(outfitItems, "Replace current outfit", _viewModel.WearFolderReplaceCommand);
                AddIfCanExecute(outfitItems, "Add folder items", _viewModel.WearFolderAddCommand);
                AddIfCanExecute(outfitItems, "Take off folder items", _viewModel.TakeOffFolderCommand);
                if (node.Source == InventorySource.Personal && node.ParentFolder?.IsRoot == true)
                {
                    if (node.PreferredType == 48)
                    {
                        // My Outfits: New Outfit (llinventorybridge.cpp:4499-4503) and the Outfits panel's Save As.
                        AddIfCanExecute(outfitItems, "New Outfit", _viewModel.NewOutfitFolderCommand);
                        AddIfCanExecute(outfitItems, "Save current outfit as…", _viewModel.SaveOutfitAsCommand);
                    }
                    else if (node.PreferredType == 46)
                    {
                        outfitItems.Add(CreateActionItem("Copy outfit list to clipboard", () => _ = CopyOutfitListAsync()));
                        AddIfCanExecute(outfitItems, "Save current outfit as…", _viewModel.SaveOutfitAsCommand);
                    }
                }

                AddSection(menu, outfitItems);

                var createItems = new List<MenuItem>();
                if (node.Source == InventorySource.Personal)
                {
                    AddIfCanExecute(createItems, "New folder…", _viewModel.NewFolderCommand);
                    AddIfCanExecute(createItems, "New notecard…", _viewModel.NewNotecardCommand);
                    AddIfCanExecute(createItems, "New script…", _viewModel.NewScriptCommand);
                    if (InventoryViewModel.IsCreateDestination(node))
                    {
                        // The rest of menu_inventory.xml's create entries (llinventorybridge.cpp:4648-4660).
                        var viewModel = _viewModel;
                        createItems.Add(CreateActionItem("New gesture…", () => _ = viewModel.CreateInSelectedFolderAsync(InventoryCreateKind.Gesture)));
                        createItems.Add(CreateActionItem("New material…", () => _ = viewModel.CreateInSelectedFolderAsync(InventoryCreateKind.Material)));
                        createItems.Add(BuildWearableCreateMenu("New clothes", InventoryViewModel.NewClothingTypes, viewModel));
                        createItems.Add(BuildWearableCreateMenu("New body parts", InventoryViewModel.NewBodyPartTypes, viewModel));
                        var settings = new MenuItem { Header = "New settings" };
                        settings.Items.Add(CreateActionItem("New sky…", () => _ = viewModel.CreateInSelectedFolderAsync(InventoryCreateKind.Sky)));
                        settings.Items.Add(CreateActionItem("New water…", () => _ = viewModel.CreateInSelectedFolderAsync(InventoryCreateKind.Water)));
                        settings.Items.Add(CreateActionItem("New day cycle…", () => _ = viewModel.CreateInSelectedFolderAsync(InventoryCreateKind.DayCycle)));
                        createItems.Add(settings);
                    }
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
                AddIfCanExecute(folderMaintenance, "Give to…", _viewModel.OfferSelectedCommand, _viewModel.IsOfferLocked);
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

                if (node.IsLostAndFound && node.ParentFolder?.IsRoot == true)
                {
                    AddIfCanExecute(folderMaintenance, "Empty Lost And Found…", _viewModel.PurgeLostAndFoundCommand);
                }

                if (node.Source == InventorySource.Personal && _owner is { } savingOwner)
                {
                    folderMaintenance.Add(CreateActionItem("Save on this computer…", () => new InventorySaveWindow(savingOwner, node, DiagnosticSavePath).Show(this)));
                }

                if (InventoryViewModel.CanCompareFolder(node))
                {
                    folderMaintenance.Add(CreateActionItem("Compare with another folder…", () => _ = CompareFolderAsync(node, second: null)));
                }

                AddIfCanExecute(folderMaintenance, "Move to Trash", _viewModel.TrashSelectedCommand);
                if (InventoryViewModel.CanProtectFolder(node))
                {
                    var viewModel = _viewModel;
                    folderMaintenance.Add(node.IsProtected
                        ? CreateActionItem("Stop protecting", () => viewModel.SetFolderProtected(node, protect: false))
                        : CreateActionItem("Protect from moving and deleting", () => viewModel.SetFolderProtected(node, protect: true)));
                }

                if (InventoryViewModel.CanUngroupFolder(node)
                    && (node.IsLoaded == false || node.Subfolders.Count > 0 || node.AllItems.Count > 0 || node.AllLinks.Count > 0))
                {
                    var viewModel = _viewModel;
                    folderMaintenance.Add(CreateActionItem("Ungroup folder items", () => _ = viewModel.UngroupSelectedFolderAsync()));
                }

                if (_viewModel.CanCreateFolderFromSelection())
                {
                    var viewModel = _viewModel;
                    folderMaintenance.Add(CreateActionItem("Create folder from selected…", () => _ = viewModel.CreateFolderFromSelectionAsync()));
                }

                AddSection(menu, folderMaintenance);
                if (InventoryCallingCards.FolderOffersConference(node) && _owner is { } conferenceOwner)
                {
                    // "Conference Chat Folder" (llinventorybridge.cpp:4818-4827): Inventory.BeginIMSession "everyone".
                    var folder = node;
                    AddSection(menu, [CreateActionItem("Start conference chat", () => _ = StartCallingCardConferenceAsync([folder], folder.Name))]);
                }

                var libraryItems = new List<MenuItem>();
                AddIfCanExecute(libraryItems, "Copy to My Inventory…", _viewModel.CopyToInventoryCommand);
                AddSection(menu, libraryItems);
                AddShowInMainPanel(menu, node);
                return menu;
            }

            var primaryItems = new List<MenuItem>();
            if (node.IsNotecard || node.IsScript || node.IsTexture || node.IsSound || node.IsGesture
                || node.IsAnimation || node.IsLandmark || node.IsCallingCard
                || node.Item?.AssetType is 56 or 57)
            {
                // addOpenRightClickMenuOption (llinventorybridge.cpp:1104-1112): links say Open Original.
                AddIfCanExecute(primaryItems, node.IsLink ? "Open Original" : "Open", _viewModel.OpenSelectedCommand);
            }

            AddItemTypeActions(primaryItems, node, _viewModel);
            if (node.IsLandmark)
            {
                primaryItems.Add(CreateActionItem("Show on map", () => _ = OpenLandmarkForNodeAsync(node)));
                var teleport = CreateActionItem("Teleport to landmark", () => _ = _owner?.TeleportToLandmarkAsync(node.TargetId, node.Source, node.Name));
                teleport.IsEnabled = _owner?.RlvAllowsTeleportToLandmark != false;
                primaryItems.Add(teleport);
                primaryItems.Add(CreateActionItem("About landmark", () => _ = ShowLandmarkAboutAsync(node)));
                primaryItems.Add(CreateActionItem("Copy SLurl", () => _ = CopyLandmarkSlurlAsync(node)));
                if (node.Source == InventorySource.Personal && node.IsLink == false && _viewModel is { } landmarks)
                {
                    var isFavorite = InventoryViewModel.IsBelowFavorites(node);
                    primaryItems.Add(CreateActionItem(isFavorite ? "Move to Landmarks" : "Move to favourite places", () => _ = landmarks.MoveLandmarkAsync(node, isFavorite == false)));
                }
            }

            if (node.Item is { } settingsItem && MyEnvironmentsViewModel.IsSettingsItem(settingsItem) && _owner is { } environmentOwner)
            {
                // LLSettingsBridge "Settings Apply Local" (llinventorybridge.cpp:7909-7917, 7995-7996).
                var source = node.Source;
                primaryItems.Add(CreateActionItem("Apply Only To Myself", () => _ = environmentOwner.ApplyLocalEnvironmentAsync(settingsItem, source)));
            }

            if (node.IsGesture == true)
            {
                // LLGestureBridge: "Deactivate" for an active gesture, else "Activate" (llinventorybridge.cpp:7041-7048).
                AddIfCanExecute(primaryItems, _viewModel.IsGestureActive(node) ? "Deactivate" : "Activate", _viewModel.ToggleGestureSelectedCommand);
            }
            else if (node.IsObject == true && node.IsFolderLink == false)
            {
                // LLObjectBridge (llinventorybridge.cpp:7395-7428): a worn object offers Detach From Yourself (its Touch and
                // Edit come from AddItemTypeActions); an unworn one Wear, Add and the attach menus.
                if (node.IsWorn)
                {
                    AddIfCanExecute(primaryItems, "Detach From Yourself", _viewModel.TakeOffSelectedCommand, _viewModel.IsTakeOffLocked);
                }
                else
                {
                    AddIfCanExecute(primaryItems, "Wear", _viewModel.WearSelectedCommand, _viewModel.IsWearLocked);
                    AddIfCanExecute(primaryItems, "Add", _viewModel.AddSelectedCommand, _viewModel.IsAddLocked);
                    var occupants = _viewModel.GetAttachmentOccupants()
                        .ToDictionary(occupant => occupant.Point, occupant => occupant.Name);
                    primaryItems.Add(BuildAttachmentPointMenu("Attach To", AttachmentPoints.Body, node, _viewModel, occupants));
                    primaryItems.Add(BuildAttachmentPointMenu("Attach To HUD", AttachmentPoints.Hud, node, _viewModel, occupants));
                    AddIfCanExecute(primaryItems, "Attach to point…", _viewModel.AttachSelectedCommand);
                }
            }
            else if (node.IsWearable == true && node.IsFolderLink == false)
            {
                // LLWearableBridge (llinventorybridge.cpp:7668-7697): Wear only while not worn; clothing (multi-wear) also
                // gets Add, greyed while worn, and Take Off, greyed while not worn. Body parts have neither.
                if (node.IsWorn == false)
                {
                    AddIfCanExecute(primaryItems, "Wear", _viewModel.WearSelectedCommand, _viewModel.IsWearLocked);
                }

                if (node.Item?.AssetType == 5)
                {
                    AddWithState(primaryItems, "Add", _viewModel.AddSelectedCommand, node.IsWorn == false);
                    AddWithState(primaryItems, "Take Off", _viewModel.TakeOffSelectedCommand, node.IsWorn);
                }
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
            if (node.IsCallingCard && node.IsFolderLink == false && node.IsInTrash == false)
            {
                AddSection(menu, BuildCallingCardItems(node));
            }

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
                var copyAsset = CreateActionItem(
                    "Copy asset UUID",
                    () => CopyToClipboard(assetId.ToString("D"), "Asset UUID copied to the clipboard."));
                copyAsset.IsEnabled = ShownAssetId.MayCopy(assetId, node.Item.OwnerMask, node.Source == InventorySource.Library);
                copyItems.Add(copyAsset);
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
            AddIfCanExecute(maintenanceItems, "Give to…", _viewModel.OfferSelectedCommand, _viewModel.IsOfferLocked);
            AddIfCanExecute(maintenanceItems, "Move to Trash", _viewModel.TrashSelectedCommand);
            if (_viewModel.CanCreateFolderFromSelection())
            {
                var viewModel = _viewModel;
                maintenanceItems.Add(CreateActionItem("Create folder from selected…", () => _ = viewModel.CreateFolderFromSelectionAsync()));
            }

            AddSection(menu, maintenanceItems);
            AddShowInMainPanel(menu, node);
            return menu;
        }

        /// <summary>
        /// LLCallingCardBridge's entries (llinventorybridge.cpp:6758-6773): Send Instant Message needs a good card (a
        /// creator other than the agent); Offer Teleport, Request Teleport and Conference Chat also need the friend online.
        /// </summary>
        private List<MenuItem> BuildCallingCardItems(InventoryTreeNodeViewModel node)
        {
            var items = new List<MenuItem>();
            if (_owner is not { } owner)
            {
                return items;
            }

            var resident = InventoryCallingCards.Resident(node, owner.SelfId);
            var good = resident != Guid.Empty;
            var online = good && owner.IsFriendOnline(resident);
            var name = good ? owner.ResidentNameFor(resident, node.Name) : node.Name;
            var im = CreateActionItem("Send instant message", () =>
            {
                // begin_im (llinventorybridge.cpp:6641-6657).
                owner.OpenDirectMessage(resident, name, isKnown: true);
                DiagnosticsHub.Record("inventory-item-action", "Calling card action.", new { action = "begin_im", itemId = node.TargetId, resident });
            });
            im.IsEnabled = good && owner.RlvAllowsConversation(resident);
            var offer = CreateActionItem("Offer teleport…", () =>
            {
                DiagnosticsHub.Record("inventory-item-action", "Calling card action.", new { action = "lure", itemId = node.TargetId, resident });
                _ = DiagnosticPromptText is { } reason
                    ? owner.OfferTeleportToAsync(resident, name, reason)
                    : RequestPrompts.OfferTeleportAsync(owner, this, resident, name);
            });
            offer.IsEnabled = online;
            var request = CreateActionItem("Request teleport…", () =>
            {
                DiagnosticsHub.Record("inventory-item-action", "Calling card action.", new { action = "request_lure", itemId = node.TargetId, resident });
                _ = DiagnosticPromptText is { } reason
                    ? owner.RequestTeleportFromAsync(resident, name, reason)
                    : RequestPrompts.RequestTeleportAsync(owner, this, resident, name);
            });
            request.IsEnabled = online;
            var conference = CreateActionItem("Start conference chat", () => _ = StartCallingCardConferenceAsync([node], null));
            conference.IsEnabled = online;
            items.Add(im);
            items.Add(offer);
            items.Add(request);
            items.Add(conference);
            return items;
        }

        /// <summary>
        /// LLInventoryPanel::beginIMSession (llinventorypanel.cpp:1753-1838): a conference with the online friends behind
        /// the selected calling cards or folders, titled by the folder (else "Multi-person chat"). The official viewer
        /// indexes members[0] without a check; with nobody online this announces it instead.
        /// </summary>
        private async Task StartCallingCardConferenceAsync(IReadOnlyList<InventoryTreeNodeViewModel> selection, string? title)
        {
            if (_owner is not { } owner)
            {
                return;
            }

            var members = InventoryCallingCards.ConferenceMembers(selection, owner.SelfId, owner.IsFriendOnline);
            DiagnosticsHub.Record("inventory-item-action", "Calling card conference.", new { action = "begin_im_session", title, members, selected = selection.Select(row => row.TargetId).ToArray() });
            if (members.Count == 0)
            {
                owner.Announcer.Announce("None of these residents are online friends, so no conference was started.", AnnouncementPriority.Polite);
                return;
            }

            await owner.StartConferenceAsync(members, title);
        }

        private void AddShowInMainPanel(ContextMenu menu, InventoryTreeNodeViewModel node)
        {
            if (_menuFromFolderWindow && _viewModel is { } viewModel)
            {
                AddSection(menu, [CreateActionItem("Show in Main Panel", () =>
                {
                    // LLInventoryPanel::openInventoryPanelAndSetSelection (llinventorybridge.cpp:1824-1828).
                    Activate();
                    _ = viewModel.ShowInMainPanelAsync(node);
                })]);
            }
        }

        /// <summary>
        /// The per-type entries of menu_inventory.xml: Sound Play, Animation Play Inworld/Locally, Gesture Play,
        /// Texture Save As, Wearable Edit and, on worn objects, Attachment Touch/Edit.
        /// </summary>
        private void AddItemTypeActions(List<MenuItem> items, InventoryTreeNodeViewModel node, InventoryViewModel viewModel)
        {
            if (_owner is not { } owner || node.IsFolderLink)
            {
                return;
            }

            if (node.IsSound)
            {
                items.Add(CreateActionItem("Play", () => _ = viewModel.PlaySoundAsync(node)));
            }

            if (node.IsAnimation)
            {
                // LLAnimationBridge playworld/playlocal (llinventorybridge.cpp:7110-7130) open the preview and play.
                items.Add(CreateActionItem("Play Inworld", () => new AnimationWindow(owner, node.TargetId, node.Name, node.Source, autoPlayLocally: false).Show(this)));
                items.Add(CreateActionItem("Play Locally", () => new AnimationWindow(owner, node.TargetId, node.Name, node.Source, autoPlayLocally: true).Show(this)));
            }

            if (node.IsGesture)
            {
                items.Add(CreateActionItem("Play", () => _ = viewModel.PlayGestureAsync(node)));
            }

            if (node.IsTexture)
            {
                var save = CreateActionItem("Save as…", () => _ = SaveSelectedTexturesAsync([node]));
                save.IsEnabled = InventoryViewModel.CanSaveTexture(node);
                items.Add(save);
            }

            if (node.IsWearable && node.IsGesture == false)
            {
                // Wearable Edit (llinventorybridge.cpp:7655-7666): needs modify rights; editOnAvatar edits the worn copy.
                var editWearable = CreateActionItem("Edit", () => EditWornWearable(node));
                editWearable.IsEnabled = node.IsWorn && InventoryViewModel.CanModifyItem(node);
                items.Add(editWearable);
            }

            if (node.IsObject && node.IsWorn)
            {
                // Attachment Touch / Wearable Edit on worn objects (llinventorybridge.cpp:7395-7410).
                var attachment = viewModel.FindWornAttachment(node);
                var touch = CreateActionItem("Touch", () =>
                {
                    if (attachment is not null)
                    {
                        _ = owner.TouchObjectAsync(attachment.Id, node.Name);
                    }
                });
                touch.IsEnabled = attachment is not null && (attachment.Flags & ObjectFlags.HandlesTouch) != 0;
                items.Add(touch);
                var edit = CreateActionItem("Edit", () =>
                {
                    if (attachment is not null)
                    {
                        owner.RequestObjectEdit(attachment.Id, node.Name);
                    }
                });
                edit.IsEnabled = attachment is not null && InventoryViewModel.CanModifyItem(node);
                items.Add(edit);
            }
        }

        /// <summary>LLAgentWearables::editWearable: opens the appearance editor on the worn wearable.</summary>
        private void EditWornWearable(InventoryTreeNodeViewModel node)
        {
            if ((global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow main)
            {
                return;
            }

            var type = (int)((node.Item?.Flags ?? 0) & 0xFF);
            var editor = main.OpenAppearanceEditor(type);
            editor?.ViewModel?.SelectItem(node.TargetId);
        }

        /// <summary>Copy SLurl (llinventorybridge.cpp:1870-1885): the landmark's maps URL on the clipboard.</summary>
        private async Task CopyLandmarkSlurlAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner?.Client is not { } client)
            {
                return;
            }

            try
            {
                var target = await LandmarkService.ResolveAsync(client, node.TargetId, node.Source, node.Name, _owner.SessionToken);
                var slurl = InventoryViewModel.RequireLandmarkSlurl(target);
                CopyToClipboard(slurl, "SLurl copied to the clipboard.");
                DiagnosticsHub.Record("inventory-item-action", "Landmark SLurl copied.", new { action = "copy_slurl", itemId = node.TargetId, slurl });
            }
            catch (Exception exception)
            {
                _owner.Announcer.Announce($"The SLurl could not be made: {ErrorText.Describe(exception)}", AnnouncementPriority.Assertive);
            }
        }

        /// <summary>
        /// About Landmark (llinventorybridge.cpp:6491-6500 opens the place profile): the landmark's parcel through
        /// RemoteParcelRequest and ParcelInfoRequest, shown with its snapshot.
        /// </summary>
        private async Task ShowLandmarkAboutAsync(InventoryTreeNodeViewModel node)
        {
            if (_owner?.Client is not { } client)
            {
                return;
            }

            var owner = _owner;
            var source = node.Source;
            await LandmarkPlaceWindow.ShowAsync(owner, this, node.Name, node.TargetId,
                () => LandmarkService.ResolveAsync(client, node.TargetId, source, node.Name, owner.SessionToken)).ConfigureAwait(true);
        }

        /// <summary>
        /// Texture Save As (llinventorybridge.cpp:6290-6305, LLPreviewTexture::saveAs) to a PNG, and Save Selected As,
        /// which writes every selected texture into one picked folder (saveMultipleTextures, llinventoryfunctions.cpp:3790-3823).
        /// Textures without full permissions are skipped, matching the single-item gate.
        /// </summary>
        private async Task SaveSelectedTexturesAsync(IReadOnlyList<InventoryTreeNodeViewModel> nodes)
        {
            if (_owner?.Client is not { } client || nodes.Count == 0)
            {
                return;
            }

            var savable = nodes.Where(InventoryViewModel.CanSaveTexture).ToArray();
            if (savable.Length == 0)
            {
                _owner.Announcer.Announce("Only full-permission textures can be saved.", AnnouncementPriority.Assertive);
                return;
            }

            var names = InventoryViewModel.TextureSaveNames(savable.Select(node => node.Name).ToArray());
            var targets = new List<(InventoryTreeNodeViewModel Node, Func<Task<Stream>> Open, string Name)>();
            if (DiagnosticSavePath is { } diagnosticPath)
            {
                for (var index = 0; index < savable.Length; index++)
                {
                    var path = nodes.Count == 1 ? diagnosticPath : Path.Combine(diagnosticPath, names[index]);
                    targets.Add((savable[index], () => Task.FromResult<Stream>(File.Create(path)), Path.GetFileName(path)));
                }
            }
            else if (savable.Length == 1 && nodes.Count == 1)
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save texture",
                    SuggestedFileName = names[0],
                    DefaultExtension = "png",
                    FileTypeChoices = [new FilePickerFileType("PNG image") { Patterns = ["*.png"] }],
                });
                if (file is null)
                {
                    return;
                }

                targets.Add((savable[0], file.OpenWriteAsync, file.Name));
            }
            else
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Save textures to folder" });
                if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } folderPath)
                {
                    return;
                }

                for (var index = 0; index < savable.Length; index++)
                {
                    var path = Path.Combine(folderPath, names[index]);
                    targets.Add((savable[index], () => Task.FromResult<Stream>(File.Create(path)), names[index]));
                }
            }

            await SaveTexturesAsync(client, targets, nodes.Count - savable.Length);
        }

        private async Task SaveTexturesAsync(SecondLifeClient client, IReadOnlyList<(InventoryTreeNodeViewModel Node, Func<Task<Stream>> Open, string Name)> targets, int skipped)
        {
            if (_owner is not { } owner)
            {
                return;
            }

            var saved = 0;
            var failed = 0;
            foreach (var (node, open, name) in targets)
            {
                try
                {
                    var assetId = node.Item?.AssetId is { } known && known != Guid.Empty
                        ? known
                        : (await client.Inventory.FetchItemDetailsAsync(node.TargetId, node.Source, owner.SessionToken)).AssetId ?? Guid.Empty;
                    var bitmap = assetId == Guid.Empty
                        ? null
                        : await owner.Textures.GetTextureAsync(client, assetId, owner.SessionToken, maximumDimension: 0);
                    if (bitmap is null)
                    {
                        failed++;
                        continue;
                    }

                    await using var stream = await open();
                    stream.SetLength(0);
                    bitmap.Save(stream);
                    saved++;
                    DiagnosticsHub.Record("inventory-item-action", "Texture saved.", new { action = "save_as", itemId = node.TargetId, assetId, file = name, bitmap.PixelSize.Width, bitmap.PixelSize.Height });
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    failed++;
                    DiagnosticsHub.Record("inventory-item-action", "Texture save failed.", new { action = "save_as", itemId = node.TargetId, error = exception.GetType().Name });
                }
            }

            var message = $"Saved {saved} texture{(saved == 1 ? string.Empty : "s")}.";
            if (failed > 0)
            {
                message += $" {failed} could not be loaded or written.";
            }

            if (skipped > 0)
            {
                message += $" {skipped} skipped without full permissions.";
            }

            owner.Announcer.Announce(message, failed > 0 ? AnnouncementPriority.Assertive : AnnouncementPriority.Polite);
        }

        private static MenuItem BuildWearableCreateMenu(string header, IReadOnlyList<(string Label, int Type)> types, InventoryViewModel viewModel)
        {
            var menu = new MenuItem { Header = header };
            foreach (var (label, type) in types)
            {
                menu.Items.Add(CreateActionItem($"New {label.ToLowerInvariant()}…", () => _ = viewModel.CreateInSelectedFolderAsync(InventoryCreateKind.Wearable, type)));
            }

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
                var item = CreateActionItem(label, () => _ = viewModel.AttachNodeToPointAsync(node, info.Point));
                item.IsEnabled = viewModel.RlvAllowsAttaching(node, info.Point);
                menu.Items.Add(item);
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

        /// <summary>Diagnostics (inventoryMenu): the menu a right-click on the current selection would open.</summary>
        /// <param name="fromFolderWindow">Build the menu a separate folder window shows (adds Show in Main Panel).</param>
        internal ContextMenu BuildMenuForDiagnostics(bool fromFolderWindow = false)
        {
            if (_viewModel is null)
            {
                return new ContextMenu();
            }

            _menuFromFolderWindow = fromFolderWindow;
            try
            {
                return _viewModel.SelectedSet.Count > 1
                    ? BuildMultipleSelectionMenu()
                    : _viewModel.SelectedNode is { } node ? BuildInventoryMenu(node) : new ContextMenu();
            }
            finally
            {
                _menuFromFolderWindow = false;
            }
        }

        /// <summary>Every header in the menu, submenu entries as "Parent/Child".</summary>
        internal static List<string> MenuHeaders(ItemsControl menu, string prefix = "")
        {
            var headers = new List<string>();
            foreach (var entry in menu.Items.OfType<MenuItem>())
            {
                var header = prefix + HeaderText(entry);
                headers.Add(entry.IsEnabled ? header : header + " (disabled)");
                if (entry.Items.Count > 0)
                {
                    headers.AddRange(MenuHeaders(entry, header + "/"));
                }
            }

            return headers;
        }

        private static string? HeaderText(MenuItem entry) => entry.Header is TextBlock block ? block.Text : entry.Header as string;

        internal static MenuItem? FindMenuItem(ItemsControl menu, string path)
        {
            // A header may itself contain a slash: try the whole path first.
            if (menu.Items.OfType<MenuItem>().FirstOrDefault(entry => string.Equals(HeaderText(entry), path, StringComparison.Ordinal)) is { } whole)
            {
                return whole;
            }

            var slash = path.IndexOf('/');
            var head = slash < 0 ? path : path[..slash];
            var match = menu.Items.OfType<MenuItem>().FirstOrDefault(entry => string.Equals(HeaderText(entry), head, StringComparison.Ordinal));
            return match is null || slash < 0 ? match : FindMenuItem(match, path[(slash + 1)..]);
        }

        /// <summary>Runs a menu entry the way a click would: its command, else its Click handlers.</summary>
        internal static void InvokeMenuItem(MenuItem item, bool switchMark = true)
        {
            if (switchMark == true)
            {
                SwitchCheckMark(item);
            }

            if (item.Command is { } command)
            {
                if (command.CanExecute(item.CommandParameter))
                {
                    command.Execute(item.CommandParameter);
                }

                return;
            }

            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        /// <summary>What a real click does to a check or radio mark before anything else (DefaultMenuInteractionHandler.Click).</summary>
        internal static void SwitchCheckMark(MenuItem item)
        {
            if (item.ToggleType != MenuItemToggleType.None)
            {
                item.IsChecked = item.ToggleType == MenuItemToggleType.Radio || item.IsChecked == false;
            }
        }

        private static MenuItem CreateActionItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }

        /// <param name="locked">An RLV lock alone stops the command: the entry shows greyed instead of missing.</param>
        private static void AddIfCanExecute(ICollection<MenuItem> items, string header, ICommand command, bool locked = false)
        {
            if (locked || command.CanExecute(null))
            {
                items.Add(CommandItem(header, command));
            }
        }

        /// <summary>An entry the official menu keeps visible but greys out (<c>disabled_items</c>) when it does not apply.</summary>
        private static void AddWithState(ICollection<MenuItem> items, string header, ICommand command, bool enabled)
        {
            var item = CommandItem(header, command);
            item.IsEnabled = enabled && command.CanExecute(null);
            items.Add(item);
        }

        private async Task CopyOutfitListAsync()
        {
            if (_viewModel is not null && await _viewModel.BuildOutfitListTextAsync().ConfigureAwait(true) is { } text)
            {
                CopyToClipboard(text, "Outfit list copied to the clipboard.");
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
            var node = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as InventoryTreeNodeViewModel
                ?? _viewModel.SelectedNode;
            if (node is null || node.IsFolder == true)
            {
                return;
            }

            _viewModel.SelectedNode = node;
            await _viewModel.ActivateNodeAsync(node);
        }

        /// <summary>The keys for what is chosen in the tree or in a folder view: copy, cut, paste, rename and move to Trash.</summary>
        public bool HandleItemKey(KeyEventArgs e)
        {
            var command = (e.Key, e.KeyModifiers) switch
            {
                (Key.C, KeyModifiers.Control) => _viewModel?.CopyClipboardCommand,
                (Key.X, KeyModifiers.Control) => _viewModel?.CutClipboardCommand,
                (Key.V, KeyModifiers.Control) => _viewModel?.PasteCommand,
                (Key.V, KeyModifiers.Control | KeyModifiers.Shift) => (ICommand?)_viewModel?.PasteLinkCommand,
                (Key.F2, KeyModifiers.None) => _viewModel?.RenameSelectedCommand,
                // Both ask first. What is in Trash already goes for good
                (Key.Delete, KeyModifiers.None) when _viewModel?.TrashSelectedCommand.CanExecute(null) == true => _viewModel.TrashSelectedCommand,
                (Key.Delete, KeyModifiers.None) => _viewModel?.PurgeSelectedCommand,
                _ => null,
            };
            if (command?.CanExecute(null) != true)
            {
                return false;
            }

            e.Handled = true;
            command.Execute(null);
            return true;
        }

        /// <summary>A row that was chosen for the user, as a new folder is, gets the focus when the tree has it: the arrow keys go on from there.</summary>
        private void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (InventoryTree.SelectedItems.Count == 1 && FocusManager?.GetFocusedElement() is TreeViewItem focused && InventoryTree.IsKeyboardFocusWithin
                        && InventoryTree.SelectedItem is { } chosen && ReferenceEquals(focused.DataContext, chosen) == false
                        && InventoryTree.TreeContainerFromItem(chosen) is TreeViewItem { IsEffectivelyVisible: true } row)
                    {
                        row.Focus();
                        row.BringIntoView();
                    }
                },
                DispatcherPriority.Loaded);
        }

        private async void OnTreeKeyDown(object? sender, KeyEventArgs e)
        {
            if (_viewModel is null || HandleItemKey(e))
            {
                return;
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

            var entry = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as OutfitEntryViewModel
                ?? _viewModel.SelectedOutfitEntry;
            if (entry is null)
            {
                return;
            }

            _viewModel.SelectedOutfitEntry = entry;
            var menu = new ContextMenu();
            menu.Items.Add(CommandItem("Take off", _viewModel.TakeOffOutfitCommand));
            menu.Items.Add(CommandItem("Replace with selected inventory item", _viewModel.ReplaceOutfitCommand));
            if (entry.Layer is { Count: > 1 })
            {
                menu.Items.Add(CommandItem("Move outwards", _viewModel.MoveLayerOutCommand));
                menu.Items.Add(CommandItem("Move towards the skin", _viewModel.MoveLayerInCommand));
            }

            if (entry.IsGesture == true)
            {
                menu.Items.Add(CommandItem("Deactivate gesture", _viewModel.DeactivateOutfitGestureCommand));
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(CreateActionItem(
                "Find in inventory",
                async () =>
                {
                    InventoryTabs.SelectedIndex = 0;
                    await _viewModel.ShowOutfitEntryInInventoryAsync(entry);
                    ShowSelectedInTree();
                }));
            menu.Open(OutfitList);
            e.Handled = true;
        }

        /// <summary>Goes to the Search tab with the cursor in its text field.</summary>
        public void ShowSearch()
        {
            InventoryTabs.SelectedIndex = 1;
            Dispatcher.UIThread.Post(() => InventorySearchBox.Focus(), DispatcherPriority.Loaded);
        }

        private async void OnSearchInsideClick(object? sender, RoutedEventArgs e) => await (_viewModel?.SearchInsideAsync() ?? Task.CompletedTask);

        private async void OnFindDeadLandmarksClick(object? sender, RoutedEventArgs e) => await (_viewModel?.FindDeadLandmarksAsync() ?? Task.CompletedTask);

        private async void OnFindBrokenLinksClick(object? sender, RoutedEventArgs e) => await (_viewModel?.FindBrokenLinksAsync() ?? Task.CompletedTask);

        private async void OnFindEmptyFoldersClick(object? sender, RoutedEventArgs e) => await (_viewModel?.FindEmptyFoldersAsync() ?? Task.CompletedTask);

        private async Task CompareFolderAsync(InventoryTreeNodeViewModel first, InventoryTreeNodeViewModel? second)
        {
            if (_viewModel is not { } model || (second ?? await new FolderPickerWindow(model.Roots.ToArray(), $"Compare {first.Name} with").ShowDialog<InventoryTreeNodeViewModel?>(this)) is not { } other)
            {
                return;
            }

            if (ReferenceEquals(first, other) || InventoryViewModel.CanCompareFolder(other) == false)
            {
                _owner?.Announcer.Announce("Choose another folder to compare with.", AnnouncementPriority.Assertive);
                return;
            }

            var window = new FolderCompareWindow(model, first, other);
            window.ShowItemRequested += id => _ = ShowComparedItemAsync(model, id);
            window.Show(this);
        }

        private async Task ShowComparedItemAsync(InventoryViewModel model, Guid itemId)
        {
            if (await model.ShowItemAsync(itemId))
            {
                ShowSelectedInTree();
                Activate();
            }
        }

        private void OnFindCopiesClick(object? sender, RoutedEventArgs e) => _viewModel?.FindCopies();

        private async void OnTrashFindsClick(object? sender, RoutedEventArgs e) => await (_viewModel?.TrashFindsAsync() ?? Task.CompletedTask);

        private void OnStopDeepSearchClick(object? sender, RoutedEventArgs e) => _viewModel?.StopDeepSearch();

        private async void OnShowSearchRowClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.SelectedSearchRow is { } row && await _viewModel.SelectSearchRowAsync(row))
            {
                _viewModel.LeaveSingleFolderMode();
                ShowSelectedInTree();
            }
        }

        /// <summary>Goes to the Inventory tab and scrolls to what is selected.</summary>
        public async void ShowSelectedInTree()
        {
            InventoryTabs.SelectedIndex = 0;
            // A folder that was just opened for it has no rows yet
            for (var tried = 0; tried < 20 && IsVisible && InventoryTabs.SelectedIndex == 0; tried++)
            {
                await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                if (_viewModel?.SelectedNode is not { } node)
                {
                    return;
                }

                InventoryTree.ScrollIntoView(node);
                InventoryTree.UpdateLayout();
                // The arrow keys go on from the row that was asked for, and a screen reader says it
                if (IsActive && InventoryTree.TreeContainerFromItem(node) is Control { IsEffectivelyVisible: true } row && row.Focus(NavigationMethod.Directional))
                {
                    row.BringIntoView();
                    return;
                }

                await Task.Delay(100);
            }
        }

        private void OnSavedSearchesClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not { } model || sender is not Control button)
            {
                return;
            }

            var menu = new ContextMenu();
            foreach (var saved in model.SavedSearches)
            {
                // Underscores of a name are not access keys
                menu.Items.Add(CreateActionItem(saved.Name.Replace("_", "__", StringComparison.Ordinal), () => model.UseSearch(saved)));
            }

            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }

            menu.Items.Add(CreateActionItem("Save this search…", () => _ = SaveSearchAsync(model)));
            if (model.SavedSearches.Count > 0)
            {
                var delete = new MenuItem { Header = "Delete" };
                foreach (var saved in model.SavedSearches)
                {
                    delete.Items.Add(CreateActionItem(saved.Name.Replace("_", "__", StringComparison.Ordinal), () => model.DeleteSearch(saved.Name)));
                }

                menu.Items.Add(delete);
            }

            menu.Open(button);
        }

        private async Task SaveSearchAsync(InventoryViewModel model)
        {
            var name = await new TextPromptWindow("Save this search", "Name of the search", model.SearchText.Trim()).ShowDialog<string?>(this);
            if (string.IsNullOrWhiteSpace(name) == false)
            {
                model.SaveSearch(name);
            }
        }

        private async void OnSearchRowDoubleTapped(object? sender, TappedEventArgs e)
        {
            await ActivateSearchRowAsync();
        }

        private async void OnSearchListKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete && _viewModel is not null && ChosenSearchRows() is { Count: > 0 } rows)
            {
                e.Handled = true;
                await _viewModel.TrashSearchRowsAsync(rows);
            }
            else if (e.Key == Key.F2 && _viewModel is not null && ChosenSearchRows() is { Count: > 0 } renamed)
            {
                e.Handled = true;
                _viewModel.RequestBulkRename(renamed);
            }
        }

        private List<InventoryTreeNodeViewModel> ChosenSearchRows() =>
            InventorySearchList.SelectedItems?.OfType<InventoryTreeNodeViewModel>().ToList() ?? [];

        private async Task ActivateSearchRowAsync()
        {
            if (_viewModel?.SelectedSearchRow is { } row && await _viewModel.SelectSearchRowAsync(row) && _viewModel.SelectedNode is { } node)
            {
                await _viewModel.ActivateNodeAsync(node);
            }
        }

        private async void OnSearchRowContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            e.Handled = true;
            if (_viewModel is null)
            {
                return;
            }

            var row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as InventoryTreeNodeViewModel
                ?? _viewModel.SelectedSearchRow;
            if (row is null)
            {
                return;
            }

            var chosen = ChosenSearchRows();
            if (chosen.Count > 1 && chosen.Contains(row))
            {
                var several = new ContextMenu();
                var trash = new MenuItem { Header = $"Move {chosen.Count:N0} rows to Trash…" };
                trash.Click += async (_, _) => await _viewModel.TrashSearchRowsAsync(chosen);
                var rename = new MenuItem { Header = $"Rename {chosen.Count:N0} rows…", IsEnabled = chosen.Any(BulkRename.CanRename) };
                rename.Click += (_, _) => _viewModel.RequestBulkRename(chosen);
                several.Items.Add(rename);
                several.Items.Add(trash);
                several.Open(InventorySearchList);
                return;
            }

            _viewModel.SelectedSearchRow = row;
            if (await _viewModel.SelectSearchRowAsync(row) && _viewModel.SelectedNode is { } node)
            {
                BuildInventoryMenu(node).Open(InventorySearchList);
            }
        }

        private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_viewModel is null || ReferenceEquals(e.Source, InventoryTabs) == false || ReferenceEquals(InventoryTabs.SelectedItem, OutfitTab) == false)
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
