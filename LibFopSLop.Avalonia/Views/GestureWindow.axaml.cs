using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class GestureWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly GestureEditorViewModel? _viewModel;

        public GestureWindow()
        {
            InitializeComponent();
        }

        public GestureWindow(MainViewModel owner, Guid itemId, string name, InventorySource source, ObjectItemTarget? inObject = null)
            : this()
        {
            _owner = owner;
            _viewModel = new GestureEditorViewModel(owner, itemId, name, source, inObject);
            DataContext = _viewModel;
            Title = $"Gesture — {name}";
            Opened += async (_, _) => await _viewModel.LoadAsync();
            UnsavedChanges.Guard(this, () => _viewModel.HasUnsavedChanges ? $"The changes to {_viewModel.Title} are" : null, _viewModel.SaveAsync);
            Closed += (_, _) => _viewModel.Dispose();
        }

        private void OnPickAnimationClick(object? sender, RoutedEventArgs e) => Pick(InventoryPickKind.Animation);

        private void OnPickSoundClick(object? sender, RoutedEventArgs e) => Pick(InventoryPickKind.Sound);

        private void Pick(InventoryPickKind kind)
        {
            if (_owner is { } owner && _viewModel is { SelectedStep: { } step } viewModel)
            {
                new InventoryItemPickerWindow(
                    owner,
                    kind,
                    items =>
                    {
                        viewModel.SelectedStep = step;
                        viewModel.UseAsset(items[0].Name, items[0].AssetId!.Value);
                    },
                    viewModel.Title,
                    allowsSeveral: false).Show(this);
            }
        }

        private async void OnCopyItemIdClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                _owner?.Announcer.Announce("The clipboard is not available.", AnnouncementPriority.Assertive);
                return;
            }

            try
            {
                await clipboard.SetTextAsync(_viewModel.ItemIdText);
                _owner?.Announcer.Announce("Item UUID copied to the clipboard.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                _owner?.Announcer.Announce($"Could not copy the text: {exception.Message}", AnnouncementPriority.Assertive);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
