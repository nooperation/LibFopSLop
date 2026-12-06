using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class GroupWindow : Window
    {
        private readonly GroupWindowViewModel? _viewModel;
        private bool _noticesRequested;

        public GroupWindow()
        {
            InitializeComponent();
        }

        public GroupWindow(MainViewModel owner, Guid groupId, string groupName, int initialTab = 0)
            : this()
        {
            _viewModel = new GroupWindowViewModel(owner, groupId, groupName);
            DataContext = _viewModel;
            Opened += (_, _) =>
            {
                SelectTab(initialTab);
                if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }

                if (initialTab == 2)
                {
                    RequestNoticesOnce();
                }
            };
            Closed += (_, _) => _viewModel.Detach();
        }

        public void SelectTab(int index)
        {
            if (index >= 0 && index < Tabs.Items.Count)
            {
                Tabs.SelectedIndex = index;
            }
        }

        private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_viewModel is null || ReferenceEquals(e.Source, Tabs) == false)
            {
                return;
            }

            _viewModel.IsGeneralTabSelected = Tabs.SelectedIndex == 0;
            if (Tabs.SelectedIndex == 2)
            {
                RequestNoticesOnce();
            }
            else if (Tabs.SelectedIndex == 3 && _viewModel.LoadAccountCommand.CanExecute(null))
            {
                _viewModel.LoadAccountCommand.Execute(null);
            }
            else if (Tabs.SelectedIndex == 4 && _viewModel.LoadExperiencesCommand.CanExecute(null))
            {
                _viewModel.LoadExperiencesCommand.Execute(null);
            }
        }

        private void RequestNoticesOnce()
        {
            if (_viewModel is null || _noticesRequested)
            {
                return;
            }

            if (_viewModel.RequestNoticesCommand.CanExecute(null))
            {
                _noticesRequested = true;
                _viewModel.RequestNoticesCommand.Execute(null);
            }
        }

        private void OnOwnerClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null || _viewModel.OwnerId == Guid.Empty)
            {
                return;
            }

            _viewModel.Owner.RequestResidentProfile(_viewModel.OwnerId, _viewModel.OwnerName);
        }

        private void OnFounderClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null || _viewModel.FounderId == Guid.Empty)
            {
                return;
            }

            _viewModel.Owner.RequestResidentProfile(_viewModel.FounderId, _viewModel.FounderName);
        }

        private void OnMemberContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            var member = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as GroupMemberRow
                ?? _viewModel.SelectedMember;
            if (member is null)
            {
                return;
            }

            _viewModel.SelectedMember = member;
            var owner = _viewModel.Owner;
            var menu = new ContextMenu();
            menu.Items.Add(CreateMenuItem("View profile", () => owner.RequestResidentProfile(member.AgentId, member.Name)));
            menu.Items.Add(CreateMenuItem("Send IM", () => owner.OpenDirectMessage(member.AgentId, member.Name)));
            menu.Items.Add(CreateMenuItem("Add friend", () => _ = RequestPrompts.OfferFriendshipAsync(owner, this, member.AgentId, member.Name)));
            menu.Items.Add(CreateMenuItem("Offer teleport", () => _ = RequestPrompts.OfferTeleportAsync(owner, this, member.AgentId, member.Name)));
            menu.Items.Add(CreateMenuItem("Pay", () => owner.RequestPayAsync(member.AgentId, member.Name)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Eject from group", _viewModel.EjectMemberCommand));
            menu.Items.Add(CreateMenuItem("Ban from group", _viewModel.BanMemberCommand));
            menu.Items.Add(CreateMenuItem("Remove group ban", _viewModel.UnbanMemberCommand));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Copy name", () => CopyToClipboard(member.Name, "Name copied to the clipboard.")));
            menu.Items.Add(CreateMenuItem("Copy UUID", () => CopyToClipboard(member.AgentId.ToString("D"), "Member UUID copied to the clipboard.")));
            menu.Open(MembersList);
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

            try
            {
                await clipboard.SetTextAsync(text);
                _viewModel?.Owner.Announcer.Announce(message, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                _viewModel?.Owner.Announcer.Announce(
                    $"Could not copy the text: {exception.Message}",
                    AnnouncementPriority.Assertive);
            }
        }

        private async void OnInviteMemberClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            var value = await new TextPromptWindow(
                "Invite group member",
                "Resident name or UUID").ShowDialog<string?>(this);
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            var query = value.Trim();
            if (Guid.TryParse(query, out var invitee) && invitee != Guid.Empty)
            {
                await _viewModel.InviteMemberAsync(invitee);
                return;
            }

            var resident = await _viewModel.Owner.ResolveResidentAsync(query);
            if (resident is not { } target)
            {
                _viewModel.Owner.Announcer.Announce(
                    $"No resident named {query} was found.",
                    AnnouncementPriority.Assertive);
                return;
            }

            await _viewModel.InviteMemberAsync(target.Id, target.Name);
        }

        private async void OnExportMembersClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            var fileName = string.Concat(
                _viewModel.GroupName.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
            if (string.IsNullOrWhiteSpace(fileName))
            {
                fileName = "group";
            }

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export group members",
                SuggestedFileName = $"{fileName}-members.csv",
                FileTypeChoices =
                [
                    new FilePickerFileType("CSV file")
                    {
                        Patterns = ["*.csv"],
                        MimeTypes = ["text/csv"],
                    },
                ],
            });
            if (file is null)
            {
                return;
            }

            try
            {
                await using var stream = await file.OpenWriteAsync();
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                await writer.WriteLineAsync("Name,UUID,Title,Owner,Status");
                foreach (var member in _viewModel.Members)
                {
                    await writer.WriteLineAsync(string.Join(',',
                        EscapeCsv(member.Name),
                        EscapeCsv(member.AgentId.ToString("D")),
                        EscapeCsv(member.Title),
                        member.IsOwner ? "yes" : "no",
                        EscapeCsv(member.StatusText)));
                }

                _viewModel.Owner.Announcer.Announce(
                    $"Exported {_viewModel.Members.Count} group members.",
                    AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                _viewModel.Owner.Announcer.Announce(
                    $"The member list could not be exported: {ErrorText.Describe(exception)}",
                    AnnouncementPriority.Assertive);
            }
        }

        private static string EscapeCsv(string value)
        {
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        private void OnGroupImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.GroupImage is not { } image)
            {
                return;
            }

            var owner = _viewModel.Owner;
            var viewer = new ImageViewerWindow(
                $"Group picture — {_viewModel.GroupName}",
                string.Empty,
                image,
                _viewModel.GroupImageAssetId,
                string.Empty)
            {
                OpenResidentProfile = owner.RequestResidentProfile,
                BuildResidentMenu = (id, name) => ResidentMenu.Build(owner, this, id, name),
            };
            viewer.Show(this);
            _ = ApplyUploaderAsync(viewer, _viewModel.GroupImageAssetId, owner);
        }

        private async Task ApplyUploaderAsync(ImageViewerWindow viewer, Guid assetId, MainViewModel owner)
        {
            if (assetId == Guid.Empty || owner.Client is not { } client)
            {
                return;
            }

            try
            {
                var comment = await owner.Textures
                    .GetCommentAsync(client, assetId, owner.SessionToken)
                    .ConfigureAwait(true);
                if (comment is null)
                {
                    return;
                }

                string? uploaderName = null;
                if (comment.UploaderId != Guid.Empty)
                {
                    var names = await owner
                        .ResolveResidentNamesAsync([comment.UploaderId], owner.SessionToken)
                        .ConfigureAwait(true);
                    uploaderName = names.GetValueOrDefault(comment.UploaderId);
                }

                viewer.SetUploader(new ImageViewerUploader(comment.UploaderId, uploaderName, comment.UploadedAt));
            }
            catch (Exception)
            {
                // The picture remains usable when the asset comment cannot be read.
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
