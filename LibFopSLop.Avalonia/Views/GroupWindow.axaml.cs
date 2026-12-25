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
            Insignia.PictureChanged += (_, _) => _viewModel.EditInsigniaId = Insignia.PictureId;
            UnsavedChanges.Guard(this, _viewModel.DescribeUnsaved, _viewModel.SaveAllAsync, () => _viewModel.HasUnsavedSettings);
            Closed += (_, _) => _viewModel.Detach();
        }

        /// <summary>0 General, 1 Members, 2 Notices, 3 Land, 4 Experiences.</summary>
        public void SelectTab(int index)
        {
            TabItem[] tabs = [GeneralTab, MembersTab, NoticesTab, LandTab, ExperiencesTab];
            if (index >= 0 && index < tabs.Length)
            {
                Tabs.SelectedItem = tabs[index];
            }
        }

        private void OnEditInfoClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel)
            {
                viewModel.EditInfoCommand.Execute(null);
                Insignia.Attach(viewModel.Owner, viewModel.EditInsigniaId);
            }
        }

        private void OnSaveInfoClick(object? sender, RoutedEventArgs e) => _viewModel?.SaveInfoCommand.Execute(null);

        private async void OnBanPeopleClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel && viewModel.CreateBanPicker() is { } picker
                && await new ResidentPickerWindow(picker).ShowDialog<ResidentPickerResult?>(this) is { } picked)
            {
                await viewModel.BanPeopleAsync(picked.Residents);
            }
        }

        private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_viewModel is null || ReferenceEquals(e.Source, Tabs) == false)
            {
                return;
            }

            var tab = Tabs.SelectedItem;
            _viewModel.IsGeneralTabSelected = ReferenceEquals(tab, GeneralTab);
            if (ReferenceEquals(tab, NoticesTab))
            {
                RequestNoticesOnce();
            }
            else if (ReferenceEquals(tab, LandTab) && _viewModel.LoadAccountCommand.CanExecute(null))
            {
                _viewModel.LoadAccountCommand.Execute(null);
            }
            else if (ReferenceEquals(tab, ExperiencesTab) && _viewModel.LoadExperiencesCommand.CanExecute(null))
            {
                _viewModel.LoadExperiencesCommand.Execute(null);
            }
            else if (ReferenceEquals(tab, BansTab) && _viewModel.LoadBansCommand.CanExecute(null))
            {
                _viewModel.LoadBansCommand.Execute(null);
            }
        }

        private async void OnParcelTeleportClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await _viewModel.TeleportToParcelAsync();
            }
        }

        private void OnParcelMapClick(object? sender, RoutedEventArgs e) => _viewModel?.ShowParcelOnMap();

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

            _viewModel.Owner.RequestResidentProfile(_viewModel.OwnerId, _viewModel.OwnerName, isKnown: true);
        }

        private void OnFounderClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null || _viewModel.FounderId == Guid.Empty)
            {
                return;
            }

            _viewModel.Owner.RequestResidentProfile(_viewModel.FounderId, _viewModel.FounderName, isKnown: true);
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
            menu.Items.Add(CreateMenuItem("View profile", () => owner.RequestResidentProfile(member.AgentId, member.Name, isKnown: true)));
            var message = CreateMenuItem("Send IM", () => owner.OpenDirectMessage(member.AgentId, member.Name, isKnown: true));
            message.IsEnabled = owner.RlvAllowsConversation(member.AgentId);
            menu.Items.Add(message);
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

        /// <summary>Whether letting go here gives the dragged item to the notice being written.</summary>
        internal bool IsNoticeDrop(Visual at)
        {
            return _viewModel is { CanSendNotices: true } && WriteNotice.IsExpanded && WriteNotice.IsVisualAncestorOf(at);
        }

        internal GroupWindowViewModel? ViewModel => _viewModel;

        private void OnChooseNoticeItemClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel)
            {
                _ = new InventoryItemPickerWindow(
                    viewModel.Owner,
                    InventoryPickKind.Any,
                    items => viewModel.AttachToNotice(items[0]),
                    "to send with the notice",
                    allowsSeveral: false,
                    item => viewModel.RefusesNoticeItem(item) is null).ShowDialog(this);
            }
        }

        private void OnRemoveNoticeItemClick(object? sender, RoutedEventArgs e)
        {
            _viewModel?.RemoveNoticeItem();
        }

        private async void OnInviteMemberClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null)
            {
                return;
            }

            if (await _viewModel.CreateInvitePickerAsync() is { } picker
                && await new ResidentPickerWindow(picker).ShowDialog<ResidentPickerResult?>(this) is { } picked)
            {
                await _viewModel.InvitePeopleAsync(picked.Residents, picked.Option?.Id ?? Guid.Empty);
            }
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
                        CsvText.Field(member.Name),
                        CsvText.Field(member.AgentId.ToString("D")),
                        CsvText.Field(member.Title),
                        member.IsOwner ? "yes" : "no",
                        CsvText.Field(member.StatusText)));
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
