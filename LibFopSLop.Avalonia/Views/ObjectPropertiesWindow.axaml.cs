using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ObjectPropertiesWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ObjectPropertiesViewModel? _viewModel;

        public ObjectPropertiesWindow()
        {
            InitializeComponent();
            SaleTypeBox.ItemsSource = new[] { "Original", "Copy", "Contents" };
        }

        public ObjectPropertiesWindow(MainViewModel owner, Guid objectId, string name)
            : this()
        {
            _owner = owner;
            _viewModel = new ObjectPropertiesViewModel(owner, objectId, name);
            DataContext = _viewModel;
            Title = $"Object properties — {name}";
            Opened += async (_, _) => await _viewModel.LoadAsync();
            GroupPanel.GroupChanged += async (_, _) => await _viewModel.LoadAsync();
            _viewModel.DetailsChanged += (_, _) => GroupPanel.Show(owner, _viewModel.Properties, [objectId], _viewModel.IsRootInWorld, _viewModel.IsGroupOwned);
        }

        private async void OnCopyObjectIdClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await CopyAsync(_viewModel.ObjectIdText);
            }
        }

        private async void OnCopyAttachmentItemIdClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (_viewModel.AttachmentItemIdText == "Not reported")
            {
                _owner?.Announcer.Announce("This object has no attachment item UUID.", AnnouncementPriority.Polite);
                return;
            }

            await CopyAsync(_viewModel.AttachmentItemIdText);
        }

        private async void OnCopyOwnerIdClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (_viewModel.OwnerIdText == "Not reported")
            {
                _owner?.Announcer.Announce("This object has no owner UUID.", AnnouncementPriority.Polite);
                return;
            }

            await CopyAsync(_viewModel.OwnerIdText);
        }

        private async Task CopyAsync(string text)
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
                _owner?.Announcer.Announce("UUID copied to the clipboard.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                _owner?.Announcer.Announce($"Could not copy the text: {exception.Message}", AnnouncementPriority.Assertive);
            }
        }

        private async void OnGroupShareClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await _viewModel.ToggleGroupShareAsync(GroupShareCheck.IsChecked == true);
            }
        }

        private async void OnEveryoneMoveClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await _viewModel.ToggleEveryoneMoveAsync(EveryoneMoveCheck.IsChecked == true);
            }
        }

        private async void OnEveryoneCopyClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await _viewModel.ToggleEveryoneCopyAsync(EveryoneCopyCheck.IsChecked == true);
            }
        }

        private async void OnNextOwnerModifyClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await _viewModel.ToggleNextOwnerModifyAsync(NextOwnerModifyCheck.IsChecked == true);
            }
        }

        private async void OnNextOwnerCopyClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await _viewModel.ToggleNextOwnerCopyAsync(NextOwnerCopyCheck.IsChecked == true);
            }
        }

        private async void OnNextOwnerTransferClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await _viewModel.ToggleNextOwnerTransferAsync(NextOwnerTransferCheck.IsChecked == true);
            }
        }

        private async void OnSaveSaleClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (int.TryParse(SalePriceBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var price) == false
                || price < 0)
            {
                _owner?.Announcer.Announce("Enter a sale price of zero or more.", AnnouncementPriority.Assertive);
                return;
            }

            var saleType = SaleTypeBox.SelectedIndex switch
            {
                1 => ObjectSaleType.Copy,
                2 => ObjectSaleType.Contents,
                _ => ObjectSaleType.Original,
            };
            await _viewModel.SaveSaleAsync(ForSaleCheck.IsChecked == true, price, saleType);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
