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
            Opened += (_, _) =>
            {
                if (Tabs.SelectedIndex == 0)
                {
                    _ = owner.LoadFriendImagesAsync();
                }
            };
        }

        private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (ReferenceEquals(e.Source, Tabs) == false || Tabs.SelectedIndex != 0)
            {
                return;
            }

            if (DataContext is MainViewModel owner)
            {
                _ = owner.LoadFriendImagesAsync();
            }
        }

        private void OnFriendsContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (DataContext is not MainViewModel owner)
            {
                return;
            }

            var friend = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as FriendViewModel
                ?? FriendsList.SelectedItem as FriendViewModel;
            if (friend is null)
            {
                return;
            }

            FriendsList.SelectedItem = friend;
            var menu = new ContextMenu();
            menu.Items.Add(CreateMenuItem("View profile", friend.ProfileCommand));
            menu.Items.Add(CreateMenuItem("Send IM", friend.InstantMessageCommand));
            menu.Items.Add(CreateMenuItem("Offer teleport", () => _ = RequestPrompts.OfferTeleportAsync(owner, this, friend.AgentId, friend.FormattedName)));
            menu.Items.Add(CreateMenuItem("Pay", () => owner.RequestPayAsync(friend.AgentId, friend.FormattedName)));
            menu.Items.Add(CreateMenuItem("Track on map", friend.TrackCommand));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Copy name", () => CopyToClipboard(friend.FormattedName, "Friend name copied to the clipboard.")));
            menu.Items.Add(CreateMenuItem("Copy UUID", () => CopyToClipboard(friend.AgentId.ToString("D"), "Friend UUID copied to the clipboard.")));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Remove friend", friend.TerminateCommand));
            menu.Open(FriendsList);
            e.Handled = true;
        }

        public void SelectTab(int index)
        {
            if (index >= 0 && index < Tabs.Items.Count)
            {
                Tabs.SelectedIndex = index;
            }
        }

        private void OnGroupsDoubleTapped(object? sender, TappedEventArgs e)
        {
            var group = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as GroupViewModel
                ?? GroupsList.SelectedItem as GroupViewModel;
            if (group is null || DataContext is not MainViewModel)
            {
                return;
            }

            GroupsList.SelectedItem = group;
            if (group.InfoCommand.CanExecute(null) == true)
            {
                group.InfoCommand.Execute(null);
            }
        }

        private async void OnClearActiveGroupClick(object? sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel owner)
            {
                await owner.ClearActiveGroupAsync();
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
            menu.Items.Add(CreateMenuItem("Copy SLurl", () => CopyToClipboard(group.CopySlurlText, "Group SLurl copied to the clipboard.")));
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

        private void CopyToClipboard(string text, string message)
        {
            _ = CopyToClipboardAsync(text, message);
        }

        private async Task CopyToClipboardAsync(string text, string message)
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                return;
            }

            await clipboard.SetTextAsync(text);
            if (DataContext is MainViewModel viewModel)
            {
                viewModel.Announcer.Announce(message, AnnouncementPriority.Polite);
            }
        }
    }
}
