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
    public partial class InventoryWindow : Window
    {
        private readonly InventoryViewModel? _viewModel;
        private readonly MainViewModel? _owner;

        public InventoryWindow()
        {
            InitializeComponent();
        }

        public InventoryWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _viewModel = new InventoryViewModel(owner)
            {
                PromptTextAsync = async (title, label, initial) =>
                    await new TextPromptWindow(title, label, initial).ShowDialog<string?>(this),
                PromptAttachmentAsync = async name =>
                    await new AttachWindow(name).ShowDialog<AttachmentPoint?>(this),
                PickFolderAsync = async roots =>
                    await new FolderPickerWindow(roots).ShowDialog<InventoryTreeNodeViewModel?>(this),
            };
            _viewModel.OpenEditorRequested += OnOpenEditorRequested;
            _viewModel.ItemPropertiesRequested += OnItemPropertiesRequested;
            DataContext = _viewModel;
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
            Dispatcher.UIThread.Post(
                () => new ItemPropertiesWindow(request.Name, request.Details).ShowDialog(this),
                DispatcherPriority.Background);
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

            _viewModel.SelectedNode = node;
            var menu = BuildInventoryMenu(node);
            menu.Open(InventoryTree);
            e.Handled = true;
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

                var folderMaintenance = new List<MenuItem>();
                AddIfCanExecute(folderMaintenance, "Rename…", _viewModel.RenameSelectedCommand);
                if (node.IsTrash)
                {
                    AddIfCanExecute(folderMaintenance, "Empty Trash…", _viewModel.PurgeTrashCommand);
                }

                AddSection(menu, folderMaintenance);
                return menu;
            }

            var primaryItems = new List<MenuItem>();
            if (node.IsNotecard || node.IsScript)
            {
                AddIfCanExecute(primaryItems, "Open", _viewModel.OpenSelectedCommand);
            }

            AddIfCanExecute(primaryItems, node.IsGesture ? "Activate / deactivate gesture" : "Wear / Add", _viewModel.WearSelectedCommand);
            AddIfCanExecute(primaryItems, "Wear & replace", _viewModel.WearReplaceSelectedCommand);
            AddIfCanExecute(primaryItems, "Attach…", _viewModel.AttachSelectedCommand);
            AddIfCanExecute(primaryItems, "Rez in world", _viewModel.RezSelectedCommand);
            AddIfCanExecute(primaryItems, "Properties…", _viewModel.PropertiesSelectedCommand);
            AddSection(menu, primaryItems);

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

            AddSection(menu, copyItems);

            var maintenanceItems = new List<MenuItem>();
            AddIfCanExecute(maintenanceItems, "Rename…", _viewModel.RenameSelectedCommand);
            AddIfCanExecute(maintenanceItems, "Move…", _viewModel.MoveSelectedCommand);
            AddIfCanExecute(maintenanceItems, "Copy…", _viewModel.CopySelectedCommand);
            AddIfCanExecute(maintenanceItems, "Offer…", _viewModel.OfferSelectedCommand);
            AddIfCanExecute(maintenanceItems, "Move to Trash", _viewModel.TrashSelectedCommand);
            AddSection(menu, maintenanceItems);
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
            if (_viewModel?.SelectedNode is not { } node || node.IsFolder == true)
            {
                return;
            }

            await _viewModel.ActivateNodeAsync(node);
        }

        private async void OnTreeKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || _viewModel?.SelectedNode is not { } node)
            {
                return;
            }

            e.Handled = true;
            await _viewModel.ActivateNodeAsync(node);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
