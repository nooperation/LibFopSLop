using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ObjectsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ObjectsViewModel? _viewModel;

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
            Closed += (_, _) => _viewModel.Dispose();
        }

        /// <summary>Filters the region object list to a name (the context menu's Show in Region Objects).</summary>
        public void FilterTo(string text)
        {
            if (_viewModel is null)
            {
                return;
            }

            _viewModel.FilterText = text;
            Activate();
        }

        private void OnObjectsContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (FindRow(e.Source) is not { } row)
            {
                return;
            }

            var menu = new ContextMenu();
            menu.Items.Add(CreateMenuItem("Edit…", () => row.EditCommand.Execute(null)));
            menu.Items.Add(CreateMenuItem("Properties…", () => row.PropertiesCommand.Execute(null)));
            if (row.IsClickable)
            {
                menu.Items.Add(CreateMenuItem("Touch", () => row.TouchCommand.Execute(null)));
            }

            if (row.IsSittable)
            {
                menu.Items.Add(CreateMenuItem("Sit", () => row.SitCommand.Execute(null)));
            }

            if (row.IsOwnedByMe)
            {
                menu.Items.Add(CreateMenuItem("Take", () => row.TakeCommand.Execute(null)));
            }

            if (row.TakesMoney)
            {
                menu.Items.Add(CreateMenuItem("Pay…", () => row.PayCommand.Execute(null)));
            }

            menu.Items.Add(new Separator());
            if (row.HasOwner)
            {
                menu.Items.Add(CreateMenuItem("View owner's profile", () => row.OwnerProfileCommand.Execute(null)));
            }

            menu.Items.Add(CreateMenuItem("Copy object UUID", () => CopyToClipboard(row.ObjectId.ToString("D"), "Object UUID copied to the clipboard.")));
            if (row.HasOwner)
            {
                menu.Items.Add(CreateMenuItem("Copy owner UUID", () => CopyToClipboard(row.OwnerId.ToString("D"), "Owner UUID copied to the clipboard.")));
            }

            menu.Open(ObjectsList);
            e.Handled = true;
        }

        private void OnObjectsDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
            {
                return;
            }

            if (FindRow(e.Source) is { } row)
            {
                row.EditCommand.Execute(null);
                e.Handled = true;
            }
        }

        private static RadarObjectViewModel? FindRow(object? source)
        {
            return source is Visual visual
                ? visual.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as RadarObjectViewModel
                : null;
        }

        private static MenuItem CreateMenuItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }

        private void CopyToClipboard(string text, string message)
        {
            _ = CopyToClipboardAsync(text, message);
        }

        private async Task CopyToClipboardAsync(string text, string message)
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
