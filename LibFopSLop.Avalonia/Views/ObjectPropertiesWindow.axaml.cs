using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ObjectPropertiesWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ObjectPropertiesViewModel? _viewModel;

        public ObjectPropertiesWindow()
        {
            InitializeComponent();
        }

        public ObjectPropertiesWindow(MainViewModel owner, Guid objectId, string name)
            : this()
        {
            _owner = owner;
            _viewModel = new ObjectPropertiesViewModel(owner, objectId, name);
            DataContext = _viewModel;
            Title = $"Object properties — {name}";
            Opened += async (_, _) => await _viewModel.LoadAsync();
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

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
