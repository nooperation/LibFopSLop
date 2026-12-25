using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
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

            var selected = FriendsList.SelectedItems?.OfType<FriendViewModel>().ToArray() ?? [];
            if (selected.Length > 1 && selected.Contains(friend) == true)
            {
                OpenSelectedFriendsMenu(owner, selected);
                e.Handled = true;
                return;
            }

            FriendsList.SelectedItem = friend;
            var menu = new ContextMenu();
            menu.Items.Add(CreateMenuItem("View profile", friend.ProfileCommand));
            menu.Items.Add(CreateMenuItem("Send IM", friend.InstantMessageCommand));
            menu.Items.Add(CreateMenuItem("Offer teleport", () => _ = RequestPrompts.OfferTeleportAsync(owner, this, friend.AgentId, friend.FormattedName)));
            menu.Items.Add(CreateMenuItem("Pay", () => owner.RequestPayAsync(friend.AgentId, friend.FormattedName)));
            menu.Items.Add(CreateMenuItem("Track on map", friend.TrackCommand));
            menu.Items.Add(CreateListsMenu(owner, [friend.AgentId]));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Copy name", () => CopyToClipboard(friend.FormattedName, "Friend name copied to the clipboard.")));
            menu.Items.Add(CreateMenuItem("Copy UUID", () => CopyToClipboard(friend.AgentId.ToString("D"), "Friend UUID copied to the clipboard.")));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Remove friend", friend.TerminateCommand));
            menu.Open(FriendsList);
            e.Handled = true;
        }

        /// <summary>menu_people_nearby_multiselect.xml for several friends: IM starts a conference, Offer Teleport asks them all.</summary>
        private void OpenSelectedFriendsMenu(MainViewModel owner, FriendViewModel[] friends)
        {
            var residents = friends.Select(friend => new ResidentPickerEntry(friend.AgentId, friend.FormattedName, string.Empty)).ToArray();
            var ids = friends.Select(friend => friend.AgentId).ToArray();
            var menu = new ContextMenu();
            var conversation = CreateMenuItem($"Start conversation ({friends.Length} people)", () => _ = owner.StartConversationWithAsync(residents));
            conversation.IsEnabled = ids.All(owner.RlvAllowsConversation);
            menu.Items.Add(conversation);
            menu.Items.Add(CreateMenuItem($"Offer teleport ({friends.Length} people)", () => _ = RequestPrompts.OfferTeleportAsync(owner, this, ids)));
            menu.Items.Add(CreateListsMenu(owner, ids));
            menu.Open(FriendsList);
        }

        /// <summary>The user's own lists, ticked where all of <paramref name="people"/> are on them.</summary>
        private MenuItem CreateListsMenu(MainViewModel owner, Guid[] people)
        {
            var lists = new MenuItem { Header = "Lists" };
            foreach (var name in owner.PeopleListNames)
            {
                var on = people.All(person => owner.IsOnPeopleList(name, person));
                // The underscore of a name is not an access key
                var item = CreateMenuItem(name.Replace("_", "__", StringComparison.Ordinal), () => owner.SetOnPeopleList(name, people, on == false));
                item.ToggleType = MenuItemToggleType.CheckBox;
                item.IsChecked = on;
                lists.Items.Add(item);
            }

            if (lists.Items.Count > 0)
            {
                lists.Items.Add(new Separator());
            }

            lists.Items.Add(CreateMenuItem("New list…", async () =>
            {
                if (await new TextPromptWindow("New list of friends", "Name").ShowDialog<string?>(this) is { } name)
                {
                    owner.SetOnPeopleList(name, people, on: true);
                }
            }));
            return lists;
        }

        private void OnPeopleListClick(object? sender, RoutedEventArgs e)
        {
            if (DataContext is not MainViewModel { ShownPeopleList: { } name } owner)
            {
                return;
            }

            var shown = owner.FriendFilter.Shown.ToArray();
            var online = shown.Where(friend => friend.Online).Select(friend => friend.AgentId).ToArray();
            var menu = new ContextMenu();
            var conversation = CreateMenuItem(
                $"Start conversation ({shown.Length} people)",
                () => _ = owner.StartConversationWithAsync(shown.Select(friend => new ResidentPickerEntry(friend.AgentId, friend.FormattedName, string.Empty)).ToArray()));
            conversation.IsEnabled = shown.Length > 0 && shown.All(friend => owner.RlvAllowsConversation(friend.AgentId));
            menu.Items.Add(conversation);
            var teleport = CreateMenuItem($"Offer teleport ({online.Length} online)", () => _ = RequestPrompts.OfferTeleportAsync(owner, this, online));
            teleport.IsEnabled = online.Length > 0;
            menu.Items.Add(teleport);
            menu.Items.Add(new Separator());
            var told = CreateMenuItem("Only tell me when these friends come and go", () => owner.FriendNoticeList = owner.FriendNoticeList == name ? null : name);
            told.ToggleType = MenuItemToggleType.CheckBox;
            told.IsChecked = owner.FriendNoticeList == name;
            told.IsEnabled = owner.Settings.FriendOnlineNotices;
            menu.Items.Add(told);
            var along = CreateMenuItem("Accept their teleport offers at once", () => owner.TeleportAcceptList = owner.TeleportAcceptList == name ? null : name);
            along.ToggleType = MenuItemToggleType.CheckBox;
            along.IsChecked = owner.TeleportAcceptList == name;
            menu.Items.Add(along);
            var colors = new MenuItem { Header = "Color of these friends" };
            foreach (var (colorName, hex) in PersonLabel.Colors)
            {
                var color = CreateMenuItem(colorName, () => owner.SetPeopleListColor(name, hex));
                color.ToggleType = MenuItemToggleType.Radio;
                color.IsChecked = owner.PeopleListColor(name) == hex;
                if (hex.Length > 0)
                {
                    color.Icon = new Ellipse { Width = 11, Height = 11, Fill = new SolidColorBrush(Color.Parse(hex)) };
                }

                colors.Items.Add(color);
            }

            menu.Items.Add(colors);
            menu.Items.Add(CreateMenuItem("Rename the list…", async () =>
            {
                if (await new TextPromptWindow("Rename the list", "Name", name).ShowDialog<string?>(this) is { } newName)
                {
                    owner.RenamePeopleList(name, newName);
                }
            }));
            menu.Items.Add(CreateMenuItem("Delete the list", () => owner.DeletePeopleList(name)));
            menu.Open(PeopleListButton);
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

            var selected = GroupsList.SelectedItems?.OfType<GroupViewModel>().ToArray() ?? [];
            if (selected.Length > 1 && selected.Contains(group) && DataContext is MainViewModel several)
            {
                OpenSelectedGroupsMenu(several, selected);
                e.Handled = true;
                return;
            }

            GroupsList.SelectedItem = group;
            var menu = new ContextMenu();
            menu.Items.Add(CreateMenuItem("Activate", group.ActivateCommand));
            menu.Items.Add(CreateMenuItem("View Info", group.InfoCommand));
            menu.Items.Add(CreateMenuItem("Copy SLurl", () => CopyToClipboard(group.CopySlurlText, "Group SLurl copied to the clipboard.")));
            menu.Items.Add(CreateMenuItem("Chat", group.OpenChatCommand));
            menu.Items.Add(CreateMenuItem("Voice call", group.VoiceCallCommand));
            if (DataContext is MainViewModel owner)
            {
                var isQuiet = owner.IsGroupQuiet(group.GroupId);
                menu.Items.Add(CreateMenuItem(isQuiet ? "Hear chat again" : "Quiet chat", () => owner.SetGroupQuiet(group.GroupId, group.Name, isQuiet == false)));
                if (isQuiet == false)
                {
                    foreach (var pause in MainViewModel.GroupPauses)
                    {
                        menu.Items.Add(CreateMenuItem($"Quiet chat for {pause.Label}", () => owner.PauseGroup(group.GroupId, group.Name, pause.Length)));
                    }
                }

                var notices = CreateMenuItem("Receive notices", () => _ = owner.ChangeGroupsAsync([group], group.AcceptNotices == false, null));
                notices.ToggleType = MenuItemToggleType.CheckBox;
                notices.IsChecked = group.AcceptNotices;
                menu.Items.Add(notices);
                if (owner.IsGroupInProfile(group.GroupId) is { } isListed)
                {
                    var listed = CreateMenuItem("Show in my profile", () => _ = owner.ChangeGroupsAsync([group], null, isListed == false));
                    listed.ToggleType = MenuItemToggleType.CheckBox;
                    listed.IsChecked = isListed;
                    menu.Items.Add(listed);
                }
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Leave", group.LeaveCommand));
            menu.Open(GroupsList);
            e.Handled = true;
        }

        /// <summary>The same change for several groups.</summary>
        private void OpenSelectedGroupsMenu(MainViewModel owner, GroupViewModel[] groups)
        {
            var menu = new ContextMenu();
            menu.Items.Add(CreateMenuItem("Receive notices", () => _ = owner.ChangeGroupsAsync(groups, true, null)));
            menu.Items.Add(CreateMenuItem("Receive no notices", () => _ = owner.ChangeGroupsAsync(groups, false, null)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Quiet chat", () => SetQuiet(true)));
            menu.Items.Add(CreateMenuItem("Hear chat again", () => SetQuiet(false)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Show in my profile", () => _ = owner.ChangeGroupsAsync(groups, null, true)));
            menu.Items.Add(CreateMenuItem("Do not show in my profile", () => _ = owner.ChangeGroupsAsync(groups, null, false)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem($"Leave {groups.Length} groups…", () => _ = owner.LeaveGroupsAsync(groups)));
            menu.Open(GroupsList);

            void SetQuiet(bool quiet)
            {
                foreach (var group in groups.Where(group => owner.IsGroupQuiet(group.GroupId) != quiet))
                {
                    owner.SetGroupQuiet(group.GroupId, group.Name, quiet);
                }
            }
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
