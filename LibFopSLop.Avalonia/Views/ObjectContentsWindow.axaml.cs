using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The object-contents floater equivalent: lists the task inventory of an object the agent may
    /// open (LLViewerObject::allowOpen) and works in it as the build window's Content tab does (LLPanelContents,
    /// LLTaskInvFVBridge). Opened by the Open click action, the context menu or the build window.
    /// </summary>
    public partial class ObjectContentsWindow : Window
    {
        private readonly ObjectContentsViewModel? _viewModel;
        private readonly MainViewModel? _owner;

        public ObjectContentsWindow()
        {
            InitializeComponent();
            WireDrag();
        }

        public ObjectContentsWindow(MainViewModel owner, Guid objectId, string objectName)
            : this()
        {
            _owner = owner;
            _viewModel = new ObjectContentsViewModel(owner, objectId, objectName);
            _viewModel.ConfirmAsync = async (title, question) => await new ConfirmWindow(title, question).ShowDialog<bool?>(this) == true;
            DataContext = _viewModel;
            _viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(ObjectContentsViewModel.IsBusy) or nameof(ObjectContentsViewModel.Status))
                {
                    ShowWhatIsPossible();
                }
            };
            void ShowSharing(object? sender, EventArgs e) => ShowWhatIsPossible();
            owner.EditorSharing.Changed += ShowSharing;
            Closed += (_, _) => owner.EditorSharing.Changed -= ShowSharing;
            ShowWhatIsPossible();
            Opened += async (_, _) => await _viewModel.LoadAsync();
        }

        internal Guid ObjectId => _viewModel?.ObjectId ?? Guid.Empty;

        /// <summary>Something was put into the object from the inventory.</summary>
        internal Task NoteDropAsync(string status) => _viewModel?.LoadAsync() ?? Task.CompletedTask;

        /// <summary>Retargets an already-open contents window at another object.</summary>
        public void ShowObject(Guid objectId, string objectName)
        {
            if (_viewModel is not null)
            {
                _ = _viewModel.ShowObjectAsync(objectId, objectName);
            }
        }

        /// <summary>
        /// LLPanelObjectInventory opens a script with LLLiveLSLEditor (the in-object editor). The library checks the
        /// object and script permissions when it reads the source.
        /// </summary>
        public EditorWindow? OpenScript(ObjectContentsItemViewModel item)
        {
            if (_viewModel is null || _owner is null || item.IsScript == false)
            {
                return null;
            }

            // RLV @viewscript covers scripts in objects as well as in inventory (RlvUIEnabler's preview_script filter).
            if (_owner.RlvPermits(RlvViewerFeature.Script) == false)
            {
                return null;
            }

            // The live editor is its own floater: closing the contents window must not close it (owned windows close
            // with their owner), so it hangs off the contents window's owner.
            var viewer = _owner;
            var target = new ObjectScriptTarget(_viewModel.ObjectId, _viewModel.ObjectName, item.Runtime, item.Running);
            return OpenItemWindows.Show(Owner as Window, item.ItemId,
                () => new EditorWindow(viewer, item.ItemId, item.Name, EditorKind.Script, LibFopSLop.Client.InventorySource.Personal, target), _viewModel.ObjectId);
        }

        private ObjectContentsItemViewModel[] Selected => [.. ContentsList.SelectedItems?.OfType<ObjectContentsItemViewModel>() ?? []];

        /// <summary>buildContextMenu (llpanelobjectinventory.cpp:521-556): the buttons and the menu follow the selection.</summary>
        private void ShowWhatIsPossible()
        {
            if (_viewModel is not { } view)
            {
                return;
            }

            var selected = Selected;
            var idle = view.IsBusy == false;
            var change = idle && view.CanChange;
            var one = idle && selected.Length == 1 ? selected[0] : null;
            NewScriptButton.IsEnabled = NewLuaScriptButton.IsEnabled = NewNotecardButton.IsEnabled = AddButton.IsEnabled = change;
            NewLuaScriptButton.IsVisible = view.CanCreateLua;
            TakeAllButton.IsEnabled = idle && view.All.Count > 0;
            var isShared = _owner?.EditorSharing.IsShared(view.ObjectId) == true;
            CodeButton.Content = isShared ? "Stop editing in Visual Studio Code" : "Edit in Visual Studio Code";
            CodeButton.IsEnabled = isShared || change;
            OpenButton.IsEnabled = OpenMenu.IsEnabled = one?.CanOpen == true;
            PlayButton.IsVisible = PlayMenu.IsVisible = one?.CanPlay == true;
            PropertiesButton.IsEnabled = PropertiesMenu.IsEnabled = one is not null;
            RenameButton.IsEnabled = RenameMenu.IsEnabled = change && one is not null && ObjectContentsRules.AllowsModify(one.Rights);
            TakeButton.IsEnabled = TakeMenu.IsEnabled = idle && selected.Length > 0;
            DeleteButton.IsEnabled = DeleteMenu.IsEnabled = change && selected.Length > 0;
        }

        private async void OnCodeClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not { } view || _owner?.EditorSharing is not { } sharing)
            {
                return;
            }

            if (sharing.IsShared(view.ObjectId))
            {
                sharing.Unshare(view.ObjectId);
                view.ReportSharing("Visual Studio Code no longer sees this object.");
                return;
            }

            view.ReportSharing("Reading the object for Visual Studio Code…");
            var error = await sharing.ShareObjectAsync(view.ObjectId);
            if (error.Length == 0)
            {
                error = EditorLink.EditorLinkLauncher.Open(EditorLink.EditorLinkLauncher.AddressFor(sharing.Port, sharing.RootOfShared(view.ObjectId), string.Empty));
                if (error.Length > 0)
                {
                    sharing.Unshare(view.ObjectId);
                }
            }

            view.ReportSharing(error.Length > 0 ? error : "Open in Visual Studio Code. It sees this object until you stop it here or sign out.");
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => ShowWhatIsPossible();

        private void OnMenuOpening(object? sender, CancelEventArgs e)
        {
            ShowWhatIsPossible();
            e.Cancel = Selected.Length == 0;
        }

        private void OnNewScriptClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.NewScriptAsync(ScriptLanguage.Lsl);

        private void OnNewLuaScriptClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.NewScriptAsync(ScriptLanguage.Lua);

        private void OnNewNotecardClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.NewNotecardAsync();

        private void OnAddClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && _viewModel is { } view)
            {
                new InventoryItemPickerWindow(_owner, InventoryPickKind.Any, items => _ = view.AddAsync(items), $"to put into {view.ObjectName}", allowsSeveral: true).Show(this);
            }
        }

        private void OnTakeAllClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.TakeAsync(_viewModel.All, intoNewFolder: true);

        private void OnTakeClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.TakeAsync(Selected, intoNewFolder: false);

        private void OnDeleteClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.DeleteAsync(Selected);

        private void OnPlayClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is [{ CanPlay: true } item])
            {
                _ = _viewModel?.PlayAsync(item);
            }
        }

        private void OnOpenClick(object? sender, RoutedEventArgs e) => OpenSelected();

        private bool OpenSelected()
        {
            if (Selected is not [{ CanOpen: true } item] || _owner is null || _viewModel is null)
            {
                return false;
            }

            if (item.IsScript)
            {
                OpenScript(item);
            }
            else if (item.IsNotecard)
            {
                OpenNotecard(item);
            }
            else
            {
                var view = _viewModel;
                var objectId = view.ObjectId;
                var request = new InventoryItemOpenRequest(item.ItemId, item.Name, InventorySource.Personal, item.AssetId, item.AssetType, item.Details.Item.InventoryType)
                {
                    InObject = new ObjectItemTarget(objectId, view.ObjectName, item.Details)
                    {
                        Rights = item.Rights,
                        CanChangeObject = view.CanChange,
                        Saved = () =>
                        {
                            if (IsVisible && view.ObjectId == objectId)
                            {
                                _ = view.LoadAsync();
                            }
                        },
                    },
                };
                _ = InventoryItemOpener.OpenAsync(Owner as Window ?? this, _owner, request);
            }

            return true;
        }

        /// <summary>LLTaskNotecardBridge::openItem: the notecard window reads and saves it in the object.</summary>
        private void OpenNotecard(ObjectContentsItemViewModel item)
        {
            if (_viewModel is null || _owner is null || _owner.RlvPermits(RlvViewerFeature.Notecard) == false)
            {
                return;
            }

            var target = new ObjectScriptTarget(_viewModel.ObjectId, _viewModel.ObjectName, null, null)
            {
                CanSave = _viewModel.CanChange && ObjectContentsRules.AllowsModify(item.Rights),
            };
            var viewer = _owner;
            OpenItemWindows.Show(Owner as Window ?? this, item.ItemId,
                () => new EditorWindow(viewer, item.ItemId, item.Name, EditorKind.Notecard, InventorySource.Personal, target), _viewModel.ObjectId);
        }

        private async void OnRenameClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { CanChange: true } view && Selected is [var item] && ObjectContentsRules.AllowsModify(item.Rights)
                && await new TextPromptWindow("Rename", "Name", item.Name).ShowDialog<string?>(this) is { } name && name != item.Name)
            {
                await view.RenameAsync(item, name);
            }
        }

        private async void OnPropertiesClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } view && Selected is [var item]
                && await new ObjectItemPropertiesWindow(item, view.CanChange, view.SelfId).ShowDialog<ObjectInventoryItemEdit?>(this) is { } edit)
            {
                await view.EditAsync(item, edit);
            }
        }

        private void OnItemDoubleTapped(object? sender, global::Avalonia.Input.TappedEventArgs e) => e.Handled = OpenSelected();

        private void OnItemsKeyDown(object? sender, global::Avalonia.Input.KeyEventArgs e)
        {
            switch (e.Key)
            {
                case global::Avalonia.Input.Key.Enter:
                    e.Handled = OpenSelected();
                    break;
                case global::Avalonia.Input.Key.F2 when RenameButton.IsEnabled:
                    e.Handled = true;
                    OnRenameClick(sender, e);
                    break;
                case global::Avalonia.Input.Key.Delete when DeleteButton.IsEnabled:
                    e.Handled = true;
                    OnDeleteClick(sender, e);
                    break;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
