using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ItemPropertiesWindow : Window
    {
        private readonly MainViewModel? _owner;

        public ItemPropertiesWindow()
        {
            InitializeComponent();
        }

        public ItemPropertiesWindow(
            MainViewModel owner,
            Guid itemId,
            string name,
            InventorySource source,
            Action<string>? saved = null)
            : this()
        {
            _owner = owner;
            var viewModel = new ItemPropertiesViewModel(owner, itemId, name, source);
            if (saved is not null)
            {
                viewModel.Saved += (_, newName) => saved(newName);
            }

            DataContext = viewModel;
            Opened += async (_, _) => await viewModel.LoadAsync();
            Closing += (_, _) => viewModel.KeepNote();
        }

        private void OnNoteLostFocus(object? sender, RoutedEventArgs e) => (DataContext as ItemPropertiesViewModel)?.KeepNote();

        private async void OnCopyItemIdClick(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ItemPropertiesViewModel viewModel)
            {
                await CopyAsync(viewModel.ItemIdText, "Item UUID copied to the clipboard.");
            }
        }

        private async void OnCopyAssetIdClick(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ItemPropertiesViewModel viewModel)
            {
                if (viewModel.AssetIdText == "Not reported")
                {
                    _owner?.Announcer.Announce("This item has no asset UUID yet.", AnnouncementPriority.Polite);
                    return;
                }

                await CopyAsync(viewModel.AssetIdText, "Asset UUID copied to the clipboard.");
            }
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
