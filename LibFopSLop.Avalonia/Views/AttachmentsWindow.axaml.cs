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
    public partial class AttachmentsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly AttachmentsViewModel? _viewModel;

        public AttachmentsWindow()
        {
            InitializeComponent();
        }

        public AttachmentsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _viewModel = new AttachmentsViewModel(owner);
            DataContext = _viewModel;
            Closed += (_, _) => _viewModel.Dispose();
        }

        private void OnAttachmentsContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (FindRow(e.Source) is not { } row)
            {
                return;
            }

            var menu = new ContextMenu();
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
            menu.Items.Add(CreateMenuItem("View wearer's profile", () => row.ProfileCommand.Execute(null)));
            menu.Items.Add(CreateMenuItem(
                "Copy attachment item UUID",
                () => CopyToClipboard(row.AttachmentItemId, "Attachment item UUID copied to the clipboard.")));
            menu.Items.Add(CreateMenuItem(
                "Copy object UUID",
                () => CopyToClipboard(row.ObjectId, "Object UUID copied to the clipboard.")));
            menu.Items.Add(CreateMenuItem(
                "Copy wearer UUID",
                () => CopyToClipboard(row.OwnerId, "Wearer UUID copied to the clipboard.")));
            menu.Open(AttachmentsList);
            e.Handled = true;
        }

        private void OnAttachmentsDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
            {
                return;
            }

            if (FindRow(e.Source) is { } row)
            {
                row.PropertiesCommand.Execute(null);
                e.Handled = true;
            }
        }

        private static AttachmentRowViewModel? FindRow(object? source)
        {
            return source is Visual visual
                ? visual.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as AttachmentRowViewModel
                : null;
        }

        private static MenuItem CreateMenuItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }

        private void CopyToClipboard(Guid id, string message)
        {
            if (id == Guid.Empty)
            {
                _owner?.Announcer.Announce("That UUID is not reported.", AnnouncementPriority.Polite);
                return;
            }

            _ = CopyToClipboardAsync(id.ToString("D"), message);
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
