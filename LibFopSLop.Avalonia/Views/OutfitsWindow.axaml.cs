using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The saved outfits: wear, add, save, rename and give them a picture without searching the inventory.</summary>
    public partial class OutfitsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly OutfitsViewModel? _viewModel;

        public OutfitsWindow()
        {
            InitializeComponent();
        }

        public OutfitsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _viewModel = new OutfitsViewModel(owner);
            DataContext = _viewModel;
            OutfitListBox.ContainerPrepared += (_, e) => ShowPicture(e.Container);
            OutfitListBox.ContainerClearing += (_, e) => ((e.Container as ListBoxItem)?.Content as OutfitRowViewModel ?? e.Container.DataContext as OutfitRowViewModel)?.DropPicture();
            Opened += (_, _) =>
            {
                FilterBox.Focus();
                _ = _viewModel.LoadAsync();
            };
            Closed += (_, _) => _viewModel.Dispose();
        }

        /// <summary>Asks the main window to show an outfit's folder in the inventory window.</summary>
        public event Action<Guid>? ShowInInventoryRequested;

        private void ShowPicture(Control container)
        {
            // The container gets its row right after this event.
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (container.IsAttachedToVisualTree() && container.DataContext is OutfitRowViewModel row)
                {
                    _ = row.ShowPictureAsync();
                }
            });
        }

        private void OnRandomClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.WearRandomAsync(preferFavorites: false);

        private void OnWearClick(object? sender, RoutedEventArgs e) => WearSelected();

        private void WearSelected()
        {
            if (_viewModel is { CanUseSelected: true, Selected: { } outfit })
            {
                _ = _viewModel.WearAsync(outfit);
            }
        }

        private void OnListDoubleTapped(object? sender, TappedEventArgs e)
        {
            if ((e.Source as global::Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            {
                WearSelected();
            }
        }

        private void OnListKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                WearSelected();
                e.Handled = true;
            }
        }

        private void OnAddClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.Selected is { } outfit)
            {
                _ = _viewModel.AddAsync(outfit);
            }
        }

        private void OnTakeOffClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.Selected is { } outfit)
            {
                _ = _viewModel.TakeOffAsync(outfit);
            }
        }

        private void OnSaveClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.SaveAsync();

        private async void OnSaveAsClick(object? sender, RoutedEventArgs e)
        {
            var name = await new TextPromptWindow("Save outfit as", "Outfit name").ShowDialog<string?>(this);
            if (_viewModel is not null && string.IsNullOrWhiteSpace(name) == false)
            {
                await _viewModel.SaveAsAsync(name.Trim());
            }
        }

        private void OnFavoriteClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.Selected is { } outfit)
            {
                _ = _viewModel.ToggleFavoriteAsync(outfit);
            }
        }

        private void OnPictureClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && _viewModel?.Selected is { } outfit)
            {
                new ItemThumbnailWindow(_owner, new ItemThumbnailViewModel(_owner, [new ThumbnailTarget(outfit.Id, true, outfit.Name, outfit.Folder.ThumbnailId)])).Show(this);
            }
        }

        private async void OnRenameClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.Selected is not { } outfit)
            {
                return;
            }

            var name = await new TextPromptWindow("Rename outfit", "New name", outfit.Name).ShowDialog<string?>(this);
            if (string.IsNullOrWhiteSpace(name) == false && name.Trim() != outfit.Name)
            {
                await _viewModel.RenameAsync(outfit, name.Trim());
            }
        }

        private void OnShowClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.Selected is { } outfit)
            {
                ShowInInventoryRequested?.Invoke(outfit.Id);
            }
        }

        private async void OnDeleteClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.Selected is not { } outfit)
            {
                return;
            }

            var confirmed = await new ConfirmWindow(
                $"Delete the outfit {outfit.Name}?",
                "The outfit goes to Trash. The clothes and attachments in it stay in your inventory, and what you are wearing stays on.",
                "Delete",
                "Cancel").ShowDialog<bool>(this);
            if (confirmed)
            {
                await _viewModel.TrashAsync(outfit);
            }
        }
    }
}
