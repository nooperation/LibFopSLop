using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ViewerPanelsWindow : Window
    {
        public ViewerPanelsWindow()
        {
            InitializeComponent();
        }

        public ViewerPanelsWindow(MainViewModel owner)
            : this()
        {
            DataContext = owner;
        }

        public void SelectTab(int index)
        {
            if (index >= 0 && index < Tabs.Items.Count)
            {
                Tabs.SelectedIndex = index;
            }
        }

        private void OnGroupsContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            var group = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as GroupViewModel
                ?? GroupsList.SelectedItem as GroupViewModel;
            if (group is null)
            {
                return;
            }

            GroupsList.SelectedItem = group;
            var menu = new ContextMenu();
            menu.Items.Add(CreateMenuItem("Activate", group.ActivateCommand));
            menu.Items.Add(CreateMenuItem("View Info", group.InfoCommand));
            menu.Items.Add(CreateMenuItem("Copy SLurl", () => CopyToClipboard(group.CopySlurlText)));
            menu.Items.Add(CreateMenuItem("Chat", group.OpenChatCommand));
            menu.Items.Add(CreateMenuItem("Voice call", group.VoiceCallCommand));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Leave", group.LeaveCommand));
            menu.Open(GroupsList);
            e.Handled = true;
        }

        private static MenuItem CreateMenuItem(string header, System.Windows.Input.ICommand command)
        {
            return new MenuItem
            {
                Header = header,
                Command = command,
                IsEnabled = command.CanExecute(null),
            };
        }

        private static MenuItem CreateMenuItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            return item;
        }

        private void CopyToClipboard(string text)
        {
            _ = CopyToClipboardAsync(text);
        }

        private async Task CopyToClipboardAsync(string text)
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                return;
            }

            await clipboard.SetTextAsync(text);
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.Announcer.Announce("Group SLurl copied to the clipboard.", AnnouncementPriority.Polite);
            }
        }
    }
}
