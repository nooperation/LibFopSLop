using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Finds objects in the region, sorts them and acts on them.</summary>
    public partial class ObjectsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ObjectsViewModel? _viewModel;
        private FoundObjectRow[] _selectedBefore = [];

        public ObjectsWindow()
        {
            InitializeComponent();
        }

        public ObjectsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _viewModel = new ObjectsViewModel(owner);
            DataContext = _viewModel;
            _viewModel.ListChanging += (_, _) => _selectedBefore = Selected;
            _viewModel.ListChanged += (_, _) => RestoreSelection();
            _viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(ObjectsViewModel.Sort) or nameof(ObjectsViewModel.IsDescending) or nameof(ObjectsViewModel.SelectedPerson))
                {
                    UpdateHeaders();
                }
            };
            Closed += (_, _) => _viewModel.Dispose();
            Opened += (_, _) => SearchBox.Focus();
            UpdateHeaders();
            UpdateButtons();
        }

        internal ObjectsViewModel? Search => _viewModel;

        private FoundObjectRow[] Selected => ObjectsList.SelectedItems?.OfType<FoundObjectRow>().ToArray() ?? [];

        /// <summary>Looks for a name (the context menu's Show in Region Objects).</summary>
        public void FilterTo(string text)
        {
            if (_viewModel is null)
            {
                return;
            }

            _viewModel.SelectedTextIn = _viewModel.TextOptions[0];
            _viewModel.FilterText = text;
            Activate();
        }

        private void RestoreSelection()
        {
            var selected = Selected;
            foreach (var row in _selectedBefore)
            {
                if (selected.Contains(row) == false && _viewModel?.Objects.Contains(row) == true)
                {
                    ObjectsList.SelectedItems?.Add(row);
                }
            }

            _selectedBefore = [];
        }

        private void UpdateHeaders()
        {
            if (_viewModel is null)
            {
                return;
            }

            foreach (var (button, text) in new[]
            {
                (DistanceHeader, "Away"),
                (NameHeader, "Name"),
                (DescriptionHeader, "Description"),
                (PriceHeader, "Price"),
                (LandImpactHeader, "Impact"),
                (PartsHeader, "Parts"),
                (PersonHeader, _viewModel.SelectedPerson.Label),
            })
            {
                var isSorted = SortOf(button) == _viewModel.Sort;
                button.Content = isSorted ? $"{text} {(_viewModel.IsDescending ? "↓" : "↑")}" : text;
                global::Avalonia.Automation.AutomationProperties.SetName(
                    button,
                    isSorted ? $"{text}, sorted {(_viewModel.IsDescending ? "downwards" : "upwards")}" : $"Sort by {text}");
            }
        }

        private static ObjectSearchSort SortOf(Control button) => Enum.Parse<ObjectSearchSort>((string)button.Tag!);

        private void UpdateButtons()
        {
            var count = Selected.Length;
            ZoomButton.IsEnabled = count == 1;
            TeleportButton.IsEnabled = count == 1;
            TouchButton.IsEnabled = count == 1;
            EditButton.IsEnabled = count > 0;
            InspectButton.IsEnabled = count > 0;
            MoreButton.IsEnabled = count > 0;
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

        private void OnHeaderClick(object? sender, RoutedEventArgs e) => _viewModel?.SortBy(SortOf((Control)sender!));

        private void OnPeopleClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not { } viewModel)
            {
                return;
            }

            var menu = new ContextMenu();
            foreach (var option in viewModel.PersonOptions)
            {
                AddItem(menu, option.Label, () => viewModel.SelectedPerson = option);
            }

            menu.Open(PeopleButton);
        }

        private void OnZoomClick(object? sender, RoutedEventArgs e) => LookAt(Selected.FirstOrDefault());

        private void LookAt(FoundObjectRow? row)
        {
            if (row?.Found is { Position: { } position } found)
            {
                _owner?.ZoomToObject(found.Id, position);
            }
        }

        private async void OnTeleportClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is { } owner && Selected is [var row, ..])
            {
                await owner.TeleportToObjectAsync(row.Found.Id, row.Name);
            }
        }

        private async void OnTouchClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is { } owner && Selected is [var row, ..])
            {
                await owner.TouchObjectAsync(row.Found.Id, row.Name);
            }
        }

        private void OnEditClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is [var row, ..] rows)
            {
                _owner?.RequestObjectEdit(row.Found.Id, row.Name, rows.Select(static selected => selected.Found.Id).ToArray());
            }
        }

        private void OnInspectClick(object? sender, RoutedEventArgs e) => _owner?.RequestObjectInspect(Selected.Select(static row => row.Found.Id).ToArray());

        private void OnMoreClick(object? sender, RoutedEventArgs e) => CreateMenu(Selected)?.Open(MoreButton);

        private void OnObjectsContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            // A right click on a line outside the selection means that line
            if (FindRow(e.Source) is { } row && Selected.Contains(row) == false)
            {
                ObjectsList.SelectedItem = row;
            }

            if (CreateMenu(Selected) is { } menu)
            {
                menu.Open(ObjectsList);
                e.Handled = true;
            }
        }

        private ContextMenu? CreateMenu(FoundObjectRow[] rows)
        {
            if (_owner is not { } owner || _viewModel is not { } viewModel || rows.Length == 0)
            {
                return null;
            }

            var menu = new ContextMenu();
            var ids = rows.Select(static row => row.Found.Id).ToArray();
            if (rows is [var row])
            {
                var found = row.Found;
                AddItem(menu, "Look at", () => LookAt(row));
                AddItem(menu, "Teleport", () => _ = owner.TeleportToObjectAsync(found.Id, row.Name));
                AddItem(menu, "Show on map", () => owner.FocusObjectOnMap(found.Id, row.Name));
                menu.Items.Add(new Separator());
                AddItem(menu, "Touch", () => _ = owner.TouchObjectAsync(found.Id, row.Name));
                AddItem(menu, "Sit", () => _ = owner.SitOnObjectAsync(found.Id, row.Name));
                if (found.Flags.HasFlag(ObjectFlags.TakesMoney))
                {
                    AddItem(menu, "Pay…", () => owner.RequestPayAsync(found.Id, row.Name, isObject: true));
                }

                if (found.IsForSale)
                {
                    AddItem(menu, "Buy…", () => owner.RequestBuyAsync(found.Id, row.Name));
                }

                AddItem(menu, "Properties…", () => owner.RequestObjectProperties(found.Id, row.Name));
            }

            AddItem(menu, "Edit…", () => OnEditClick(null, new RoutedEventArgs()));
            AddItem(menu, "Details…", () => owner.RequestObjectInspect(ids));
            menu.Items.Add(new Separator());
            AddItem(menu, "Hide", () =>
            {
                foreach (var id in ids)
                {
                    owner.DerenderObject(id);
                }
            });
            AddItem(menu, "Return…", () => _ = owner.ReturnObjectsAsync(ids));
            if (rows.All(static row => row.Found.Flags.HasFlag(ObjectFlags.OwnedByYou)))
            {
                AddItem(menu, "Delete…", () => _ = owner.DeleteObjectsAsync(ids));
            }

            menu.Items.Add(new Separator());
            if (rows is [var single])
            {
                var found = single.Found;
                foreach (var who in new[] { ObjectSearchText.Owner, ObjectSearchText.Creator, ObjectSearchText.LastOwner })
                {
                    if (found.Person(who) is var id && id != Guid.Empty)
                    {
                        var label = viewModel.PersonOptions.First(option => option.Value == who).Label;
                        AddItem(menu, $"{label}'s profile", () => owner.RequestResidentProfile(id, viewModel.PersonName(found, who)));
                    }
                }

                if (found.GroupId != Guid.Empty)
                {
                    AddItem(menu, "Group's profile", () => owner.RequestGroupInfo(found.GroupId, viewModel.PersonName(found, ObjectSearchText.Group)));
                }

                if (found.IsGroupOwned == false && found.OwnerId != Guid.Empty)
                {
                    AddItem(menu, "Only of this owner", () => viewModel.SelectedOwner = viewModel.OwnerOptions.FirstOrDefault(option => option.OwnerId == found.OwnerId) ?? viewModel.SelectedOwner);
                }
            }

            AddItem(menu, "Copy UUID", () => _ = CopyAsync(string.Join(Environment.NewLine, ids)));
            return menu;
        }

        private static void AddItem(ContextMenu menu, string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        private void OnObjectsDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (FindRow(e.Source) is { } row)
            {
                LookAt(row);
                e.Handled = true;
            }
        }

        private static FoundObjectRow? FindRow(object? source) =>
            (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as FoundObjectRow;

        private async Task CopyAsync(string text)
        {
            if (Clipboard is { } clipboard)
            {
                await global::Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
                _owner?.Announcer.Announce("Copied to the clipboard.", AnnouncementPriority.Polite);
            }
        }

        private async void OnSaveListClick(object? sender, RoutedEventArgs e)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the list of objects",
                SuggestedFileName = "objects.csv",
                DefaultExtension = "csv",
                FileTypeChoices = [new FilePickerFileType("Table (CSV)") { Patterns = ["*.csv"] }],
            });
            if (file?.TryGetLocalPath() is { } path)
            {
                SaveList(path);
            }
        }

        internal void SaveList(string path)
        {
            if (_viewModel is not { } viewModel)
            {
                return;
            }

            try
            {
                // With a byte order mark, without which Excel reads the names wrong
                using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                ObjectSearch.WriteTable(writer, viewModel.Matching, viewModel.PersonName);
                _owner?.Announcer.Announce($"Saved a list of {viewModel.Matching.Count:N0} objects.", AnnouncementPriority.Polite);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _owner?.Announcer.Announce($"The list was not saved: {exception.Message}", AnnouncementPriority.Assertive);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
