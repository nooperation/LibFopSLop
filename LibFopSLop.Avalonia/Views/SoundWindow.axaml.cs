using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class SoundWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly SoundWindowViewModel? _viewModel;

        public SoundWindow()
        {
            InitializeComponent();
        }

        public SoundWindow(MainViewModel owner, Guid itemId, string name, InventorySource source, ObjectItemTarget? inObject = null)
            : this()
        {
            _owner = owner;
            _viewModel = new SoundWindowViewModel(owner, itemId, name, source, inObject);
            DataContext = _viewModel;
            Title = $"Sound — {name}";
            Opened += async (_, _) => await _viewModel.LoadAsync();
            Closed += (_, _) => _viewModel.Dispose();
        }

        private async void OnCopyItemIdClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await CopyAsync(_viewModel.ItemIdText, "Item UUID copied to the clipboard.");
            }
        }

        private async void OnCopyAssetIdClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (_viewModel.AssetIdText == "Not reported")
            {
                _owner?.Announcer.Announce("This sound has no asset UUID yet.", AnnouncementPriority.Polite);
                return;
            }

            await CopyAsync(_viewModel.AssetIdText, "Asset UUID copied to the clipboard.");
        }

        private async Task CopyAsync(string text, string message)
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
                _owner?.Announcer.Announce(message, AnnouncementPriority.Polite);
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
